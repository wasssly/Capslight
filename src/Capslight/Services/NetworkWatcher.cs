using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Показывает, когда сеть пропала или вернулась, сменился тип подключения (Wi-Fi / Ethernet)
/// и когда включился или выключился VPN. Дребезг событий Windows сглаживается таймером.
/// </summary>
public sealed class NetworkWatcher : IDisposable
{
    private sealed record State(bool Online, string Kind, bool Vpn);

    private static readonly Regex VpnName = new(
        "vpn|wireguard|openvpn|tap-windows|wintun|tailscale|zerotier|nordlynx|proton|warp|anyconnect|fortinet|globalprotect|pulse secure",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly Action<Toast> _post;
    private readonly Func<bool> _notifyNetwork;
    private readonly Func<bool> _notifyVpn;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private State _state;

    public NetworkWatcher(Action<Toast> post, Func<bool> notifyNetwork, Func<bool> notifyVpn)
    {
        _post = post;
        _notifyNetwork = notifyNetwork;
        _notifyVpn = notifyVpn;
        _state = Snapshot();
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Evaluate();
        };
    }

    public void Start()
    {
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
        => Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            _debounce.Stop();
            _debounce.Start();
        });

    private void Evaluate()
    {
        var next = Snapshot();
        var previous = _state;
        _state = next;

        if (_notifyNetwork() && next.Online != previous.Online)
        {
            _post(next.Online
                ? new Toast(ToastKind.Good, IconFor(next.Kind), Loc.T(next.Kind == "Ethernet" ? "toast.ethernet" : "toast.wifi"), Launch: "ms-settings:network")
                : new Toast(ToastKind.Warning, "WifiOff", Loc.T("toast.noNetwork"), Launch: "ms-settings:network"));
        }
        else if (_notifyNetwork() && next.Online && next.Kind != previous.Kind && next.Kind.Length > 0)
        {
            _post(new Toast(ToastKind.Neutral, IconFor(next.Kind), Loc.T(next.Kind == "Ethernet" ? "toast.ethernet" : "toast.wifi"), Launch: "ms-settings:network"));
        }

        if (_notifyVpn() && next.Vpn != previous.Vpn)
        {
            _post(next.Vpn
                ? new Toast(ToastKind.Good, "Shield", Loc.T("toast.vpnOn"), Launch: "ms-settings:network-vpn")
                : new Toast(ToastKind.Neutral, "Shield", Loc.T("toast.vpnOff"), Launch: "ms-settings:network-vpn"));
        }
    }

    private static string IconFor(string kind) => kind == "Ethernet" ? "Ethernet" : "Wifi";

    private static State Snapshot()
    {
        var kind = string.Empty;
        var vpn = false;

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                if (nic.NetworkInterfaceType == NetworkInterfaceType.Ppp
                    || VpnName.IsMatch(nic.Description + " " + nic.Name))
                {
                    vpn = true;
                    continue;
                }

                if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel || kind.Length > 0)
                    continue;

                var hasGateway = nic.GetIPProperties().GatewayAddresses
                    .Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any));

                if (hasGateway)
                {
                    kind = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                        ? "Wifi"
                        : "Ethernet";
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "NetworkWatcher.Snapshot");
        }

        return new State(NetworkInterface.GetIsNetworkAvailable(), kind, vpn);
    }

    public void Dispose()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _debounce.Stop();
    }
}
