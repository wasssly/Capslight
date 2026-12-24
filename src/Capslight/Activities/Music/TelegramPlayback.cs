using Capslight.Services;

namespace Capslight.Activities.Music;

// Только для последовательных опросов MusicService. При неизвестной длительности часы острова
// идут даже после конца сообщения, поэтому сравниваем исходные позиции Windows.
internal sealed class TelegramPlayback
{
    private MusicInfo? _previous;
    private long _nextCheck;
    private long _positionSince;
    private long _slowAfter;
    private bool _silent;
    private bool _stalled;

    internal bool IsStalled(MusicInfo info, long now, Func<TelegramAudio?> readAudio, int hideAfterSeconds = 6)
    {
        var previous = _previous;
        _previous = info;
        if (!info.IsPlaying || !info.Source.Contains("telegram", StringComparison.OrdinalIgnoreCase) ||
            previous is not { IsPlaying: true } || previous.Source != info.Source ||
            previous.Title != info.Title || previous.Artist != info.Artist ||
            previous.Position != info.Position || previous.Duration != info.Duration || previous.Rate != info.Rate)
        {
            _positionSince = now;
            _nextCheck = now + 2000;
            _silent = _stalled = false;
        }
        else if (now >= _nextCheck)
        {
            var audio = readAudio();
            // Звонок и запись могут использовать один выход. Даём записи доиграть до расчётного конца.
            var sharedPlayback = audio == TelegramAudio.Shared && info.Duration > TimeSpan.Zero &&
                (now - _positionSince) * info.Rate < (info.Duration - info.Position).TotalMilliseconds;
            var silent = audio == TelegramAudio.Silent || (audio == TelegramAudio.Shared && !sharedPlayback);
            if (audio == TelegramAudio.Media)
                _stalled = false;
            else if (silent && _silent && !_stalled)
            {
                _stalled = true;
                _slowAfter = now + hideAfterSeconds * 1000L;
            }
            _silent = silent;
            _nextCheck = now + (_stalled && now >= _slowAfter ? 6000 : 1500);
        }
        return _stalled;
    }
}
