using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Native;
using Capslight.Services;

namespace Capslight.Activities.Music;

/// <summary>Что показано в компактном острове: строка песни или название трека.</summary>
public sealed record LineInfo(string Text, bool IsTitle, double Seconds, double BoxWidth);

/// <summary>
/// Что сейчас играет: компактный вид с эквалайзером и строкой песни (остров растягивается под неё),
/// раскрытый плеер с обложкой, перемоткой и аурой, которая двигается под бас, и маленький «пузырь».
/// </summary>
public sealed class MusicActivity : IslandActivity, ISpectrumSource
{
    // Чтобы после паузы можно было нажать «играть».

    // Глаз читает с опережением.

    // Пауза в тексте дольше этого: вместо пустой строки показываем название.
    private static readonly TimeSpan EndedMargin = TimeSpan.FromSeconds(3);
    private const double LyricGap = 4;

    private const double MediaMinWidth = 210;
    private const double MediaMaxWidth = 440;
    private const double MediaNameWidth = 300;
    private const double LyricInset = 77;   // обложка слева и эквалайзер справа
    private const double LyricEdge = 8;     // полоса затухания на каждом краю

    private static readonly Color DefaultAccent = Color.FromRgb(0xE6, 0xE6, 0xE6);

    private readonly AppSettings _settings;
    private readonly SpectrumService? _spectrum;
    private readonly Action<Toast>? _postToast;
    private readonly MusicService _service;
    private readonly LocalPlayerService _local;
    private readonly LyricsService _lyricsService = new();
    private readonly DispatcherTimer _graceTimer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private MusicInfo? _info;
    private MusicInfo? _smtcInfo;   // что сообщает система (Spotify, браузер и т.д.)
    private MusicInfo? _localInfo;  // что нашли у локального плеера по окну и звуку
    private bool _demo;
    private string _trackKey = string.Empty;
    private IReadOnlyList<LyricLine> _lyrics = Array.Empty<LyricLine>();
    private CancellationTokenSource? _lyricsCts;
    private string? _endedKey;          // трек, который доиграл до конца, хотя источник не сообщил об остановке
    private bool _spectrumAcquired;

    private bool _framesRunning;
    private double _lastFrame;
    private double _lastSpectrumRestart;
    private double _boxBase = MediaMinWidth - LyricInset;
    private double _lyricWidth;  // ширина острова на весь трек с текстом: она не меняется от строки к строке, иначе остров дёргается
    private double _sinceTimeline;
    private float[] _target = new float[SpectrumService.Bands];
    private readonly BandMeter _bassMeter = new(8); // те же восемь групп полос, что в раскрытом эквалайзере; нулевая — бас
    private float _bassLevel;
    private bool _spectrumActive;
    private long _lastSpectrumAt;

    private string _title = string.Empty;
    private string _artist = string.Empty;
    private ImageSource? _cover;
    private Color _accentColor = DefaultAccent;
    private Color _rawAccent = DefaultAccent;
    private ThemeMath.WallpaperLook? _coverLook;
    private Brush _accentBrush;
    private bool _isPlaying;
    private bool _hasTimeline;
    private bool _hasLyrics;
    private double _progress;
    private string _positionText = "0:00";
    private string _remainingText = "-0:00";
    private string _currentLine = string.Empty;
    private double _bass;
    private double _compactWidth = MediaMinWidth;
    private LineInfo _line = new(string.Empty, true, 0, MediaMinWidth - LyricInset);

