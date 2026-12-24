using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Windows.Devices.Enumeration.Pnp;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>Нагрузка процессора, память, диск и сеть для панели «Система». Опрос раз в секунду из панели.</summary>
internal sealed class SystemStats
{
    private ulong _idle, _kernel, _user;
    private long _bytes;
    private long _bytesAt;

    public double Cpu { get; private set; }
    public double Memory { get; private set; }
    public double Disk { get; private set; }
    public string DiskLabel { get; private set; } = "C:";
    public double NetDownKb { get; private set; }

    public void Update()
    {
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var i = ToUlong(idle);
            var k = ToUlong(kernel);
            var u = ToUlong(user);

            if (_kernel != 0 || _user != 0)
            {
                var total = (k - _kernel) + (u - _user); // ядро включает простой
                var busy = total - (i - _idle);
                Cpu = total == 0 ? 0 : Math.Clamp(busy * 100.0 / total, 0, 100);
            }

            _idle = i;
            _kernel = k;
            _user = u;
        }

        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (GlobalMemoryStatusEx(ref status))
            Memory = status.MemoryLoad;

        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(root);
            DiskLabel = root.TrimEnd('\\');
            Disk = drive.TotalSize == 0 ? 0 : (drive.TotalSize - drive.AvailableFreeSpace) * 100.0 / drive.TotalSize;
        }
        catch
        {
            // диск недоступен: оставляем прошлое значение
        }

        try
        {
            long received = 0;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    received += nic.GetIPStatistics().BytesReceived;
            }

            var now = Environment.TickCount64;
            if (_bytesAt != 0 && now > _bytesAt)
                NetDownKb = Math.Max(0, (received - _bytes) / 1024.0 / ((now - _bytesAt) / 1000.0));

            _bytes = received;
            _bytesAt = now;
        }
        catch
        {
            // сеть недоступна
        }
    }

    private static ulong ToUlong(FileTime time) => ((ulong)time.High << 32) | time.Low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low, High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

/// <summary>
/// Заряд подключённых по Bluetooth наушников и устройств. Windows хранит процент в свойстве узла устройства
/// {104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2; у устройств, которые заряд не сообщают, его просто нет. Опрос тяжёлый
/// (перебор устройств), поэтому результат живёт две минуты.
/// </summary>
internal static class BluetoothBattery
{
    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    private static List<(string Name, int Percent)> _cached = new();
    private static DateTime _cachedAt = DateTime.MinValue;
    private static bool _busy;

    public static IReadOnlyList<(string Name, int Percent)> Cached => _cached;

    /// <summary>Обновляет заряд в фоне, если данные устарели; результат берётся из <see cref="Cached"/>.</summary>
    public static async Task RefreshAsync()
    {
        if (_busy || DateTime.UtcNow - _cachedAt < Lifetime)
            return;

        _busy = true;
        try
        {
            var found = await PnpObject.FindAllAsync(PnpObjectType.Device, new[] { BatteryKey, "System.ItemNameDisplay" });
            var list = new List<(string, int)>();

            foreach (var device in found)
            {
                if (!device.Properties.TryGetValue(BatteryKey, out var value) || value == null)
                    continue;

                var percent = Convert.ToInt32(value);
                if (percent is < 0 or > 100)
                    continue;

                var name = device.Properties.TryGetValue("System.ItemNameDisplay", out var n) ? n?.ToString() : null;
                list.Add((string.IsNullOrWhiteSpace(name) ? device.Id : name!, percent));
            }

            _cached = list.GroupBy(d => d.Item1).Select(g => g.First()).ToList();
            Log.Write($"Заряд Bluetooth-устройств: {(_cached.Count == 0 ? "ни одно не сообщает заряд" : string.Join(", ", _cached.Select(d => $"{d.Name} {d.Percent}%")))}");
        }
        catch (Exception ex)
        {
            Log.Write(ex, "BluetoothBattery.Refresh");
        }
        finally
        {
            _cachedAt = DateTime.UtcNow;
            _busy = false;
        }
    }
}
