using Capslight.Core;

namespace Capslight.Activities.TimeTools;

/// <summary>Секундомер: считает вверх, пауза и сброс. Кольцо делает полный оборот за минуту.</summary>
public sealed class StopwatchActivity : TimeToolActivity
{
    private DateTime _startedAt;
    private TimeSpan _accumulated;

    public StopwatchActivity(Action<Toast>? postToast)
        : base(postToast, Frozen("#0A84FF"), Frozen("#400A84FF"))
    {
        StatusText = Loc.T("stopwatch.title");
    }

    public override string Id => "stopwatch";
    public override int Priority => -6;

    public override IEnumerable<MenuRow> MenuRows => new[]
    {
        new MenuRow(
            Loc.T("stopwatch.title"),
            () => State != TimeToolState.Idle ? TimeText : null,
            OnMenuClick)
    };

    private TimeSpan Elapsed => State == TimeToolState.Running
        ? _accumulated + (DateTime.UtcNow - _startedAt)
        : _accumulated;

    protected override void OnBegin()
    {
        _accumulated = TimeSpan.Zero;
        _startedAt = DateTime.UtcNow;
    }

    protected override void OnPause() => _accumulated = Elapsed;

    protected override void OnResume() => _startedAt = DateTime.UtcNow;

    protected override void OnReset()
    {
        _accumulated = TimeSpan.Zero;
        TimeText = "0:00";
        BubbleText = "0:00";
        Progress = 0;
    }

    protected override void OnTick() => Refresh();

    protected override void Refresh()
    {
        var elapsed = Elapsed;
        TimeText = Clock(elapsed);
        BubbleText = elapsed.TotalHours >= 1 ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}" : TimeText;
        StatusText = State == TimeToolState.Paused ? Loc.T("stopwatch.paused") : Loc.T("stopwatch.title");
        Progress = (elapsed.TotalSeconds % 60) / 60.0;
    }
}