    public MusicActivity(AppSettings settings, SpectrumService? spectrum, Action<Toast>? postToast = null)
    {
        _settings = settings;
        _service = new MusicService(settings);
        _spectrum = spectrum;
        _postToast = postToast;
        _accentBrush = MakeBrush(DefaultAccent);
        Theme.Changed += OnThemeChanged;
        ActiveChanged += PushCoverLook;
        if (Theme.IsLight)
            SetAccent(DefaultAccent);

        CompactView = new MusicCompactView { DataContext = this };
        ExpandedView = new MusicExpandedView { DataContext = this };
        BubbleView = new MusicBubbleView { DataContext = this };

        _graceTimer = new DispatcherTimer();
        _graceTimer.Tick += (_, _) =>
        {
            _graceTimer.Stop();
            if (_info?.IsPlaying != true)
            {
                IsActive = false;
                UpdateRunning();
            }
        };

        _service.Changed += info =>
            Application.Current.Dispatcher.InvokeAsync(() =>
            {
                _smtcInfo = info;
                Reconcile();
            });

        _local = new LocalPlayerService(settings);
        _local.Changed += info =>
        {
            _localInfo = info;
            Reconcile();
        };

        if (spectrum != null)
            spectrum.Frame += OnSpectrumFrame;
    }

    public override string Id => "music";

    public override Size CompactSize => new(_compactWidth, 34);
    public override Size ExpandedSize => new(400, LyricsPanelVisible ? 384 : 184);
    public override Size BubbleSize => new(66, 34);

    public override FrameworkElement CompactView { get; }
    public override FrameworkElement? ExpandedView { get; }
    public override FrameworkElement? BubbleView { get; }

    /// <summary>Строка компактного вида изменилась: вид сам анимирует смену.</summary>
    public event Action<LineInfo>? LineChanged;

    /// <summary>Текущая строка (вид просит её, когда только появился).</summary>
    public LineInfo Line => _line;

    public string Title
    {
        get => _title;
        private set => SetField(ref _title, value);
    }

    public string Artist
    {
        get => _artist;
        private set => SetField(ref _artist, value);
    }

    public ImageSource? Cover
    {
        get => _cover;
        private set => SetField(ref _cover, value);
    }

    /// <summary>Акцентный цвет обложки (непрозрачный): подсветка, эквалайзер, строка песни в плеере.</summary>
    public Color AccentColor
    {
        get => _accentColor;
        private set => SetField(ref _accentColor, value);
    }

