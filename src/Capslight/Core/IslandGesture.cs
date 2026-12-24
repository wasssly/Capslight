namespace Capslight.Core;

internal sealed class IslandGesture
{
    private long _sampleTime;
    private double _sample;
    private double _velocity;
    private double _distance;
    public bool Dragging { get; private set; }
    public bool Vertical { get; private set; }

    public void Begin(long now)
    {
        Dragging = Vertical = false;
        _sampleTime = now;
        _sample = _velocity = _distance = 0;
    }

    public void Move(double x, double y, long now)
    {
        if (!Dragging)
        {
            if (Math.Max(Math.Abs(x), Math.Abs(y)) < 6)
                return;
            Vertical = Math.Abs(y) > Math.Abs(x);
            Dragging = true;
        }

        _distance = Vertical ? y : x;
        var elapsed = now - _sampleTime;
        if (elapsed >= 16)
        {
            _velocity = elapsed > 120 ? 0 : (_distance - _sample) / elapsed;
            _sample = _distance;
            _sampleTime = now;
        }
    }

    public int Direction
    {
        get
        {
            var flick = _distance * _velocity > 0 && Math.Abs(_velocity) >= 0.55;
            return Math.Abs(_distance) >= (flick ? 16 : 36) ? Math.Sign(_distance) : 0;
        }
    }

    public double Pull => _distance / (1 + Math.Abs(_distance) / 86);
}
