using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Выключает у Telegram и Discord настройку Windows «Показывать баннеры уведомлений», пока их показывает остров.
/// Уведомления остаются в центре уведомлений и в базе. При выходе и выключении настройки баннеры возвращаются.
/// </summary>
internal static class BannerSettings
{
    private const string Root = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private static readonly string[] Apps = { "telegram", "discord" };

    private const string Backup = @"Software\Capslight\BannerBackup";
    private const int Missing = -1;
    private static readonly object Gate = new();

    private static Process? _watcher;

    private static void EnsureWatcher()
    {
        if (_watcher is { HasExited: false })
            return;

        _watcher?.Dispose();
        _watcher = null;
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException();
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true
        };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        start.ArgumentList.Add(Program.WatchBanners);
        _watcher = Process.Start(start) ?? throw new InvalidOperationException();
    }

    private static void StopWatcher()
    {
        if (_watcher == null)
            return;

        using var watcher = _watcher;
        _watcher = null;
        using var pipe = watcher.StandardInput.BaseStream;
        pipe.WriteByte(1);
        pipe.Flush();
    }

    internal static void Watch()
    {
        try
        {
            // При штатном восстановлении приходит байт, при гибели процесса Windows закрывает канал.
            using var pipe = Console.OpenStandardInput();
            if (pipe.ReadByte() >= 0)
                return;

            // Новый экземпляр мог уже начать управлять баннерами.
            using var instance = new Mutex(false, Program.InstanceName);
            try
            {
                if (!instance.WaitOne(TimeSpan.FromSeconds(2)))
                    return;
            }
            catch (AbandonedMutexException)
            {
                // Владение перешло к нам после сбоя.
            }

            try
            {
                Apply(false, new AppSettings());
            }
            finally
            {
                instance.ReleaseMutex();
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "BannerSettings.Watch");
        }
    }

    public static void Apply(bool hide, AppSettings settings)
    {
        lock (Gate)
        {
            try
            {
                hide &= settings.NotificationsEnabled;
                using var backup = hide
                    ? Registry.CurrentUser.CreateSubKey(Backup)
                    : Registry.CurrentUser.OpenSubKey(Backup, writable: true);
                if (backup == null || (!hide && backup.ValueCount == 0))
                {
                    StopWatcher();
                    return;
                }

                using var root = Registry.CurrentUser.OpenSubKey(Root);
                if (root == null)
                    return;

                var saved = new HashSet<string>(backup.GetValueNames(), StringComparer.OrdinalIgnoreCase);
                var handlers = MessengerToasts.KnownHandlers;
                var names = root.GetSubKeyNames();
                // Если приложение удалили, старое значение не должно примениться к новой установке.
                foreach (var orphan in saved.Except(names, StringComparer.OrdinalIgnoreCase))
                    backup.DeleteValue(orphan, false);

                foreach (var name in names)
                {
                    var app = Apps.FirstOrDefault(a => name.Contains(a, StringComparison.OrdinalIgnoreCase))
                        ?? handlers.FirstOrDefault(h => h.Handler.Equals(name, StringComparison.OrdinalIgnoreCase)).Kind;
                    var suppress = hide && (app == "telegram" && settings.NotifyTelegram ||
                                            app == "discord" && settings.NotifyDiscord);
                    if (!suppress && !saved.Contains(name))
                        continue;

                    try
                    {
                        using var key = root.OpenSubKey(name, writable: true);
                        if (key == null)
                            continue;
                        if (suppress && (saved.Contains(name) || key.GetValue("ShowBanner") is null or 1))
                            EnsureWatcher();
                        Update(key, backup, name, suppress);
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"Баннеры Windows: {ex.GetType().Name}");
                    }
                }

                if (backup.ValueCount == 0)
                    StopWatcher();
            }
            catch (Exception ex)
            {
                Log.Write(ex, "BannerSettings.Apply");
            }
        }
    }

    internal static void Update(RegistryKey key, RegistryKey backup, string name, bool suppress)
    {
        var original = backup.GetValue(name);
        var current = key.GetValue("ShowBanner");
        if (suppress)
        {
            // Отсутствие параметра означает системное значение по умолчанию.
            if (original != null || current is not (null or 1))
                return;
            // После аварийного выхода копия должна пережить процесс.
            backup.SetValue(name, current ?? Missing, RegistryValueKind.DWord);
            key.SetValue("ShowBanner", 0, RegistryValueKind.DWord);
        }
        else if (original is Missing or 1)
        {
            // Ручное изменение в параметрах Windows имеет приоритет.
            if (current is 0)
            {
                if (original is 1)
                    key.SetValue("ShowBanner", 1, RegistryValueKind.DWord);
                else
                    key.DeleteValue("ShowBanner", false);
            }
            backup.DeleteValue(name, false);
        }
    }
}
