using System.Windows;
using System.Windows.Threading;
using Capslight.Core;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace Capslight.Services;

/// <summary>
/// Показывает, когда включился или выключился мобильный хот-спот Windows.
/// Системного события для этого нет, поэтому состояние опрашивается раз в несколько секунд.
/// </summary>
public sealed class HotspotWatcher : IDisposable
{
    private readonly Action<Toast> _post;
    private readonly Func<bool> _enabled;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool? _on;
    private bool _busy;

    public HotspotWatcher(Action<Toast> post, Func<bool> enabled)
    {
        _post = post;
        _enabled = enabled;
        _timer.Tick += (_, _) => _ = PollAsync();
    }

    public void Start()
    {
        _ = PollAsync();
        _timer.Start();
    }

    private async Task PollAsync()
    {
        if (_busy)
            return;

        _busy = true;
        try
        {
            var on = await Task.Run(IsHotspotOn);
            var previous = _on;
            _on = on;

            if (previous != null && previous != on && _enabled())
            {
                _post(on
                    ? new Toast(ToastKind.Good, "Wifi", Loc.T("toast.hotspotOn"), Launch: "ms-settings:network-mobilehotspot")
                    : new Toast(ToastKind.Neutral, "WifiOff", Loc.T("toast.hotspotOff"), Launch: "ms-settings:network-mobilehotspot"));
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "HotspotWatcher.Poll");
        }
        finally
        {
            _busy = false;
        }
    }

    private static bool IsHotspotOn()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile == null)
                return false;

            var manager = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
            return manager.TetheringOperationalState == TetheringOperationalState.On;
        }
        catch
        {
            // нет подключения или хот-спот не поддерживается этим адаптером
            return false;
        }
    }

    public void Dispose() => _timer.Stop();
}
