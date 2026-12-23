using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Threading;

namespace Capslight.Core;

/// <summary>
/// Пишет в журнал операции потока интерфейса дольше порога: с их приоритетом и тем, из какого нашего кода операция поставлена
/// в очередь. По этому видно, раскладка это и отрисовка (Render, внутри WPF) или чей-то наш отложенный вызов. Идея из
/// Lumisense: подвисания при появлении новой строки текста ищутся по этому журналу, а не вслепую.
/// </summary>
internal static class UiStallProbe
{
    private const double ThresholdMs = 60;
    private const long LogGapMs = 250;
    private const int PosterFrames = 3;

    private static readonly Stack<(long Started, DispatcherPriority Priority)> Running = new();
    private static readonly ConditionalWeakTable<DispatcherOperation, string> Posters = new();
    private static long _lastLoggedAt;

    public static void Install(Dispatcher dispatcher)
    {
        dispatcher.Hooks.OperationPosted += (_, e) =>
        {
            // Ввод и отрисовку WPF ставит сам и очень часто: их источник не нужен.
            if (e.Operation.Priority is DispatcherPriority.Render or DispatcherPriority.Input or DispatcherPriority.Send)
                return;

            Posters.AddOrUpdate(e.Operation, DescribePoster());
        };
        dispatcher.Hooks.OperationStarted += (_, e) => Running.Push((Stopwatch.GetTimestamp(), e.Operation.Priority));
        dispatcher.Hooks.OperationCompleted += (_, e) =>
        {
            if (Running.Count == 0)
                return;

            var (started, priority) = Running.Pop();
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (elapsed < ThresholdMs || Environment.TickCount64 - _lastLoggedAt < LogGapMs)
                return;

            _lastLoggedAt = Environment.TickCount64;
            var poster = Posters.TryGetValue(e.Operation, out var who) ? who : "внутри WPF";
            Log.Write($"Поток интерфейса: операция с приоритетом {priority} заняла {elapsed:0} мс (поставлена из: {poster})");
        };
    }

    private static string DescribePoster()
    {
        var names = new List<string>();
        foreach (var frame in new StackTrace(false).GetFrames())
        {
            var type = frame.GetMethod()?.DeclaringType;
            if (type?.Namespace?.StartsWith("Capslight", StringComparison.Ordinal) != true || type == typeof(UiStallProbe))
                continue;

            names.Add($"{(type.DeclaringType ?? type).Name}.{frame.GetMethod()!.Name}");
            if (names.Count == PosterFrames)
                break;
        }

        return names.Count == 0 ? "внутри WPF" : string.Join(" ← ", names);
    }
}
