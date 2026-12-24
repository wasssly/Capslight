using System.Runtime.InteropServices;
using System.Windows.Interop;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>Пункт меню значка в трее.</summary>
public sealed record TrayMenuItem(string Text, Action Click, bool Checked = false, bool Separator = false)
{
    public static TrayMenuItem Line { get; } = new("", () => { }, Separator: true);
}

/// <summary>
/// Значок Capslight в области уведомлений. Сделан на Shell_NotifyIcon без Windows Forms: окно для сообщений невидимое,
/// меню системное (TrackPopupMenuEx), поэтому выглядит как у остальных значков в трее. Левый клик вызывает click,
/// правый показывает меню из menu(). После перезапуска проводника значок добавляется заново.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int CallbackMessage = WM_APP + 1;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;

    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 0x1;
    private const uint NIF_ICON = 0x2;
    private const uint NIF_TIP = 0x4;

    private const uint MF_STRING = 0x0;
    private const uint MF_CHECKED = 0x8;
    private const uint MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2;
    private const uint TPM_RETURNCMD = 0x100;
    private const uint TPM_BOTTOMALIGN = 0x20;

    private readonly Action _click;
    private readonly Func<IReadOnlyList<TrayMenuItem>> _menu;
    private readonly HwndSource _window;
    private readonly int _taskbarCreated;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private bool _added;

    public TrayIcon(Action click, Func<IReadOnlyList<TrayMenuItem>> menu)
    {
        _click = click;
        _menu = menu;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        (_icon, _ownsIcon) = LoadAppIcon();

        // Обычное невидимое окно, а не окно только для сообщений: TaskbarCreated рассылается лишь окнам верхнего уровня.
        _window = new HwndSource(new HwndSourceParameters("CapslightTray")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        });
        _window.AddHook(WndProc);

        Add();
    }

    public void Dispose()
    {
        if (_added)
        {
            var data = Data(0);
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }

        _window.RemoveHook(WndProc);
        _window.Dispose();
        if (_ownsIcon && _icon != IntPtr.Zero)
            DestroyIcon(_icon);
    }

    /// <summary>Обновить подсказку (например, после смены языка).</summary>
    public void Refresh()
    {
        if (!_added)
            return;

        var data = Data(NIF_TIP);
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void Add()
    {
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        if (!_added)
            Log.Write("TrayIcon: значок не добавлен (Shell_NotifyIcon вернул false).");
    }

    private NotifyIconData Data(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NotifyIconData>(),
        hWnd = _window.Handle,
        uID = 1,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = "Capslight"
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _taskbarCreated)
        {
            // Проводник перезапустился и забыл все значки.
            Add();
            return IntPtr.Zero;
        }

        if (msg != CallbackMessage)
            return IntPtr.Zero;

        switch ((int)lParam.ToInt64() & 0xFFFF)
        {
            case WM_LBUTTONUP:
                _click();
                handled = true;
                break;
            case WM_RBUTTONUP:
                ShowMenu();
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var items = _menu();
        var menu = CreatePopupMenu();
        try
        {
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Separator)
                    AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
                else
                    AppendMenu(menu, MF_STRING | (item.Checked ? MF_CHECKED : 0), (UIntPtr)(uint)(i + 1), item.Text);
            }

            // Без этого меню не закрывается кликом мимо него (известная особенность Windows).
            SetForegroundWindow(_window.Handle);
            GetCursorPos(out var point);
            var command = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_BOTTOMALIGN,
                point.X, point.Y, _window.Handle, IntPtr.Zero);
            PostMessage(_window.Handle, 0, IntPtr.Zero, IntPtr.Zero);

            if (command > 0 && command <= items.Count)
                items[command - 1].Click();
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    // Значок приложения из exe (ApplicationIcon); если не вышло, стандартный значок Windows.
    private static (IntPtr Icon, bool Owned) LoadAppIcon()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path) && ExtractIconEx(path, 0, IntPtr.Zero, out var small, 1) > 0 && small != IntPtr.Zero)
                return (small, true);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "TrayIcon.LoadAppIcon");
        }

        return (LoadIcon(IntPtr.Zero, (IntPtr)32512), false); // IDI_APPLICATION, общий значок: не уничтожать
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
    private static extern uint ExtractIconEx(string file, int index, IntPtr large, out IntPtr small, uint count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")]
    private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string? text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
}
