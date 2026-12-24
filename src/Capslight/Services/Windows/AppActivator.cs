using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Выводит окно приложения на передний план или запускает его по идентификатору из медиасессии.
/// Браузер откроется без конкретной вкладки: снаружи это не позволяют.
/// </summary>
internal static class AppActivator
{
    private const int ShowRestore = 9;

    /// <summary>Адрес внутри самого Capslight, например «settings/updates» (запись «capslight:settings/updates»).</summary>
    public const string InternalScheme = "capslight:";

    /// <summary>Клик по записи, которая ведёт внутрь Capslight: главное окно открывает нужное место.</summary>
    public static event Action<string>? InternalLaunch;

    public static bool Activate(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;

        try
        {
            var window = FindWindow(source);
            if (window != IntPtr.Zero)
            {
                Bring(window);
                return true;
            }

            // Приложение из Store: идентификатор вида «Пакет!Приложение», его открывает проводник.
            if (source.Contains('!'))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{source}") { UseShellExecute = true });
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AppActivator.Activate");
        }

        return false;
    }

    /// <summary>
    /// Сначала выводим окно приложения (source), а если его нет (трей, закрыто), открываем target:
    /// адрес (tg://, ms-settings:network), идентификатор приложения или файл (откроется папка).
    /// </summary>
    public static bool Open(string? source, string? target)
    {
        if (!string.IsNullOrWhiteSpace(source) && Activate(source))
            return true;

        return !string.IsNullOrWhiteSpace(target) && Launch(target);
    }

    public static bool Launch(string target)
    {
        // Внутренние адреса не уходят в систему: их знает только главное окно, остальное игнорируется.
        if (target.StartsWith(InternalScheme, StringComparison.OrdinalIgnoreCase))
        {
            InternalLaunch?.Invoke(target[InternalScheme.Length..].Trim().ToLowerInvariant());
            return true;
        }

        try
        {
            if (System.IO.File.Exists(target))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
                return true;
            }

            if (target.Contains(':') && !target.Contains('!'))
            {
                // Адрес открывает приложение, которое его обслуживает, в том числе из трея.
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                return true;
            }

            if (target.Contains('!') || target.Contains('.'))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"shell:AppsFolder\\{target}") { UseShellExecute = true });
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AppActivator.Launch " + target);
        }

        return false;
    }

    private static IntPtr FindWindow(string source)
    {
        var processIds = new HashSet<uint>();
        foreach (var name in PlayerRemote.ProcessNameCandidates(source).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                foreach (var process in Process.GetProcessesByName(name))
                    processIds.Add((uint)process.Id);
            }
            catch
            {
                // нет такого процесса: пробуем следующее имя
            }
        }

        if (processIds.Count == 0)
            return IntPtr.Zero;

        var best = IntPtr.Zero;
        long bestArea = 0;

        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var processId);
            if (!processIds.Contains(processId) || GetWindowTextLength(window) == 0 || GetWindow(window, 4) != IntPtr.Zero)
                return true; // чужое, без заголовка или окно-«владелец» (вспомогательные окна пропускаем)

            // Свёрнутое окно тоже годится: Bring его восстановит; скрытое в трей (невидимое) пропускаем.
            if (!IsWindowVisible(window) && !IsIconic(window))
                return true;

            if (!GetWindowRect(window, out var rect))
                return true;

            var area = (long)Math.Max(1, rect.Right - rect.Left) * Math.Max(1, rect.Bottom - rect.Top);
            if (area > bestArea)
            {
                best = window;
                bestArea = area;
            }

            return true;
        }, IntPtr.Zero);

        return best;
    }

    public static void Bring(IntPtr window)
    {
        if (IsIconic(window))
            ShowWindow(window, ShowRestore);

        // Остров принимает щелчок, а значит система разрешает передать фокус; если нет, срабатывает запасной путь.
        if (!SetForegroundWindow(window))
            SwitchToThisWindow(window, true);
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool altTab);
}
