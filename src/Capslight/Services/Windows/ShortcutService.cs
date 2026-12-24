using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Ярлыки Capslight на рабочем столе и в меню «Пуск». Capslight это один exe без установщика, поэтому при первом
/// запуске опубликованного файла программа сама предлагает создать ярлыки; позже они же есть в настройках.
/// Ярлык указывает на сам exe: самообновление заменяет файл на месте, и ярлык остаётся рабочим.
/// </summary>
public static class ShortcutService
{
    private const string FileName = "Capslight.lnk";

    public static string DesktopPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), FileName);

    public static string StartMenuPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), FileName);

    public static bool DesktopExists => File.Exists(DesktopPath);

    public static bool StartMenuExists => File.Exists(StartMenuPath);

    /// <summary>Создать (или обновить) ярлык. Возвращает false, если не вышло; причина в журнале.</summary>
    public static bool Create(string shortcutPath)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                return false;

            Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);

            var link = (IShellLinkW)new ShellLink();
            link.SetPath(exe);
            link.SetWorkingDirectory(Path.GetDirectoryName(exe)!);
            link.SetDescription("Capslight");
            link.SetIconLocation(exe, 0);
            ((IPersistFile)link).Save(shortcutPath, true);
            return true;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException)
        {
            Log.Write(ex, "ShortcutService.Create");
            return false;
        }
    }

    /// <summary>Предложить ярлыки один раз: только для опубликованного exe и не после обновления.</summary>
    public static void OfferOnFirstRun(AppSettings settings, bool canInstall)
    {
        if (settings.ShortcutsOffered || !canInstall)
            return;

        // Спрашиваем один раз, что бы ни ответил человек: повторные вопросы на каждый запуск раздражают.
        settings.ShortcutsOffered = true;
        settings.Save();

        if (DesktopExists && StartMenuExists)
            return;

        var desktop = new CheckBox { Content = Loc.T("shortcuts.desktop"), IsChecked = !DesktopExists, IsEnabled = !DesktopExists, Margin = new Thickness(0, 10, 0, 0) };
        var start = new CheckBox { Content = Loc.T("shortcuts.start"), IsChecked = !StartMenuExists, IsEnabled = !StartMenuExists, Margin = new Thickness(0, 6, 0, 0) };

        var create = new Button { Content = Loc.T("shortcuts.create"), IsDefault = true, MinWidth = 96, Margin = new Thickness(0, 0, 8, 0) };
        var skip = new Button { Content = Loc.T("shortcuts.skip"), IsCancel = true, MinWidth = 96 };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(create);
        buttons.Children.Add(skip);

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = Loc.T("shortcuts.question"), TextWrapping = TextWrapping.Wrap, MaxWidth = 340 });
        content.Children.Add(desktop);
        content.Children.Add(start);
        content.Children.Add(buttons);

        var window = new Window
        {
            Title = "Capslight",
            Content = content,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Topmost = true,
            ShowInTaskbar = true
        };

        create.Click += (_, _) =>
        {
            if (desktop.IsChecked == true && desktop.IsEnabled)
                Create(DesktopPath);

            if (start.IsChecked == true && start.IsEnabled)
                Create(StartMenuPath);

            window.DialogResult = true;
        };

        window.ShowDialog();
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int count, IntPtr data, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int count);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int count);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int count);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCommand);
        void SetShowCmd(int showCommand);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid classId);

        [PreserveSig]
        int IsDirty();

        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }
}
