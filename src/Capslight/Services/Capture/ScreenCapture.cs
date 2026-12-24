using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>Снимок экрана одной кнопкой: выбранная область уходит в PNG и в буфер обмена.</summary>
public static class ScreenCapture
{
    public static string ScreenshotFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Capslight");

    internal static string NewPath(string folder, string extension)
    {
        var stem = $"Capslight {DateTime.Now:yyyy-MM-dd HH-mm-ss-fff}";
        var path = Path.Combine(folder, stem + extension);
        for (var i = 2; File.Exists(path) || File.Exists(Path.ChangeExtension(path, ".wav")); i++)
            path = Path.Combine(folder, $"{stem} ({i}){extension}");
        return path;
    }

    public static string? Screenshot(string mode, out bool copied)
    {
        copied = false;
        try
        {
            var area = mode == "All"
                ? (X: GetSystemMetrics(76), Y: GetSystemMetrics(77), Width: GetSystemMetrics(78), Height: GetSystemMetrics(79))
                : MonitorUnderCursor();
            using var bitmap = new System.Drawing.Bitmap(area.Width, area.Height);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(area.X, area.Y, 0, 0, bitmap.Size);

            Directory.CreateDirectory(ScreenshotFolder);
            var path = NewPath(ScreenshotFolder, ".png");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);

            copied = CopyToClipboard(path);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or ArgumentException)
        {
            Log.Write(ex, "ScreenCapture.Screenshot");
            return null;
        }
    }

    // Из файла, а не из Bitmap: так картинка в буфере не зависит от закрытого объекта GDI.
    private static bool CopyToClipboard(string path)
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
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Write(ex, "ScreenCapture.CopyToClipboard");
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    internal static (int X, int Y, int Width, int Height) MonitorUnderCursor()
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
