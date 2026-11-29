using System.Windows;
using System.Windows.Media;

namespace Capslight.Core;

/// <summary>Переписывает StreamGeometry по контуру из ShapeMath: одну и ту же геометрию можно обновлять на каждом кадре.</summary>
public static class ShapeGeometry
{
    public static void Fill(StreamGeometry geometry, ShapePath? path)
    {
        if (path == null)
        {
            geometry.Clear();
            return;
        }

        using var context = geometry.Open();
        context.BeginFigure(new Point(path.StartX, path.StartY), true, true);

        foreach (var segment in path.Segments)
        {
            var end = new Point(segment.X, segment.Y);
            switch (segment.Kind)
            {
                case ShapeSegmentKind.Line:
                    context.LineTo(end, false, false);
                    break;
                case ShapeSegmentKind.Cubic:
                    context.BezierTo(new Point(segment.C1X, segment.C1Y), new Point(segment.C2X, segment.C2Y), end, false, false);
                    break;
                default:
                    context.ArcTo(end, new Size(segment.Radius, segment.Radius), 0, false, SweepDirection.Clockwise, false, false);
                    break;
            }
        }
    }
}
