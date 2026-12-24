using System.Diagnostics;
using System.IO;
using System.Windows;
using Capslight.Core;
using Capslight.Services.Updates;

namespace Capslight.Services;

/// <summary>Перезапуск программы: запускает новый экземпляр и закрывает текущий.</summary>
public static class AppRestart
{
    public static void Run()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                Log.Write("Перезапуск: путь к exe неизвестен.");
                return;
            }

            // Новый экземпляр ждёт, пока этот отпустит мьютекс единственного экземпляра (как после обновления).
            var arguments = UpdateService.AfterUpdateArgument;

            // Запуск через «dotnet Capslight.dll» (из среды разработки): exe это dotnet, а программа в первом аргументе.
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                && Environment.GetCommandLineArgs() is { Length: > 0 } args)
            {
                arguments = $"\"{args[0]}\" {arguments}";
            }

            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AppRestart");
            return; // не закрываем программу, если новый экземпляр не запустился
        }

        Application.Current.Shutdown();
    }
}
