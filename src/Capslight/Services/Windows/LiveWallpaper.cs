using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Capslight.Core;
using Capslight.Native;

namespace Capslight.Services;

internal static class LiveWallpaper
{
    private const int Columns = 24, Rows = 8;

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    private static bool IsDesktop(Point point, int[] engineIds, StringBuilder name)
    {
        var window = WindowFromPoint(point);
        GetWindowThreadProcessId(window, out var pid);
        if (engineIds.Contains((int)pid))
            return true;

        // У значков и фона общий предок, у обычных окон Проводника он другой.
        var root = GetAncestor(window, 2); // GA_ROOT
        return root != IntPtr.Zero && GetClassName(root, name, name.Capacity) > 0
            && name.ToString() is "Progman" or "WorkerW";
    }

    internal static ThemeMath.WallpaperLook? Sample(int index, int[] engineIds)
    {
        var monitors = MonitorHelper.GetMonitors();
        if (monitors.Count == 0)
            return null;

        var monitor = monitors[Math.Clamp(index, 0, monitors.Count - 1)];
        var width = Math.Max(Columns, monitor.Width * 2 / 5);
        var height = Math.Max(Rows, monitor.Height / 8);
        var left = monitor.Left + (monitor.Width - width) / 2;
        var top = monitor.Top;
        var points = new List<Point>();
        var name = new StringBuilder(128);
        for (var y = 0; y < Rows; y++)
        for (var x = 0; x < Columns; x++)
        {
            var point = new Point(left + (2 * x + 1) * width / (2 * Columns),
                top + (2 * y + 1) * height / (2 * Rows));
            if (IsDesktop(point, engineIds, name))
                points.Add(point);
        }

        if (points.Count < Columns * Rows / 4)
            return null;

        using var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(left, top, 0, 0, bitmap.Size);

        var pixels = new byte[Columns * Rows * 4];
        var count = 0;
        foreach (var point in points)
        {
            // За время чтения кадра поверх рабочего стола могло появиться окно.
            if (!IsDesktop(point, engineIds, name))
                continue;

            var color = bitmap.GetPixel(point.X - left, point.Y - top);
            var column = (point.X - left) * Columns / width;
            var row = (point.Y - top) * Rows / height;
            var offset = (row * Columns + column) * 4;
            pixels[offset] = color.B;
            pixels[offset + 1] = color.G;
            pixels[offset + 2] = color.R;
            pixels[offset + 3] = 255;
            count++;
        }

        return count < Columns * Rows / 4 ? null : ThemeMath.AnalyzeWallpaper(pixels, Columns, Rows);
    }
}
