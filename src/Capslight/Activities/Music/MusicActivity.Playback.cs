using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Music;

public sealed partial class MusicActivity
{
    // Играющее у системы важнее играющего у локального плеера, оно важнее поставленного на паузу.
    private void Reconcile()
    {
        if (_demo)
            return;

        Apply(SelectSource(_smtcInfo, _localInfo));
    }

    internal static MusicInfo? SelectSource(MusicInfo? system, MusicInfo? local) =>
        system?.IsPlaying == true ? system : local?.IsPlaying == true ? local : system ?? local;

    [GeneratedRegex(@"\s*[\[(](?:клип|официальный клип|official (?:music )?video|music video)(?:[ ,·-]+\d{4})?[\])]\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VideoLabel();

    internal static (string Title, string Artist) DisplayTrack(string title, string artist, string source)
    {
        var cleanArtist = LyricsMatcher.CleanArtist(artist);
        title = title.Trim();
        var name = VideoLabel().Replace(title, "").Trim();
        if (name.Length == 0)
            return (title, artist);

        var video = name.Length < title.Length;
        var youtube = source.Contains("youtube", StringComparison.OrdinalIgnoreCase);
        // Тире может быть частью названия. Без совпадения с исполнителем нужна подсказка от самого видео.
        for (var i = 1; i < name.Length - 1; i++)
        {
            if (name[i] is not ('-' or '–' or '—') || !char.IsWhiteSpace(name[i - 1]) || !char.IsWhiteSpace(name[i + 1]))
                continue;

            var prefix = name[..i].TrimEnd();
            var song = name[(i + 1)..].TrimStart();
            if (prefix.Equals(cleanArtist, StringComparison.OrdinalIgnoreCase))
                return (song, cleanArtist);
            if (video || youtube && (cleanArtist.Length == 0 ||
                cleanArtist.Equals("YouTube Music", StringComparison.OrdinalIgnoreCase)))
                return (song, prefix);
        }

        return (name, cleanArtist.Length == 0 ? artist : cleanArtist);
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
        var metadataChanged = _info == null || _info.Title != info.Title ||
                              _info.Artist != info.Artist || _info.Source != info.Source;
        _info = info;
        OnPropertyChanged(nameof(CanSeek)); // источник мог смениться: у локального плеера перематывать можно не всегда

        if (metadataChanged)
            (Title, Artist) = DisplayTrack(info.Title, info.Artist, info.Source);
        if (newTrack)
            TrackDirection = 1;
        IsPlaying = info.IsPlaying;

        if (coverChanged)
        {
            Cover = info.Cover;
            var bitmap = info.Cover as BitmapSource;
            _coverLook = bitmap != null ? ColorExtractor.IslandLook(bitmap) : null;
            SetAccent(bitmap != null ? ColorExtractor.Extract(bitmap) : Colors.Transparent);
            PushCoverLook();
        }

        var hadTrack = _trackKey.Length > 0;
        if (newTrack)
        {
            _trackKey = $"{info.Artist}|{info.Title}";
            _lyrics = Array.Empty<LyricLine>();
            ResetVariants();
            HasLyrics = false;
            OnPropertyChanged(nameof(Lyrics));
            _lyricWidth = 0;
            LyricIndex = -1;
            _lastPositionSeen = TimeSpan.Zero;
            _suppressLyricsUntil = 0;
            SetLyricsHidden(false);
            CurrentLine = string.Empty;
            StartLyricsFetch(info);
        }
        else if (!_demo && _lyricsDuration < MinLyricsDuration && info.Duration >= MinLyricsDuration)
        {
            // Плеер сообщил длительность уже после названия: без неё нельзя отличить версии трека, ищем текст заново.
            StartLyricsFetch(info);
        }

        if (newTrack)
        {
            // Карточка с обложкой при смене трека: только когда остров свёрнут и показывает музыку.
            // Если карточка прежнего трека ещё на экране (быстро переключили несколько треков подряд), музыка уже не в
            // свёрнутом виде, но карточку надо обновить на новый трек, иначе она осталась бы на предыдущем.
            if (hadTrack && info.IsPlaying && !_demo && _settings.NotifyTrackChange
                && (Presentation == Presentation.Compact || Environment.TickCount64 - _trackToastAt < 3500))
            {
                _trackToastAt = Environment.TickCount64;
                _postToast?.Invoke(new Toast(ToastKind.Neutral, "MusicNote", Title,
                    string.IsNullOrWhiteSpace(Artist) ? null : Artist, info.Cover, Remember: false));
            }
        }

        if (info.IsPlaying)
        {
            _graceTimer.Stop();
            IsActive = true;
        }
        else
            ScheduleHide();

        UpdateTimeline();
        UpdateRunning();
    }

    private void ScheduleHide()
    {
        // Повторные сообщения о паузе и догрузка обложки не должны продлевать показ.
        if (!IsActive || _demo || _graceTimer.IsEnabled)
            return;

        _graceTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.MusicHideAfterPauseSeconds, 2, 120));
        _graceTimer.Start();
    }

    private void ResetTrack()
    {
        _info = null;
        _trackKey = string.Empty;
        _endedKey = null;
        _lyricsCts?.Cancel();
        _lyrics = Array.Empty<LyricLine>();
        ResetVariants();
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
            ScheduleHide();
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

            // Время от плеера чуть «дрожит» (особенно у плееров без системной шкалы): на границе строк позиция
            // откатывалась назад, и строка прыгала туда-сюда. Откат меньше секунды считаем дрожью, а не перемоткой.
            if (ReferenceEquals(_heldLyrics, _lyrics) && index >= 0 && index < _heldIndex && _heldIndex < _lyrics.Count
                && at >= _lyrics[_heldIndex].Time - TimeSpan.FromSeconds(1))
            {
                index = _heldIndex;
            }

            _heldLyrics = _lyrics;
            _heldIndex = index;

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

        // Между текстом и названием не переключаемся чаще, чем раз в 0,8 секунды: иначе при дрожащей позиции
        // они мигали бы по очереди и на миг показывались вместе. Новый трек (другое название) переключает сразу.
        var shown = named ? Title : line;
        if (_line.Text.Length > 0 && named != _line.IsTitle && tick - _kindChangedAt < 800
            && _line.IsTitle == (_line.Text == Title))
        {
            return;
        }

        if (named != _line.IsTitle)
            _kindChangedAt = tick;

        SetLine(shown, named, seconds);
    }

    private long _trackToastAt;
    private IReadOnlyList<LyricLine>? _heldLyrics;
    private int _heldIndex = -1;
    private long _kindChangedAt;
}
