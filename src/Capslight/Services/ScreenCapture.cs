using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>Снимок экрана одной кнопкой: монитор под курсором уходит в PNG и в буфер обмена.</summary>
public static class ScreenCapture
{
    public static string ScreenshotFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Capslight");

    /// <summary>Сделать снимок монитора, на котором сейчас курсор. Возвращает путь к файлу или null при ошибке.</summary>
    public static string? Screenshot()
    {
        try
        {
            var area = MonitorUnderCursor();
            using var bitmap = new System.Drawing.Bitmap(area.Width, area.Height);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(area.X, area.Y, 0, 0, bitmap.Size);

            Directory.CreateDirectory(ScreenshotFolder);
            var path = Path.Combine(ScreenshotFolder, $"Capslight {DateTime.Now:yyyy-MM-dd HH-mm-ss}.png");
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);

            CopyToClipboard(path);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or ArgumentException)
        {
            Log.Write(ex, "ScreenCapture.Screenshot");
            return null;
        }
    }

    // Из файла, а не из Bitmap: так картинка в буфере не зависит от закрытого объекта GDI.
    private static void CopyToClipboard(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            System.Windows.Clipboard.SetImage(image);
        }
        catch (ExternalException ex)
        {
            Log.Write(ex, "ScreenCapture.CopyToClipboard"); // буфер занят другой программой, файл всё равно сохранён
        }
    }

    private static (int X, int Y, int Width, int Height) MonitorUnderCursor()
    {
        GetCursorPos(out var point);
        var monitor = MonitorFromPoint(point, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            throw new ExternalException("Не удалось определить монитор для снимка.");

        var rect = info.Monitor;
        return (rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
