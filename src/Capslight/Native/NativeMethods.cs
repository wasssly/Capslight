using System.Runtime.InteropServices;

namespace Capslight.Native;

internal static class NativeMethods
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;

    // QUERY_USER_NOTIFICATION_STATE
    private const int QUNS_BUSY = 2;                    // на весь экран открыто приложение
    private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3; // полноэкранный Direct3D
    private const int QUNS_PRESENTATION_MODE = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    /// <summary>Окно не забирает фокус и не появляется в Alt-Tab.</summary>
    public static void MakeNoActivateToolWindow(IntPtr hwnd)
    {
        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    /// <summary>
    /// Пока пользователь вводит текст (название таймера), окну нужно взять фокус: снимаем «не активировать» и
    /// выводим окно на передний план. После ввода вызывается MakeNoActivateToolWindow, и остров снова не мешает.
    /// </summary>
    public static void AllowTyping(IntPtr hwnd)
    {
        var style = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, style & ~WS_EX_NOACTIVATE);
        SetForegroundWindow(hwnd);
    }

    /// <summary>Windows иногда сбрасывает «поверх всех окон», поэтому подтверждаем периодически.</summary>
    public static void KeepTopmost(IntPtr hwnd)
        => SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

    public static bool IsFullscreenAppRunning()
    {
        try
        {
            if (SHQueryUserNotificationState(out var state) != 0)
                return false;

            return state is QUNS_BUSY or QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Фактическая ширина окна в пикселях (с учётом масштаба экрана). 0, если узнать не удалось.</summary>
    public static int GetWindowWidth(IntPtr hwnd)
        => GetWindowRect(hwnd, out var rect) ? rect.Right - rect.Left : 0;

    /// <summary>
    /// Переставить окно (в пикселях), не трогая размер: размер окну задаёт WPF по масштабу монитора,
    /// и пересчитывать его самим опасно (ошибка в масштабе обрезала бы остров).
    /// </summary>
    public static void MoveTo(IntPtr hwnd, int x, int y)
        => SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

    /// <summary>false, если батареи нет (стационарный ПК) или статус получить не удалось.</summary>
    public static bool TryGetPowerStatus(out bool onAcPower, out int percent)
    {
        onAcPower = false;
        percent = -1;

        try
        {
            if (!GetSystemPowerStatus(out var status))
                return false;

            if ((status.BatteryFlag & 128) != 0)
                return false; // 128 = системной батареи нет

            onAcPower = status.ACLineStatus == 1;
            percent = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : -1;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
