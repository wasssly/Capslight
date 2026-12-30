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
    private int _quietSamples;
    private bool _silent;
    private bool _stalled;

    // На последнем кадре позиция может колебаться на несколько миллисекунд.
    private static bool BothAtEnd(MusicInfo previous, MusicInfo current)
    {
        var end = current.Duration - TimeSpan.FromMilliseconds(250);
        return end > TimeSpan.Zero && previous.Position >= end && current.Position >= end;
    }

    internal bool IsStalled(MusicInfo info, long now, Func<TelegramAudio?> readAudio, int hideAfterSeconds = 6)
    {
        var previous = _previous;
        _previous = info;
        if (!info.IsPlaying || !info.Source.Contains("telegram", StringComparison.OrdinalIgnoreCase) ||
            previous is not { IsPlaying: true } || previous.Source != info.Source ||
            previous.Title != info.Title || previous.Artist != info.Artist ||
            (previous.Position != info.Position && !BothAtEnd(previous, info)) ||
            previous.Duration != info.Duration || previous.Rate != info.Rate)
        {
            _positionSince = now;
            _nextCheck = now + 2000;
            _quietSamples = 0;
            _silent = _stalled = false;
        }
        else if (now >= _nextCheck)
        {
            var audio = readAudio();
            // Звонок и запись могут использовать один выход. Даём записи доиграть до расчётного конца.
            var sharedPlayback = audio == TelegramAudio.Shared && info.Duration > TimeSpan.Zero &&
                (now - _positionSince) * info.Rate < (info.Duration - info.Position).TotalMilliseconds;
            // Одиночный нулевой пик бывает и между словами. Требуем несколько замеров подряд.
            _quietSamples = audio == TelegramAudio.Quiet ? _quietSamples + 1 : 0;
            var silent = audio == TelegramAudio.Silent || (audio == TelegramAudio.Shared && !sharedPlayback)
                         || _quietSamples >= 5;
            if (audio == TelegramAudio.Media)
                _stalled = false;
            else if (silent && _silent && !_stalled)
            {
                _stalled = true;
                _slowAfter = now + hideAfterSeconds * 1000L;
            }
            _silent = silent;
            var interval = audio == TelegramAudio.Quiet && !_stalled ? 500 : 1500;
            _nextCheck = now + (_stalled && now >= _slowAfter ? 6000 : interval);
        }
        return _stalled;
    }
}
