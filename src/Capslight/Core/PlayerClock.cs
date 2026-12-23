using Capslight.Services;

namespace Capslight.Core;

/// <summary>
/// Позиция трека у плеера, который не отдаёт время системе (так у Lumisense), поэтому его время читается из окна.
/// Окну нельзя верить всегда: пока оно скрыто, свёрнуто или плеер в трее, плеер ползунок и подписи не обновляет, и
/// показание стоит на месте. Если слепо следовать ему, часы острова каждые полсекунды отбрасывались бы назад (текст
/// песни дёргается), а длительность нового трека была бы старой (подбирался бы не тот текст).
///
/// Поэтому часы острова ведутся сами: трек начинается с нуля в момент сообщения о нём, пауза и продолжение берутся из
/// системы (там они точны). Показание окна принимается, только пока оно «живое», то есть недавно менялось: тогда часы
/// сверяются с ним (<see cref="PositionSync"/>). Застывшее показание отбрасывается, и часы идут сами.
/// Перемотку, сделанную в скрытом окне плеера, узнать нельзя: часы будут отставать или спешить, пока окно не покажут.
/// </summary>
public sealed class PlayerClock
{
    private static readonly TimeSpan LiveFor = TimeSpan.FromSeconds(2.4);
    private static readonly TimeSpan FreshTrack = TimeSpan.FromSeconds(8);

    private readonly object _gate = new();
    private string _key = string.Empty;
    private TimeSpan _anchor;
    private DateTime _anchorAt;
    private bool _playing;
    private double _rate = 1;
    private DateTime _trackAt;
    private TimeSpan _duration;
    private TimeSpan? _lastPosition;
    private TimeSpan? _lastDuration;
    private DateTime _liveUntil = DateTime.MinValue;
    private bool _awaitingLive = true;

    /// <summary>Результат: позиция сейчас, длительность (0, если неизвестна) и «живо» ли было показание окна.</summary>
    public readonly record struct Result(TimeSpan Position, TimeSpan Duration, bool Live);

    /// <summary>
    /// Сводит показание окна плеера с часами. <paramref name="changedAt"/>: когда пришло сообщение о новом треке
    /// (система сообщает о нём сразу, а остров публикует трек позже, после загрузки обложки).
    /// </summary>
    public Result Resolve(string key, bool playing, double rate, RemoteState? state, DateTime readAt, DateTime now,
        DateTime changedAt, TimeSpan knownDuration)
    {
        lock (_gate)
        {
            if (key != _key)
                StartTrack(key, playing, rate, now, changedAt);
            else if (playing != _playing || Math.Abs(rate - _rate) > 0.001)
                Transition(playing, rate, now);

            var live = false;
            if (state != null)
            {
                var first = _lastPosition == null;
                var changed = !first && (state.Position != _lastPosition || state.Duration != _lastDuration);
                _lastPosition = state.Position;
                _lastDuration = state.Duration;

                if (changed || first)
                    _liveUntil = readAt + LiveFor;

                live = readAt <= _liveUntil;

                // В первые секунды нового трека окно ещё могло показывать конец прошлого: настоящее показание не может
                // уйти дальше, чем трек успел проиграть. Первое показание за всё время (запуск посреди трека) верим.
                if (live && !first && readAt - _trackAt < FreshTrack
                    && state.Position > readAt - _trackAt + TimeSpan.FromSeconds(3))
                {
                    live = false;
                }

                if (live)
                    Follow(state, readAt);
            }

            return new Result(PositionAt(now), _duration > TimeSpan.Zero ? _duration : knownDuration, live);
        }
    }

    /// <summary>Остров сам перемотал трек: часы переходят на новую позицию.</summary>
    public void Seeked(TimeSpan position, DateTime now)
    {
        lock (_gate)
        {
            _anchor = position;
            _anchorAt = now;
        }
    }

    private void StartTrack(string key, bool playing, double rate, DateTime now, DateTime changedAt)
    {
        _key = key;
        var age = now - changedAt;
        _trackAt = age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(6) ? changedAt : now;
        _anchor = TimeSpan.Zero;
        _anchorAt = _trackAt;
        _playing = playing;
        _rate = rate;
        _duration = TimeSpan.Zero;
        _awaitingLive = true;
    }

    private void Transition(bool playing, double rate, DateTime now)
    {
        _anchor = PositionAt(now);
        _anchorAt = now;
        _playing = playing;
        _rate = rate;
    }

    private void Follow(RemoteState state, DateTime readAt)
    {
        var estimate = PositionAt(readAt);
        var target = _awaitingLive || !_playing
            ? PositionSync.Start(state.Position, state.Coarse)
            : PositionSync.Follow(estimate, state.Position, state.Coarse, out _);

        _awaitingLive = false;
        _anchor = target;
        _anchorAt = readAt;

        if (state.Duration > TimeSpan.FromSeconds(1))
            _duration = state.Duration;
    }

    private TimeSpan PositionAt(DateTime at)
    {
        if (!_playing)
            return _anchor;

        var elapsed = Math.Max(0, (at - _anchorAt).TotalSeconds);
        return _anchor + TimeSpan.FromSeconds(elapsed * _rate);
    }
}
