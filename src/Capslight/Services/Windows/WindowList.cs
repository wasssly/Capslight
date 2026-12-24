using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;

namespace Capslight.Services;

public sealed record OpenWindow(IntPtr Handle, string Title, string ProcessName, ImageSource? Icon);

public static class WindowList
{
    private const int GwlExStyle = -20;
    private const long WsExToolWindow = 0x80, WsExAppWindow = 0x40000;
    private const uint WmClose = 0x0010;

    private static readonly Dictionary<string, ImageSource?> Icons = new();

    public static List<OpenWindow> Enumerate(int max = 14)
    {
        var result = new List<OpenWindow>();
        var own = (uint)Environment.ProcessId;

        EnumWindows((window, _) =>
        {
            if (result.Count >= max || !IsWindowVisible(window))
                return true;

            var length = GetWindowTextLength(window);
            if (length == 0)
                return true;

            var style = GetWindowLongPtr(window, GwlExStyle).ToInt64();
            var hasOwner = GetWindow(window, 4) != IntPtr.Zero;
            if ((style & WsExToolWindow) != 0 && (style & WsExAppWindow) == 0)
                return true;

            if (hasOwner && (style & WsExAppWindow) == 0)
                return true;

            if (DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true; // окно другого рабочего стола или спрятанное

            GetWindowThreadProcessId(window, out var processId);
            if (processId == own)
                return true;

            var title = new StringBuilder(length + 1);
            GetWindowText(window, title, title.Capacity);

            var name = ProcessNameOf(processId, out var path);
            if (name is "Progman" or "explorer" && title.ToString() is "Program Manager" or "Пуск" or "Start")
                return true;

            result.Add(new OpenWindow(window, title.ToString(), name, IconOf(name, path)));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    public static void Close(IntPtr window) => PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);

    /// <summary>Win+D: свернуть все окна (повтор возвращает их).</summary>
    public static void ShowDesktop()
    {
        const byte Win = 0x5B, D = 0x44;
        const uint KeyUp = 2;
        keybd_event(Win, 0, 0, UIntPtr.Zero);
        keybd_event(D, 0, 0, UIntPtr.Zero);
        keybd_event(D, 0, KeyUp, UIntPtr.Zero);
        keybd_event(Win, 0, KeyUp, UIntPtr.Zero);
    }

    public static void Lock() => LockWorkStation();

    /// <summary>Нажимает клавишу мультимедиа (например, 0xAD — выключить звук).</summary>
    public static void PressKey(byte key)
    {
        keybd_event(key, 0, 0, UIntPtr.Zero);
        keybd_event(key, 0, 2, UIntPtr.Zero);
    }

    private static string ProcessNameOf(uint processId, out string? path)
    {
        path = null;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            try
            {
                path = process.MainModule?.FileName;
            }
            catch
            {
                // процесс запущен от администратора: путь недоступен
            }

            return process.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static ImageSource? IconOf(string name, string? path)
    {
        lock (Icons)
        {
            if (Icons.TryGetValue(name, out var cached) && (cached != null || path == null))
                return cached;
        }

        var icon = path == null ? null : ShellIcon.Get(path);
        lock (Icons)
            Icons[name] = icon;

        return icon;
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