    public Brush AccentBrush
    {
        get => _accentBrush;
        private set => SetField(ref _accentBrush, value);
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (SetField(ref _isPlaying, value))
                OnPropertyChanged(nameof(PlayPauseIcon));
        }
    }

    public string PlayPauseIcon => _isPlaying ? "Pause" : "Play";

    /// <summary>Бегунок виден, только если трек можно перематывать.</summary>
    public bool CanSeek => _hasTimeline && _info is { CanSeek: true };

    public bool HasTimeline
    {
        get => _hasTimeline;
        private set
        {
            if (SetField(ref _hasTimeline, value))
                OnPropertyChanged(nameof(CanSeek));
        }
    }

    public bool HasLyrics
    {
        get => _hasLyrics;
        private set
        {
            if (!SetField(ref _hasLyrics, value))
                return;

            OnPropertyChanged(nameof(LyricsPanelVisible));
            OnPropertyChanged(nameof(ShowHeaderLine));
            InvalidateLayout();
        }
    }

    public double Progress
    {
        get => _progress;
        private set
        {
            if (SetField(ref _progress, value))
            {
                OnPropertyChanged(nameof(ProgressFill));
                OnPropertyChanged(nameof(ProgressRest));
            }
        }
    }

    public GridLength ProgressFill => new(_progress, GridUnitType.Star);
    public GridLength ProgressRest => new(1 - _progress, GridUnitType.Star);

    public string PositionText
    {
        get => _positionText;
        private set => SetField(ref _positionText, value);
    }

    public string RemainingText
    {
        get => _remainingText;
        private set => SetField(ref _remainingText, value);
    }

    /// <summary>Текущая строка песни для раскрытого плеера (пусто в проигрыше и если текста нет).</summary>
    public string CurrentLine
    {
        get => _currentLine;
        private set
        {
            if (SetField(ref _currentLine, value))
            {
                OnPropertyChanged(nameof(ShowLyricInPlayer));
                OnPropertyChanged(nameof(ShowHeaderLine));
            }
        }
    }

    public bool ShowLyricInPlayer => _hasLyrics && _currentLine.Length > 0;

    private bool _lyricsHidden;     // текст временно скрыт (смена трека ещё не дошла до названия)
    private int _lyricIndex = -1;
    private TimeSpan _lastPositionSeen;
    private long _suppressLyricsUntil;

    /// <summary>Строки текста для колоды; пусто, пока текст скрыт.</summary>
    public IReadOnlyList<LyricLine> Lyrics => _lyricsHidden ? Array.Empty<LyricLine>() : _lyrics;

    public int LyricIndex
    {
        get => _lyricIndex;
        private set => SetField(ref _lyricIndex, value);
    }

    /// <summary>Колода текста открыта в раскрытом плеере (запоминается).</summary>
    public bool LyricsPanelVisible => _settings.LyricsPanelOpen && HasLyrics;

    public bool ShowHeaderLine => ShowLyricInPlayer && !LyricsPanelVisible;

    public double LyricsButtonOpacity => _settings.LyricsPanelOpen ? 1 : 0.55;

    // Ctrl и колесо переключают источник музыки, если звук есть сразу у нескольких приложений.
    public override bool HandleMouseWheel(int delta)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || _service.SourceCount < 2)
            return false;

        if (_service.CycleSource(delta > 0 ? -1 : 1) is { } name)
        {
            _postToast?.Invoke(new Toast(
                ToastKind.Neutral, "MusicNote", Loc.T("music.source", name),
                Seconds: 2, Remember: false));
        }

        return true;
    }

    public void ToggleLyricsPanel()
    {
        _settings.LyricsPanelOpen = !_settings.LyricsPanelOpen;
        _settings.Save();
        OnPropertyChanged(nameof(LyricsPanelVisible));
        OnPropertyChanged(nameof(ShowHeaderLine));
        OnPropertyChanged(nameof(LyricsButtonOpacity));
        InvalidateLayout(); // остров вырастает под колоду или возвращается
    }

    private void SetLyricsHidden(bool hidden)
    {
        if (_lyricsHidden == hidden)
            return;

        _lyricsHidden = hidden;
        OnPropertyChanged(nameof(Lyrics));
    }

    /// <summary>Эквалайзеры следуют за звуком, пока играет музыка и остров её показывает.</summary>
    public bool SpectrumActive => _spectrumActive;

    /// <summary>Вид эквалайзера: точки вместо полосок.</summary>
    public bool SpectrumDots => _settings.SpectrumStyle == "Dots";

    /// <summary>Скругление обложки в раскрытом плеере (72 px): половина стороны даёт круг.</summary>
    public CornerRadius CoverCornerLarge => new(_settings.RoundCover ? 36 : 16);

    /// <summary>Скругление маленькой обложки (22 px) в компактном виде и в пузыре.</summary>
    public CornerRadius CoverCornerSmall => new(_settings.RoundCover ? 11 : 6);

    /// <summary>Живой фон раскрытого плеера: включён в настройках и есть спектр (или идёт демо).</summary>
    public bool BackdropVisible => _settings.MusicBackdrop && (_settings.SpectrumEnabled || _demo);

    /// <summary>
    /// Последний кадр спектра для эквалайзера. false, если ничего не играет, остров музыку не показывает
    /// или кадры давно не приходят (захват звука не работает).
    /// </summary>
    public bool TryReadSpectrum(float[] spectrum)
    {
        var visible = IsActive && Presentation != Presentation.Hidden;
        if (!visible || _info?.IsPlaying != true
            || Environment.TickCount64 - Volatile.Read(ref _lastSpectrumAt) >= 220)
        {
            return false;
        }

        var frame = Volatile.Read(ref _target);
        if (frame.Length != spectrum.Length)
            return false;

        Array.Copy(frame, spectrum, frame.Length);
        return true;
    }

    public double Bass
    {
        get => _bass;
        private set
        {
            if (SetField(ref _bass, value))
            {
                OnPropertyChanged(nameof(AuraOpacity));
                OnPropertyChanged(nameof(AuraScale));
            }
        }
    }

    public double AuraOpacity => 0.28 + 0.6 * _bass;
    public double AuraScale => 0.94 + 0.3 * _bass;

    // Локальные плееры не сообщают системе о треке, поэтому управляем ими мультимедийными клавишами.
    public Task PreviousAsync() => _info?.IsLocal == true ? LocalControl(PlayerCommand.Previous, MediaKeys.Key.Previous) : _service.PreviousAsync();
    public Task TogglePlayPauseAsync() => _info?.IsLocal == true ? LocalControl(PlayerCommand.PlayPause, MediaKeys.Key.PlayPause) : _service.TogglePlayPauseAsync();
    public Task NextAsync() => _info?.IsLocal == true ? LocalControl(PlayerCommand.Next, MediaKeys.Key.Next) : _service.NextAsync();

    // Если у плеера есть собственный интерфейс (YouTube Music), командуем им; иначе мультимедийной клавишей.
    private Task LocalControl(PlayerCommand command, MediaKeys.Key key) =>
        Task.Run(() =>
        {
            if (!_local.TryControl(command))
                MediaKeys.Send(key);
        });

    public override bool HandleSwipe(int direction)
    {
        if (_info == null || _demo)
            return false;

        _ = direction > 0 ? NextAsync() : PreviousAsync();
        return true;
    }

    public void OpenSourceApp()
    {
        var source = _info?.Source;
        if (!string.IsNullOrEmpty(source))
            _ = Task.Run(() => AppActivator.Activate(source));
    }

    /// <summary>Переключает подпись справа от полосы между остатком времени и полной длительностью.</summary>
    public void ToggleRemainingTime()
    {
        _settings.ShowRemainingTime = !_settings.ShowRemainingTime;
        _settings.Save();
        UpdateTimeline();
    }

    /// <summary>
    /// Перемотка на долю трека 0..1. Пока тянут бегунок, двигается только вид (commit = false);
    /// плееру команда уходит один раз, когда отпустили.
    /// </summary>
    public void SeekFraction(double fraction, bool commit = true)
    {
        var info = _info;
        // Локальный плеер перематывается только там, где у него есть для этого интерфейс (сейчас AIMP).
        if (info == null || !info.CanSeek || info.Duration <= TimeSpan.Zero)
            return;

        var target = TimeSpan.FromSeconds(info.Duration.TotalSeconds * Math.Clamp(fraction, 0, 1));
        _info = info with { Position = target, PositionAt = DateTime.UtcNow };
        UpdateTimeline();

        if (commit && !_demo)
        {
            if (info.IsLocal)
                _ = Task.Run(() => _local.Seek(target));
            else
                _ = _service.SeekAsync(target);
        }
    }

    public override Task StartAsync()
    {
        _local.Start();
        return _service.StartAsync();
    }

    public void RefreshLayout()
    {
        OnPropertyChanged(nameof(SpectrumDots));
        OnPropertyChanged(nameof(CoverCornerLarge));
        OnPropertyChanged(nameof(CoverCornerSmall));
        OnPropertyChanged(nameof(BackdropVisible));
        _line = _line with { BoxWidth = _boxBase + _settings.CompactExtraWidth };
        LineChanged?.Invoke(_line);
    }

    public override void Stop()
    {
        base.Stop();
        Theme.Changed -= OnThemeChanged;
        _graceTimer.Stop();
        StopFrames();
        _lyricsCts?.Cancel();

        if (_spectrumAcquired)
        {
            _spectrum?.Release();
            _spectrumAcquired = false;
        }

        if (_spectrum != null)
            _spectrum.Frame -= OnSpectrumFrame;

        _service.Dispose();
        _local.Dispose();
    }

    public void ShowDemo(MusicInfo info, IReadOnlyList<LyricLine> lyrics)
    {
        _demo = true;
        _lyricsCts?.Cancel();
        _lyrics = lyrics;
        HasLyrics = lyrics.Count > 0;
        OnPropertyChanged(nameof(Lyrics));
        ApplyLyricWidth(LyricWidthFor(lyrics));
        _graceTimer.Stop();
        ApplyInfo(info, newTrack: false);
        _trackKey = $"{info.Artist}|{info.Title}";
    }

    public void EndDemo()
    {
        _demo = false;
        Reconcile(); // возвращаемся к тому, что играет на самом деле
    }

    protected override void OnPresentationChanged()
    {
        UpdateRunning();
        UpdateTimeline();
    }

    // Играющее у системы важнее играющего у локального плеера, оно важнее поставленного на паузу.
    private void Reconcile()
    {
        if (_demo)
            return;

        var effective = _smtcInfo?.IsPlaying == true ? _smtcInfo
            : _localInfo?.IsPlaying == true ? _localInfo
            : _smtcInfo ?? _localInfo;

        Apply(effective);
    }

    private void Apply(MusicInfo? info)
    {
        if (info == null || string.IsNullOrWhiteSpace(info.Title))
        {
            _graceTimer.Stop();
            ResetTrack();
            IsActive = false;
            UpdateRunning();
            return;
        }

        ApplyInfo(info, newTrack: $"{info.Artist}|{info.Title}" != _trackKey);
    }

    private void ApplyInfo(MusicInfo info, bool newTrack)
    {
        // Запись уже признана доигравшей: пока источник не сдвинул позицию, «играет» от него не принимаем.
        if (_endedKey == $"{info.Artist}|{info.Title}")
        {
            if (info.IsPlaying && info.Duration > TimeSpan.Zero && info.Position >= info.Duration - TimeSpan.FromSeconds(2))
                info = info with { IsPlaying = false };
            else
                _endedKey = null;
        }

        var coverChanged = !ReferenceEquals(Cover, info.Cover);
        _info = info;
        OnPropertyChanged(nameof(CanSeek)); // источник мог смениться: у локального плеера перематывать можно не всегда

        Title = info.Title;
        Artist = info.Artist;
        IsPlaying = info.IsPlaying;

        if (coverChanged)
        {
            Cover = info.Cover;
            var bitmap = info.Cover as BitmapSource;
            _coverLook = bitmap != null ? ColorExtractor.IslandLook(bitmap) : null;
            SetAccent(bitmap != null ? ColorExtractor.Extract(bitmap) : Colors.Transparent);
            PushCoverLook();
        }

        if (newTrack)
        {
            var hadTrack = _trackKey.Length > 0;
            _trackKey = $"{info.Artist}|{info.Title}";
            _lyrics = Array.Empty<LyricLine>();
            HasLyrics = false;
            OnPropertyChanged(nameof(Lyrics));
            _lyricWidth = 0;
            LyricIndex = -1;
            _lastPositionSeen = TimeSpan.Zero;
            _suppressLyricsUntil = 0;
            SetLyricsHidden(false);
            CurrentLine = string.Empty;
            StartLyricsFetch(info);

            // Карточка с обложкой при смене трека: только когда остров свёрнут и показывает музыку.
            // Если карточка прежнего трека ещё на экране (быстро переключили несколько треков подряд), музыка уже не в
            // свёрнутом виде, но карточку надо обновить на новый трек, иначе она осталась бы на предыдущем.
            if (hadTrack && info.IsPlaying && !_demo && _settings.NotifyTrackChange
                && (Presentation == Presentation.Compact || Environment.TickCount64 - _trackToastAt < 3500))
            {
                _trackToastAt = Environment.TickCount64;
                _postToast?.Invoke(new Toast(ToastKind.Neutral, "MusicNote", info.Title,
                    string.IsNullOrWhiteSpace(info.Artist) ? null : info.Artist, info.Cover, Remember: false));
            }
        }

        if (info.IsPlaying)
        {
            _graceTimer.Stop();
            IsActive = true;
        }
        else if (IsActive && !_demo)
        {
            // Поставили на паузу: держим остров ещё какое-то время.
            _graceTimer.Stop();
            _graceTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.MusicHideAfterPauseSeconds, 2, 120));
            _graceTimer.Start();
        }

        UpdateTimeline();
        UpdateRunning();
    }

    private void ResetTrack()
    {
        _info = null;
        _trackKey = string.Empty;
        _endedKey = null;
        _lyricsCts?.Cancel();
        _lyrics = Array.Empty<LyricLine>();
        OnPropertyChanged(nameof(Lyrics));
        _lyricWidth = 0;
        LyricIndex = -1;
        _lastPositionSeen = TimeSpan.Zero;
        _suppressLyricsUntil = 0;
        SetLyricsHidden(false);

        Title = string.Empty;
        Artist = string.Empty;
        Cover = null;
        _coverLook = null;
        SetAccent(Colors.Transparent);
        PushCoverLook();
        IsPlaying = false;
        HasLyrics = false;
        HasTimeline = false;
        CurrentLine = string.Empty;
        Progress = 0;
        SetLine(string.Empty, true, 0);
    }

    private async void StartLyricsFetch(MusicInfo info)
    {
        _lyricsCts?.Cancel();

        if (!_settings.LyricsEnabled)
            return;

        var cts = new CancellationTokenSource();
        _lyricsCts = cts;

        try
        {
            var lines = await _lyricsService.GetAsync(info.Title, info.Artist, info.Duration, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            _lyrics = lines;
            HasLyrics = lines.Count > 0;
            OnPropertyChanged(nameof(Lyrics));
            ApplyLyricWidth(LyricWidthFor(lines));
            UpdateTimeline();
        }
        catch (OperationCanceledException)
        {
            // трек сменился, пока искали текст
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MusicActivity.StartLyricsFetch");
        }
    }

    private void UpdateTimeline()
    {
        var info = _info;
        if (info == null)
            return;

        // Голосовые и видеосообщения Telegram остаются «играющими» на последней секунде: считаем запись законченной
        // и даём острову скрыться, как после паузы.
        if (!_demo && info.PlayedPastEnd(EndedMargin))
        {
            _endedKey = $"{info.Artist}|{info.Title}";
            info = _info = info with { IsPlaying = false };
            IsPlaying = false;
            _graceTimer.Stop();
            _graceTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.MusicHideAfterPauseSeconds, 2, 120));
            _graceTimer.Start();
            UpdateRunning();
        }

        var position = info.PositionNow();
        HasTimeline = info.Duration > TimeSpan.Zero;

        if (HasTimeline)
        {
            Progress = Math.Clamp(position.TotalSeconds / info.Duration.TotalSeconds, 0, 1);

            var text = TimeFormat.Clock(position);
            if (text != _positionText)
                PositionText = text;

            // Справа остаток времени со знаком минус или полная длительность: переключается щелчком по подписи.
            var right = _settings.ShowRemainingTime
                ? "-" + TimeFormat.Clock(info.Duration - position)
                : TimeFormat.Clock(info.Duration);

            if (right != _remainingText)
                RemainingText = right;
        }
        else
        {
            // Полоса есть всегда; если плеер не сообщает длительность, она остаётся пустой с прочерками.
            Progress = 0;
            PositionText = "--:--";
            RemainingText = "--:--";
        }

        // Плеер мог ещё не сообщить название нового трека, а время уже вернулось к началу:
        // без этой проверки текст закончившейся песни начался бы заново. Если название то же, это повтор.
        var tick = Environment.TickCount64;
        if (info.IsPlaying && info.Duration > TimeSpan.Zero && _lastPositionSeen > TimeSpan.Zero
            && position < TimeSpan.FromSeconds(6)
            && position + TimeSpan.FromSeconds(5) < _lastPositionSeen
            && _lastPositionSeen >= info.Duration - TimeSpan.FromSeconds(12))
        {
            _suppressLyricsUntil = tick + 3500;
        }

        _lastPositionSeen = position;
        var suppressed = tick < _suppressLyricsUntil;
        SetLyricsHidden(suppressed);

        var at = position + TimeSpan.FromMilliseconds(_settings.LyricsOffsetMs);
        var index = -1;
        var line = string.Empty;
        var seconds = 0.0;

        if (_lyrics.Count > 0 && !suppressed)
        {
            index = LrcParser.FindIndex(_lyrics, at);
            if (index >= 0)
                line = _lyrics[index].Text;

            var end = index + 1 < _lyrics.Count ? _lyrics[index + 1].Time : info.Duration;
            seconds = Math.Max(0, (end - at).TotalSeconds);
        }

        CurrentLine = line;
        LyricIndex = index;

        // Нет текста, вступление или долгая пауза: вместо пустоты название трека.
        var useLyrics = _lyrics.Count > 0 && info.IsPlaying && !suppressed;
        var named = !useLyrics || (line.Length == 0 && (index < 0 || seconds >= LyricGap));
        SetLine(named ? info.Title : line, named, seconds);
    }

    private long _trackToastAt;
    private void SetLine(string text, bool isTitle, double seconds)
    {
        if (text == _line.Text && isTitle == _line.IsTitle)
            return;

        var width = WidthFor(text, isTitle);

        _boxBase = width - LyricInset;
        _line = new LineInfo(text, isTitle, seconds, _boxBase + _settings.CompactExtraWidth);
        LineChanged?.Invoke(_line);

        if (Math.Abs(width - _compactWidth) > 0.5)
        {
            _compactWidth = width;
            InvalidateLayout();
        }
    }

    // С текстом песни ширина одна на весь трек, иначе остров то сужался бы, то растягивался.
    // Без текста он подгоняется под название.
    private double WidthFor(string text, bool isTitle)
    {
        if (_lyricWidth > 0)
            return _lyricWidth;

        var textWidth = TextMeasure.Width(text, 13, FontWeights.Medium) + 4;
        return text.Length == 0
            ? MediaMinWidth
            : isTitle
                ? Math.Clamp(Math.Min(textWidth, MediaNameWidth - LyricInset - 2 * LyricEdge) + 2 * LyricEdge + LyricInset,
                    MediaMinWidth, MediaNameWidth)
                : Math.Clamp(textWidth + 2 * LyricEdge + LyricInset, MediaMinWidth, MediaMaxWidth);
    }

    // Ширина по строке, в которую укладывается 85% строк, но не уже 280.
    private static double LyricWidthFor(IReadOnlyList<LyricLine> lines)
    {
        var widths = lines
            .Where(l => l.Text.Length > 0)
            .Select(l => TextMeasure.Width(l.Text, 13, FontWeights.Medium) + 4)
            .OrderBy(w => w)
            .ToList();

        if (widths.Count == 0)
            return 0;

        var typical = widths[Math.Min(widths.Count - 1, (int)(widths.Count * 0.85))];
        return Math.Clamp(typical + 2 * LyricEdge + LyricInset, 280, MediaMaxWidth);
    }

    private void ApplyLyricWidth(double lyricWidth)
    {
        _lyricWidth = lyricWidth;

        var width = WidthFor(_line.Text, _line.IsTitle);
        _boxBase = width - LyricInset;
        _line = new LineInfo(_line.Text, _line.IsTitle, _line.Seconds, _boxBase + _settings.CompactExtraWidth);
        LineChanged?.Invoke(_line);

        if (Math.Abs(width - _compactWidth) > 0.5)
        {
            _compactWidth = width;
            InvalidateLayout();
        }
    }

    private void UpdateRunning()
    {
        var visible = IsActive && Presentation != Presentation.Hidden;
        var playing = _info?.IsPlaying == true;

        var wantSpectrum = visible && playing && !_demo && _settings.SpectrumEnabled && _spectrum != null;
        if (wantSpectrum && !_spectrumAcquired)
        {
            _spectrum!.Acquire();
            _spectrumAcquired = true;
            _lastSpectrumRestart = _clock.Elapsed.TotalSeconds;
            Volatile.Write(ref _lastSpectrumAt, Environment.TickCount64); // отсчёт «нет данных» идёт с этого момента
        }
        else if (!wantSpectrum && _spectrumAcquired)
        {
            _spectrum!.Release();
            _spectrumAcquired = false;
        }

        var spectrumActive = visible && playing && (_settings.SpectrumEnabled || _demo);
        if (spectrumActive != _spectrumActive)
        {
            _spectrumActive = spectrumActive;
            OnPropertyChanged(nameof(SpectrumActive));
        }

        if (visible && (playing || HasEnergy()))
            StartFrames();
    }

    private bool HasEnergy() => _bassLevel > 0;

    private void StartFrames()
    {
        if (_framesRunning)
            return;

        _framesRunning = true;
        _lastFrame = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopFrames()
    {
        if (!_framesRunning)
            return;

        CompositionTarget.Rendering -= OnFrame;
        _framesRunning = false;
    }

    private void OnSpectrumFrame(float[] frame)
    {
        Volatile.Write(ref _target, frame);
        Volatile.Write(ref _lastSpectrumAt, Environment.TickCount64);
    }

    // От кадров отрисовки, а не от таймера: полоски и перемотка идут в такт анимации острова.
    private void OnFrame(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Min(now - _lastFrame, 0.05);
        _lastFrame = now;

        if (dt <= 0)
            return;

        var visible = IsActive && Presentation != Presentation.Hidden;
        var playing = _info?.IsPlaying == true && visible;

        var frame = Volatile.Read(ref _target);
        var fresh = Environment.TickCount64 - Volatile.Read(ref _lastSpectrumAt) < 220;
        var attack = (float)(1 - Math.Exp(-dt * 32));
        var decay = (float)(1 - Math.Exp(-dt * 9));

        // Захват мог «залипнуть» (сменилось устройство, драйвер остановил поток): играет, а кадров нет.
        if (playing && _spectrumAcquired && !_demo
            && Environment.TickCount64 - Volatile.Read(ref _lastSpectrumAt) > 3000
            && now - _lastSpectrumRestart > 6)
        {
            _lastSpectrumRestart = now;
            _spectrum?.Restart();
        }

        // Бас для свечения обложки: нулевая группа полос по тому же BandMeter, что и у эквалайзера.
        float bassTarget = 0;
        if (playing && fresh && frame.Length > 0)
        {
            _bassMeter.Measure(frame, dt);
            bassTarget = (float)_bassMeter.Heights[0];
        }

        var bassLevel = _bassLevel;
        bassLevel += (bassTarget - bassLevel) * (bassTarget > bassLevel ? attack : decay);
        if (bassLevel < 0.004f)
            bassLevel = 0;

        _bassLevel = bassLevel;
        Bass = bassLevel;
        var max = bassLevel;

        // Перемотка и текст: в раскрытом плеере каждый кадр, иначе десять раз в секунду.
        _sinceTimeline += dt;
        if (Presentation == Presentation.Expanded || _sinceTimeline >= 0.1)
        {
            _sinceTimeline = 0;
            UpdateTimeline();
        }

        if (!playing && max <= 0)
            StopFrames();
    }

    private void SetAccent(Color color)
    {
        if (color.A == 0)
            color = DefaultAccent;

        _rawAccent = color;

        // На светлом острове яркий акцент не виден: затемняем, оттенок сохраняется.
        if (Theme.IsLight)
        {
            var dark = ThemeMath.AccentOnLight(color.R, color.G, color.B);
            color = Color.FromRgb(dark.R, dark.G, dark.B);
        }

        AccentColor = color;
        AccentBrush = MakeBrush(color);
    }

    private void OnThemeChanged() => SetAccent(_rawAccent);

    // Фон «Обложка»: остров окрашен, пока музыка на острове; когда она скрылась, остров снова чёрный.
    private void PushCoverLook()
    {
        if (IsActive && _coverLook is { } look)
            Theme.SetCover(Color.FromRgb(look.R, look.G, look.B), look.DarkInk);
        else
            Theme.SetCover(null, false);
    }

    private static Brush MakeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
