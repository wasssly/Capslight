using System.Windows.Media.Animation;

namespace Capslight.Controls;

/// <summary>
/// Кривые движения в духе iOS, перенесённые из окна острова Lumisense. Ими меняется строка текста песни:
/// появление замедляется к концу, уход ускоряется, а сдвиг колоды идёт на пружине без перелёта.
/// </summary>
internal static class AppleMotion
{
    /// <summary>Обычное «ease» и сильное замедление к концу: для смены и появления текста.</summary>
    public static readonly IEasingFunction Standard = new BezierEase(0.25, 0.1, 0.25, 1);

    public static readonly IEasingFunction Decelerate = new BezierEase(0.16, 1, 0.3, 1);

    /// <summary>Уход: сначала медленно, к концу быстрее.</summary>
    public static readonly IEasingFunction Accelerate = new BezierEase(0.4, 0, 1, 1);

    /// <summary>Пружина без перелёта (доля демпфирования 1).</summary>
    public static readonly IEasingFunction Smooth = new SpringEase(1.0);
}

/// <summary>Кубическая кривая Безье с контрольными точками (x1, y1) и (x2, y2), как cubic-bezier в CSS.</summary>
internal sealed class BezierEase(double x1, double y1, double x2, double y2) : IEasingFunction
{
    private readonly KeySpline _spline = new(x1, y1, x2, y2);

    public double Ease(double normalizedTime) => _spline.GetSplineProgress(Math.Clamp(normalizedTime, 0, 1));
}

/// <summary>
/// Ход пружины с единичной целью, растянутый на всю длительность анимации: к её концу колебания затухают до 0,1 %.
/// Поэтому одна функция годится для любой длительности: меняется только время, а не форма движения.
/// </summary>
internal sealed class SpringEase : IEasingFunction
{
    // exp(-6,9) ≈ 0,001.
    private const double Settle = 6.9;

    private readonly double _ratio, _natural, _tail;

    public SpringEase(double dampingRatio)
    {
        _ratio = Math.Clamp(dampingRatio, 0.3, 1);
        _natural = Settle / _ratio;
        _tail = 1 - Raw(1);
    }

    public double Ease(double normalizedTime)
    {
        var t = Math.Clamp(normalizedTime, 0, 1);
        return Raw(t) + _tail * t;
    }

    private double Raw(double t)
    {
        var decay = Math.Exp(-Settle * t);
        if (_ratio >= 0.999)
            return 1 - decay * (1 + _natural * t);

        var root = Math.Sqrt(1 - _ratio * _ratio);
        var damped = _natural * root;
        return 1 - decay * (Math.Cos(damped * t) + _ratio / root * Math.Sin(damped * t));
    }
}
