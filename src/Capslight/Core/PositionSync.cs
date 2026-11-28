namespace Capslight.Core;

/// <summary>
/// Позицию ведут часы острова, плеер время от времени сообщает свою. Часы правятся только при настоящем
/// расхождении (перемотка, пауза, новый трек): плеер округляет время, и текст иначе дёргался бы.
/// </summary>
public static class PositionSync
{
    private static readonly TimeSpan Half = TimeSpan.FromSeconds(0.5);

    /// <summary>Позиция старта (новый трек, возобновление): при секундной точности это середина секунды.</summary>
    public static TimeSpan Start(TimeSpan reported, bool coarse) => coarse ? reported + Half : reported;

    /// <summary>
    /// Куда двигаться, если трек уже идёт по нашим часам. Точное время: часы поправляются, если разошлись больше чем на
    /// 0,4 с. Округлённое до секунды: настоящая позиция лежит в промежутке от reported до reported + 1 с, и пока часы
    /// внутри него, их не трогаем.
    /// </summary>
    public static TimeSpan Follow(TimeSpan clock, TimeSpan reported, bool coarse, out bool corrected)
    {
        if (coarse)
        {
            var inside = clock >= reported - TimeSpan.FromSeconds(0.25) && clock <= reported + TimeSpan.FromSeconds(1.25);
            corrected = !inside;
            return inside ? clock : reported + Half;
        }

        var near = (clock - reported).Duration() <= TimeSpan.FromSeconds(0.4);
        corrected = !near;
        return near ? clock : reported;
    }
}
