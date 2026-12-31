using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Capslight.Activities.Home;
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
public sealed partial class MusicActivity : IslandActivity, ISpectrumSource, ILyricsClock
{
    private static readonly TimeSpan MinLyricsDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan EndedMargin = TimeSpan.FromSeconds(3);
    private const double LyricGap = 4;

    private const double MediaMinWidth = 210;
    private const double MediaMaxWidth = 600;   // как в Lumisense: строка песни расширяет остров до 600, дальше она прокручивается
    private const double BaseInset = 77;    // обложка слева и эквалайзер справа
    private const double FaceExtra = 14;    // лицо талисмана справа шире эквалайзера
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
    private IReadOnlyList<LyricsVariant> _variants = Array.Empty<LyricsVariant>();   // найденные тексты, лучший первым
    private int _variantIndex;
    private bool _extraLoaded;     // дополнительные источники уже спрашивали для этого трека
    private bool _variantBusy;
    private CancellationTokenSource? _lyricsCts;
    private string? _endedKey;          // трек, который доиграл до конца, хотя источник не сообщил об остановке
    private TimeSpan _lyricsDuration;   // длительность, с которой искали текст: 0, если плеер её ещё не сообщил
    private bool _spectrumAcquired;

    private bool _framesRunning;
    private double _lastFrame;
    private double _lastSpectrumRestart;
    private double _boxBase = MediaMinWidth - BaseInset;
    private double _lyricWidth;  // Ширина на весь трек, если подстройка под строку отключена.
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
    private LineInfo _line = new(string.Empty, true, 0, MediaMinWidth - BaseInset);

