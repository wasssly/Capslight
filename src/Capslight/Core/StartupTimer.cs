using System.Diagnostics;

namespace Capslight.Core;

/// <summary>
/// Вехи запуска в журнале: миллисекунды с старта процесса и с прошлой вехи.
/// Первая показывает время до кода острова, остальные какой модуль или служба тормозит.
/// </summary>
public static class StartupTimer
{
    private static readonly DateTime ProcessStart = Process.GetCurrentProcess().StartTime.ToUniversalTime();
    private static double _lastMs;

    public static void Mark(string what)
    {
        var sinceStart = (DateTime.UtcNow - ProcessStart).TotalMilliseconds;
        var step = sinceStart - _lastMs;
        _lastMs = sinceStart;
        Log.Write($"Startup {sinceStart:0} ms (+{step:0}): {what}");
    }
}
