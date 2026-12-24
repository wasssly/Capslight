using System.Diagnostics;
using System.Windows.Media;
using Capslight.Controls;
using Capslight.Core;

namespace Capslight;

public partial class MainWindow
{
    private void Animate()
    {
        if (_animating)
            return;

        _animating = true;
        _probeLast = Stopwatch.GetTimestamp();
        _lastFrame = _time.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnFrame;
    }

    // Провалы кадров попадают в журнал (не чаще раза в секунду): по ним видно, на каком виде остров зависает и виновата ли
    // сборка мусора. Приём из Lumisense.
    private long _probeLast;
    private long _probeLoggedAt;
    private TimeSpan _probeGc;

    private void ProbeFrame()
    {
        var now = Stopwatch.GetTimestamp();
        var delta = (now - _probeLast) / (double)Stopwatch.Frequency;
        _probeLast = now;

        var gc = GC.GetTotalPauseDuration();
        if (delta is > 0.1 and < 1.0 && Environment.TickCount64 - _probeLoggedAt > 1000)
        {
            _probeLoggedAt = Environment.TickCount64;
            Log.Write($"Остров: кадр занял {delta * 1000:0} мс, из них сборка мусора {(gc - _probeGc).TotalMilliseconds:0} мс");
        }

        _probeGc = gc;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        ProbeFrame();

        // «Снизить движение»: все пружины сразу встают в цель, кадры больше не нужны.
        if (Motion.Reduced)
        {
            _musicOpen.Snap(_musicOpen.Target);
            _artSize.Snap(_artSize.Target);
            _w.Snap(_w.Target);
            _h.Snap(_h.Target);
            _r.Snap(_r.Target);
            _scale.Snap(_scale.Target);
            _dragX.Snap(_dragX.Target);
            _dragY.Snap(_dragY.Target);
            _offset.Snap(_offset.Target);
            _split.Snap(_split.Target);
            _bubbleScale.Snap(_bubbleScale.Target);
            ApplyShape();

            CompositionTarget.Rendering -= OnFrame;
            _animating = false;
            return;
        }

        var now = _time.Elapsed.TotalSeconds;
        var dt = Math.Min(now - _lastFrame, 0.05) * Motion.Speed;
        _lastFrame = now;

        if (dt <= 0)
            return;

        var moving = _w.Advance(dt);
        moving |= _musicOpen.Advance(dt);
        moving |= _artSize.Advance(dt);
        moving |= _h.Advance(dt);
        moving |= _r.Advance(dt);
        moving |= _scale.Advance(dt);
        moving |= _dragX.Advance(dt);
        moving |= _dragY.Advance(dt);
        moving |= _offset.Advance(dt);
        moving |= _split.Advance(dt);
        moving |= _bubbleScale.Advance(dt);

        ApplyShape();

        if (moving)
            return;

        CompositionTarget.Rendering -= OnFrame; // в покое кадры не тратим
        _animating = false;
    }
}