    public MusicActivity(AppSettings settings, SpectrumService? spectrum, Action<Toast>? postToast = null,
        MusicService? service = null)
    {
        _settings = settings;
        _service = service ?? new MusicService(settings);
        _spectrum = spectrum;
        _postToast = postToast;
        _lyricsService.UseExtraSources = () => _settings.ExtraLyricSources;
        _accentBrush = MakeBrush(DefaultAccent);
        Theme.Changed += OnThemeChanged;
        ActiveChanged += PushCoverLook;
        if (Theme.IsLight)
            SetAccent(DefaultAccent);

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
    public override Size ExpandedSize => new(400, LyricsPanelVisible ? 392 : 184);
    public override Size BubbleSize => new(66, 34);

    private MusicCompactView? _compactView;
    private MusicBubbleView? _bubbleView;
    public override FrameworkElement CompactView => _compactView ??= new MusicCompactView { DataContext = this };
    private MusicExpandedView? _expandedView;
    public override bool CanExpand => true;
    public override MusicExpandedView ExpandedView => _expandedView ??= new MusicExpandedView { DataContext = this };
    public override FrameworkElement BubbleView => _bubbleView ??= new MusicBubbleView { DataContext = this };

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
            {
                OnPropertyChanged(nameof(PlayPauseIcon));
                InvalidateLayout();
            }
        }
    }

    public string PlayPauseIcon => _isPlaying ? "Pause" : "Play";

    internal string PreviewTime(double fraction) => _info is { } info
        ? TimeFormat.Clock(TimeSpan.FromSeconds(info.Duration.TotalSeconds * Math.Clamp(fraction, 0, 1)))
        : string.Empty;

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

    public string LyricsVariantTip => Loc.T("lyrics.switch");

    public bool HasLyrics
    {
        get => _hasLyrics;
        private set
        {
            if (!SetField(ref _hasLyrics, value))
                return;

            OnPropertyChanged(nameof(CanSwitchLyrics));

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
        if (Presentation == Presentation.Expanded && _settings.PlayerWheelVolume &&
            Keyboard.Modifiers == ModifierKeys.None && !_demo)
        {
            AdjustVolume(delta);
            return true;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || _service.SourceCount < 2)
            return false;

        TrackDirection = delta > 0 ? -1 : 1;
        if (_service.CycleSource(delta > 0 ? -1 : 1) is { } name)
        {
            _postToast?.Invoke(new Toast(
                ToastKind.Neutral, "MusicNote", Loc.T("music.source", name),
                Seconds: 2, Remember: false));
        }

        return true;
    }

    private readonly SemaphoreSlim _volumeGate = new(1, 1);

    private async void AdjustVolume(int delta)
    {
        var source = _info?.Source;
        await _volumeGate.WaitAsync();
        try
        {
            if (_info?.Source != source || Presentation != Presentation.Expanded)
                return;
            var level = string.IsNullOrWhiteSpace(source) ? null :
                await Task.Run(() => AudioMixer.AdjustPlayer(source, Math.Sign(delta) * 0.02f));
            if (_info?.Source == source && Presentation == Presentation.Expanded)
                ExpandedView.ShowLevel(level);
        }
        finally
        {
            _volumeGate.Release();
        }
    }

    /// <summary>Перейти на главную (плеер занимает остров, пока играет музыка).</summary>
    public void ShowHome() => RequestShow<HomeActivity>();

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

    public string SpectrumLook => Array.IndexOf(SpectrumBars.Looks, _settings.SpectrumStyle) >= 0 ? _settings.SpectrumStyle : "Bars";

    public CornerRadius CoverCornerSmall => new(_settings.RoundCover ? 11 : 6);

    /// <summary>Позиция трека вместе со сдвигом текста: по ней подсвечиваются слова строки.</summary>
    public double LyricSeconds =>
        _info is { } info ? (info.PositionNow() + TimeSpan.FromMilliseconds(_settings.LyricsOffsetMs)).TotalSeconds : 0;

    public bool LyricsReadAlong => _settings.LyricsReadAlong;

    public bool LyricsWordRoll => _settings.LyricsWordRoll;

    /// <summary>У острова есть талисман: справа от текста нужно больше места, там стоит его лицо.</summary>
    public bool FaceRoom => _settings.Mascot != "None";

    // Сколько места занимают обложка слева и справа эквалайзер или лицо талисмана.
    private double LyricInset => BaseInset + (FaceRoom ? FaceExtra : 0);

    public string BackdropStyle => Array.IndexOf(SpectrumBackdrop.Looks, _settings.MusicBackdropStyle) >= 0
        ? _settings.MusicBackdropStyle : SpectrumBackdrop.Looks[0];

    /// <summary>Живой фон раскрытого плеера: включён в настройках и есть спектр (или идёт демо).</summary>
    public bool BackdropVisible => _settings.MusicBackdrop && (_settings.SpectrumEnabled || _demo);

    private bool _hadSound;
    public event Action? SoundResumed;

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
                OnPropertyChanged(nameof(BeatScale));
            }
        }
    }

    public double BeatScale => _settings.CoverPulse && !Motion.Reduced && Presentation == Presentation.Expanded
        ? 1 + 0.024 * _bass : 1;

    public double AuraOpacity => Motion.Reduced ? 0.28 : 0.28 + 0.6 * _bass;
    public double AuraScale => Motion.Reduced ? 0.94 : 0.94 + 0.3 * _bass;

    internal int TrackDirection { get; private set; } = 1;

    public Task PreviousAsync()
    {
        TrackDirection = -1;
        return _info?.IsLocal == true ? LocalControl(PlayerCommand.Previous, MediaKeys.Key.Previous) : _service.PreviousAsync();
    }

    public Task TogglePlayPauseAsync() => _info?.IsLocal == true ? LocalControl(PlayerCommand.PlayPause, MediaKeys.Key.PlayPause) : _service.TogglePlayPauseAsync();

    public Task NextAsync()
    {
        TrackDirection = 1;
        return _info?.IsLocal == true ? LocalControl(PlayerCommand.Next, MediaKeys.Key.Next) : _service.NextAsync();
    }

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

    public void SeekFraction(double fraction)
    {
        var info = _info;
        // Локальный плеер перематывается только там, где у него есть для этого интерфейс (сейчас AIMP).
        if (info == null || !info.CanSeek || info.Duration <= TimeSpan.Zero)
            return;

        var target = TimeSpan.FromSeconds(info.Duration.TotalSeconds * Math.Clamp(fraction, 0, 1));
        _info = info with { Position = target, PositionAt = DateTime.UtcNow };
        UpdateTimeline();

        if (!_demo)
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
        // Даже вызов RequestAsync может задержать интерфейс при первом обращении к WinRT.
        return Task.Run(_service.StartAsync);
    }

    public void RefreshLayout()
    {
        OnPropertyChanged(nameof(SpectrumLook));
        OnPropertyChanged(nameof(CoverCornerSmall));
        OnPropertyChanged(nameof(BackdropVisible));
        OnPropertyChanged(nameof(BackdropStyle));
        OnPropertyChanged(nameof(AuraOpacity));
        OnPropertyChanged(nameof(AuraScale));
        OnPropertyChanged(nameof(BeatScale));
        OnPropertyChanged(nameof(FaceRoom));
        OnPropertyChanged(nameof(LyricsReadAlong));
        OnPropertyChanged(nameof(LyricsWordRoll));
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
        OnPropertyChanged(nameof(BeatScale));
        UpdateRunning();
        UpdateTimeline();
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
