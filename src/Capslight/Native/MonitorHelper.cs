using System.Runtime.InteropServices;

namespace Capslight.Native;

/// <summary>Список мониторов и размещение окна острова по центру верхнего края выбранного монитора.</summary>
internal static class MonitorHelper
{
    public sealed record MonitorInfo(int Left, int Top, int Width, int Height, bool IsPrimary);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    private const uint MonitorInfoPrimary = 1;

    /// <summary>Мониторы в порядке: основной первым, дальше как отдаёт Windows.</summary>
    public static List<MonitorInfo> GetMonitors()
    {
        var list = new List<MonitorInfo>();

        MonitorEnumProc callback = (IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            if (!GetMonitorInfo(monitor, ref info))
                return true;

            list.Add(new MonitorInfo(
                info.Monitor.Left,
                info.Monitor.Top,
                info.Monitor.Right - info.Monitor.Left,
                info.Monitor.Bottom - info.Monitor.Top,
                (info.Flags & MonitorInfoPrimary) != 0));

            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);

        return list.OrderByDescending(m => m.IsPrimary).ToList();
    }

    /// <summary>Ставит окно по центру верхнего края монитора, размер окна не меняет.</summary>
    public static void PlaceTopCenter(IntPtr hwnd, MonitorInfo monitor)
    {
        var width = NativeMethods.GetWindowWidth(hwnd);
        if (width <= 0)
            return;

        NativeMethods.MoveTo(hwnd, monitor.Left + (monitor.Width - width) / 2, monitor.Top);
    }
}
