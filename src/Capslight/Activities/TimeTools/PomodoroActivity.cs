using System.Media;
using System.Windows.Media;
using Capslight.Core;

namespace Capslight.Activities.TimeTools;

/// <summary>
/// Помодоро: работа (по умолчанию 25 минут), короткий перерыв (5), а после нескольких подходов
/// (по умолчанию 4) длинный перерыв (15). Фазы переключаются сами со звуком и карточкой;
/// в настройках можно отключить автозапуск следующей фазы.
/// </summary>
public sealed class PomodoroActivity : TimeToolActivity
{
    private enum Phase { Work, ShortBreak, LongBreak }

    private static readonly Brush WorkAccent = Frozen("#FF453A");
    private static readonly Brush WorkSoft = Frozen("#40FF453A");
    private static readonly Brush BreakAccent = Frozen("#30D158");
    private static readonly Brush BreakSoft = Frozen("#4030D158");

    private readonly AppSettings _settings;

    private Phase _phase = Phase.Work;
    private int _round = 1;
    private TimeSpan _total = TimeSpan.FromMinutes(25);
    private TimeSpan _remaining = TimeSpan.FromMinutes(25);
    private DateTime _endsAt;

    public PomodoroActivity(AppSettings settings, Action<Toast>? postToast)
        : base(postToast, WorkAccent, WorkSoft)
    {
        _settings = settings;
        StatusText = Loc.T("pomo.title");
    }

    public override string Id => "pomodoro";
    public override int Priority => -4;
    public override bool CanSkip => true;
    public override bool RingDrains => true;

    public override IEnumerable<MenuRow> MenuRows => new[]
    {
        new MenuRow(
            Loc.T("pomo.title"),
            () => State != TimeToolState.Idle ? TimeText : null,
            OnMenuClick)
    };

    private int Rounds => Math.Max(1, _settings.PomodoroRounds);

    private TimeSpan Length(Phase phase) => TimeSpan.FromMinutes(phase switch
    {
        Phase.Work => Math.Max(1, _settings.PomodoroWorkMinutes),
        Phase.ShortBreak => Math.Max(1, _settings.PomodoroShortBreakMinutes),
        _ => Math.Max(1, _settings.PomodoroLongBreakMinutes)
    });

    protected override void OnBegin()
    {
        _round = 1;
        EnterPhase(Phase.Work, running: true);
    }

    protected override void OnPause() => _remaining = _endsAt - DateTime.UtcNow;

    protected override void OnResume() => _endsAt = DateTime.UtcNow + _remaining;

    protected override void OnReset()
    {
        _phase = Phase.Work;
        _round = 1;
    }

    public override void Skip()
    {
        if (State == TimeToolState.Idle)
            return;

        Advance(announce: false);
    }

    protected override void OnTick()
    {
        if (State == TimeToolState.Running && DateTime.UtcNow >= _endsAt)
            Advance(announce: true);
        else
            Refresh();
    }

    private void Advance(bool announce)
    {
        var next = _phase switch
        {
            Phase.Work => _round >= Rounds ? Phase.LongBreak : Phase.ShortBreak,
            Phase.ShortBreak => Phase.Work,
            _ => Phase.Work
        };

        if (_phase == Phase.ShortBreak)
            _round++;
        else if (_phase == Phase.LongBreak)
            _round = 1;

        var auto = _settings.PomodoroAutoNext || !announce;
        EnterPhase(next, running: auto);
        State = auto ? TimeToolState.Running : TimeToolState.Paused;
        Refresh();

        if (announce)
            Announce(next);
    }

    private void EnterPhase(Phase phase, bool running)
    {
        _phase = phase;
        _total = Length(phase);
        _remaining = _total;
        _endsAt = DateTime.UtcNow + _total;

        var work = phase == Phase.Work;
        Accent = work ? WorkAccent : BreakAccent;
        AccentSoft = work ? WorkSoft : BreakSoft;
    }

    private void Announce(Phase phase)
    {
        try
        {
            SystemSounds.Asterisk.Play();
        }
        catch
        {
            // нет звукового устройства: остаётся карточка
        }

        var minutes = (int)_total.TotalMinutes;
        var toast = phase == Phase.Work
            ? new Toast(ToastKind.Neutral, "Timer", Loc.T("pomo.toastWork"), Loc.T("timer.minutes", minutes))
            : new Toast(ToastKind.Good, "Coffee", Loc.T(phase == Phase.LongBreak ? "pomo.toastLongBreak" : "pomo.toastBreak"),
                Loc.T("timer.minutes", minutes));

        PostToast?.Invoke(toast);
    }

    protected override void Refresh()
    {
        var remaining = State == TimeToolState.Running ? _endsAt - DateTime.UtcNow : _remaining;
        if (remaining < TimeSpan.Zero)
            remaining = TimeSpan.Zero;

        // Секунды округляются вверх, чтобы 25:00 не превращалось в 24:59 сразу после старта.
        var shown = TimeSpan.FromSeconds(Math.Ceiling(remaining.TotalSeconds));
        TimeText = Clock(shown);
        BubbleText = TimeText;
        Progress = _total.TotalSeconds > 0 ? Math.Clamp(remaining.TotalSeconds / _total.TotalSeconds, 0, 1) : 0;

        StatusText = _phase switch
        {
            Phase.Work => Loc.T("pomo.work", _round, Rounds),
            Phase.ShortBreak => Loc.T("pomo.break"),
            _ => Loc.T("pomo.longBreak")
        };

        if (State == TimeToolState.Paused)
            StatusText += " · " + Loc.T("stopwatch.paused");
    }
}
