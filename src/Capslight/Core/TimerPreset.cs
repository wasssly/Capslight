namespace Capslight.Core;

/// <summary>Готовый таймер в окне выбора времени: длительность и, если задано, название («Чай», 4:00).</summary>
public sealed class TimerPreset
{
    public string? Name { get; set; }

    public int Seconds { get; set; }

    public static List<TimerPreset> Defaults() => new()
    {
        new TimerPreset { Seconds = 5 * 60 },
        new TimerPreset { Seconds = 10 * 60 },
        new TimerPreset { Seconds = 15 * 60 },
        new TimerPreset { Seconds = 25 * 60 },
        new TimerPreset { Seconds = 45 * 60 }
    };
}
