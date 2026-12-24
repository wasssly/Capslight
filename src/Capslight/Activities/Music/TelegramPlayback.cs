namespace Capslight.Activities.Music;

// Только для последовательных опросов MusicService. При неизвестной длительности часы острова
// идут даже после конца сообщения, поэтому сравниваем исходные позиции Windows.
internal sealed class TelegramPlayback
{
    private MusicInfo? _previous;
    private long _nextCheck;
    private bool _silent;
    private bool _stalled;

    internal bool IsStalled(MusicInfo info, long now, Func<bool?> hasAudio)
    {
        var previous = _previous;
        _previous = info;
        if (!info.IsPlaying || !info.Source.Contains("telegram", StringComparison.OrdinalIgnoreCase) ||
            previous is not { IsPlaying: true } || previous.Source != info.Source ||
            previous.Title != info.Title || previous.Artist != info.Artist ||
            previous.Position != info.Position || previous.Duration != info.Duration)
        {
            _nextCheck = now + 2000;
            _silent = _stalled = false;
        }
        else if (now >= _nextCheck)
        {
            _nextCheck = now + 1500;
            var active = hasAudio();
            if (active == true)
                _stalled = false;
            else if (active == false && _silent)
                _stalled = true;
            _silent = active == false;
        }
        return _stalled;
    }
}
