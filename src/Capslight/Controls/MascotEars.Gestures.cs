namespace Capslight.Controls;

public sealed partial class MascotEars
{
    private double BlinkAt(double seconds)
    {
        if (_blinkStart < 0 && seconds >= _blinkAt && _sleep < 0.5f && _gesture != GestureKind.Yawn)
        {
            _blinkStart = seconds;
            _doubleBlink = _random.NextDouble() < 0.2;
        }

        if (_blinkStart < 0)
            return 0;

        var t = seconds - _blinkStart;
        if (t >= BlinkSeconds)
        {
            if (_doubleBlink)
            {
                _doubleBlink = false;
                _blinkStart = seconds;
                return 0;
            }

            _blinkStart = -1;
            _blinkAt = seconds + 3 + _random.NextDouble() * 3;
            return 0;
        }

        return Math.Sin(Math.PI * t / BlinkSeconds);
    }

    private static double Length(GestureKind kind) => kind switch
    {
        GestureKind.Twitch => 0.42,
        GestureKind.Look => 2.45,
        GestureKind.Yawn => 2.0,
        GestureKind.Dream => 0.8,
        GestureKind.Enjoy => 1.65,
        GestureKind.Shake => 0.72,
        _ => 0
    };

    // Редкие короткие жесты: по одному за раз, всегда в подходящем настроении.
    private (double Ear, double Whiskers, double Look, double Yawn, double Squint, double Enjoy, double Shake, double Tint) RunGestures(double seconds, bool asleep)
    {
        if (_gesture != GestureKind.None && seconds >= _gestureStart + Length(_gesture))
            _gesture = GestureKind.None;

        if (_gesture == GestureKind.None && !Motion.Reduced)
        {
            int Side() => _random.Next(2) == 0 ? -1 : 1;
            var idle = !Playing && !Paused;

            if (_shakeQueued && !asleep)
                Begin(GestureKind.Shake, seconds, Side());
            else if (!asleep && !Playing && seconds >= _napAt - YawnLead && !double.IsPositiveInfinity(_napAt))
                Begin(GestureKind.Yawn, seconds, 1);
            else if (asleep && seconds >= _nextDream)
            {
                Begin(GestureKind.Dream, seconds, Side());
                _nextDream = seconds + 12 + _random.NextDouble() * 16;
            }
            else if (idle && !asleep && seconds < _napAt - 4 && seconds >= _nextLook)
            {
                Begin(GestureKind.Look, seconds, Side());
                _nextLook = seconds + 10 + _random.NextDouble() * 6;
            }
            else if (idle && !asleep && seconds >= _nextEar)
            {
                Begin(GestureKind.Twitch, seconds, Side());
                _nextEar = seconds + 5 + _random.NextDouble() * 5;
            }
            else if (Playing && seconds >= _nextEnjoy && (_beat > 0.2f || _vibe > 0.25f))
            {
                Begin(GestureKind.Enjoy, seconds, 1);
                _nextEnjoy = seconds + 7 + _random.NextDouble() * 8;
            }
        }

        if (_gesture == GestureKind.None || Motion.Reduced)
            return default;

        var t = (seconds - _gestureStart) / Length(_gesture);
        var side = _gestureSide;
        return _gesture switch
        {
            GestureKind.Twitch => (side * Flick(t), 0, 0, 0, 0, 0, 0, 0),
            GestureKind.Look => (0, 0, side * (Window(t, 0, 0.17, 0.36, 0.51) - 0.8 * Window(t, 0.44, 0.6, 0.82, 1)), 0, 0, 0, 0, 0),
            GestureKind.Yawn => (0, 0, 0, Window(t, 0.12, 0.5, 0.61, 0.83), Window(t, 0, 0.32, 0.88, 1), 0, 0, 0),
            GestureKind.Dream => (side * Flick(t), side * Math.Sin(t * Math.Tau * 3) * Math.Sin(t * Math.PI), 0, 0, 0, 0, 0, 0),
            GestureKind.Enjoy => (0, 0, 0, 0, 0, Window(t, 0, 0.18, 0.8, 1), 0, 0),
            GestureKind.Shake => (0, 0, 0, 0, 0, 0, Math.Sin(t * Math.Tau * 3) * Window(t, 0, 0.12, 0.22, 0.82), Window(t, 0, 0.14, 0.32, 1)),
            _ => default
        };
    }

    private void Begin(GestureKind kind, double seconds, int side)
    {
        _gesture = kind;
        _gestureStart = seconds;
        _gestureSide = side;
        if (kind == GestureKind.Shake)
            _shakeQueued = false;
    }

    private static double Flick(double t) => Window(t, 0, 0.16, 0.19, 0.45) + 0.55 * Window(t, 0.46, 0.6, 0.62, 1);

    // Плавное «окно»: нарастает от start до up, держится до down, спадает к end.
    private static double Window(double t, double start, double up, double down, double end)
    {
        var x = Math.Clamp(Math.Min((t - start) / (up - start), (end - t) / (end - down)), 0, 1);
        return x * x * (3 - 2 * x);
    }
}
