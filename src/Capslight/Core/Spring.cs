namespace Capslight.Core;

/// <summary>
/// Пружина, на которой построено каждое движение острова: размер, скругление, нажатие, «пузырь».
/// Интегрируется мелкими шагами, поэтому устойчива при любой частоте кадров.
/// </summary>
public sealed class Spring
{
    private const double SubStep = 1.0 / 240.0;
    private const double RestDistance = 0.005;
    private const double RestVelocity = 0.05;

    public Spring(double value, double stiffness = 300, double damping = 24)
    {
        Value = value;
        Target = value;
        Stiffness = stiffness;
        Damping = damping;
    }

    public double Value { get; set; }
    public double Velocity { get; set; }
    public double Target { get; set; }
    public double Stiffness { get; private set; }
    public double Damping { get; private set; }

    /// <summary>Затухание для заданной жёсткости: 1 = без перелёта, меньше 1 = лёгкая «упругость».</summary>
    public static double DampingFor(double stiffness, double ratio) => 2 * Math.Sqrt(stiffness) * ratio;

    /// <summary>Сменить характер движения на лету (на росте острова одно, на сжатии другое).</summary>
    public void Tune(double stiffness, double damping)
    {
        Stiffness = stiffness;
        Damping = damping;
    }

    public void Snap(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0;
    }

    public bool IsSettled =>
        Math.Abs(Value - Target) < RestDistance && Math.Abs(Velocity) < RestVelocity;

    /// <summary>Продвигает пружину на dt секунд. Возвращает true, пока она ещё движется.</summary>
    public bool Advance(double dt)
    {
        while (dt > 0)
        {
            var h = Math.Min(SubStep, dt);
            var acceleration = -Stiffness * (Value - Target) - Damping * Velocity;
            Velocity += acceleration * h;
            Value += Velocity * h;
            dt -= h;
        }

        if (!IsSettled)
            return true;

        Snap(Target);
        return false;
    }
}
