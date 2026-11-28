using System.Windows.Threading;
using Capslight.Core;
using Capslight.Native;

namespace Capslight.Services;

/// <summary>
/// Следит за зарядкой: подключили или отключили, батарея полная, разряжается до 20% и 10%.
/// Опрос раз в 2 секунды дешёвый; на ПК без батареи ничего не показывает.
/// </summary>
public sealed class PowerWatcher
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Action<Toast> _post;

    private bool? _onAc;
    private bool _warned20;
    private bool _warned10;
    private bool _notifiedFull;

    public PowerWatcher(Action<Toast> post)
    {
        _post = post;
        _timer.Tick += (_, _) => Poll();
    }

    public void Start()
    {
        Poll();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    private void Poll()
    {
        if (!NativeMethods.TryGetPowerStatus(out var onAc, out var percent))
            return;

        var value = percent >= 0 ? $"{percent}%" : null;

        if (_onAc is bool previous && previous != onAc)
        {
            _post(onAc
                ? new Toast(ToastKind.Good, "BatteryCharging", Loc.T("toast.charging"), value, Launch: "ms-settings:powersleep")
                : new Toast(ToastKind.Neutral, "BatteryFull", Loc.T("toast.onBattery"), value, Launch: "ms-settings:powersleep"));

            if (!onAc)
                _notifiedFull = false;
        }

        _onAc = onAc;

        if (percent < 0)
            return;

        if (onAc)
        {
            _warned20 = false;
            _warned10 = false;

            if (percent >= 100 && !_notifiedFull)
            {
                _notifiedFull = true;
                _post(new Toast(ToastKind.Good, "BatteryFull", Loc.T("toast.fullyCharged"), "100%", Launch: "ms-settings:powersleep"));
            }
            else if (percent < 95)
            {
                _notifiedFull = false;
            }

            return;
        }

        if (percent > 25)
        {
            _warned20 = false;
            _warned10 = false;
        }

        if (percent <= 10 && !_warned10)
        {
            _warned10 = true;
            _warned20 = true;
            _post(new Toast(ToastKind.Critical, "BatteryAlert", Loc.T("toast.batteryVeryLow"), $"{percent}%", Launch: "ms-settings:batterysaver"));
        }
        else if (percent <= 20 && !_warned20)
        {
            _warned20 = true;
            _post(new Toast(ToastKind.Warning, "BatteryAlert", Loc.T("toast.batteryLow"), $"{percent}%", Launch: "ms-settings:batterysaver"));
        }
    }
}
