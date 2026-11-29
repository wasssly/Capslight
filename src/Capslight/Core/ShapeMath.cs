namespace Capslight.Core;

public enum ShapeSegmentKind
{
    Line,
    Cubic,
    Arc
}

/// <summary>Отрезок контура в абсолютных координатах: линия, кубическая кривая Безье или дуга окружности радиуса Radius.</summary>
public readonly record struct ShapeSegment(
    ShapeSegmentKind Kind, double X, double Y, double C1X = 0, double C1Y = 0, double C2X = 0, double C2Y = 0, double Radius = 0);

/// <summary>Замкнутый контур без привязки к WPF: его легко проверять тестами. В геометрию его превращает ShapeGeometry.</summary>
public sealed class ShapePath
{
    public ShapePath(double startX, double startY)
    {
        StartX = startX;
        StartY = startY;
    }

    public double StartX { get; }
    public double StartY { get; }
    public List<ShapeSegment> Segments { get; } = new();

    public void Line(double x, double y) => Segments.Add(new ShapeSegment(ShapeSegmentKind.Line, x, y));

    public void Cubic(double c1x, double c1y, double c2x, double c2y, double x, double y) =>
        Segments.Add(new ShapeSegment(ShapeSegmentKind.Cubic, x, y, c1x, c1y, c2x, c2y));

    public void Arc(double radius, double x, double y) =>
        Segments.Add(new ShapeSegment(ShapeSegmentKind.Arc, x, y, Radius: radius));

    public (double X, double Y) End => Segments.Count == 0 ? (StartX, StartY) : (Segments[^1].X, Segments[^1].Y);
}

/// <summary>
/// Прямоугольник с «непрерывными» углами, как у иконок и острова Apple: кривизна нарастает плавно, без излома
/// на стыке дуги и прямой. Обычное скругление выглядит рядом с ним чуть «срезанным».
/// Углы строятся по схеме сглаживания углов из дизайн-редакторов: две кривые Безье по бокам и дуга посередине.
/// </summary>
public static class SmoothShape
{
    /// <summary>Степень сглаживания: 0 даёт обычную окружность, 0.6 это угол iOS.</summary>
    public const double Smoothing = 0.6;

    public static ShapePath RoundedRect(double x, double y, double width, double height, double radius, double smoothing = Smoothing)
    {
        var budget = Math.Min(width, height) / 2;
        radius = Math.Clamp(radius, 0, budget);

        if (radius < 0.01)
        {
            var square = new ShapePath(x, y);
            square.Line(x + width, y);
            square.Line(x + width, y + height);
            square.Line(x, y + height);
            return square;
        }

        // Углу достаётся длина вдоль стороны p = (1 + сглаживание) * радиус, но не больше половины меньшей стороны.
        var p = Math.Min((1 + smoothing) * radius, budget);
        smoothing = Math.Min(smoothing, budget / radius - 1);
        smoothing = Math.Max(smoothing, 0);

        var arcMeasure = 90 * (1 - smoothing);
        var arcLength = Math.Sin(ToRadians(arcMeasure / 2)) * radius * Math.Sqrt(2);
        var alpha = (90 - arcMeasure) / 2;
        var p3p4 = radius * Math.Tan(ToRadians(alpha / 2));
        var beta = 45 * smoothing;
        var c = p3p4 * Math.Cos(ToRadians(beta));
        var d = c * Math.Tan(ToRadians(beta));
        var b = (p - arcLength - c - d) / 3;
        var a = 2 * b;

        var path = new ShapePath(x + width - p, y);
        var cx = x + width - p;
        var cy = y;

        void Curve(double dx1, double dy1, double dx2, double dy2, double dx, double dy)
        {
            path.Cubic(cx + dx1, cy + dy1, cx + dx2, cy + dy2, cx + dx, cy + dy);
            cx += dx;
            cy += dy;
        }

        void Arc(double dx, double dy)
        {
            cx += dx;
            cy += dy;
            path.Arc(radius, cx, cy);
        }

        void LineTo(double lx, double ly)
        {
            path.Line(lx, ly);
            cx = lx;
            cy = ly;
        }

        // Правый верхний угол.
        Curve(a, 0, a + b, 0, a + b + c, d);
        Arc(arcLength, arcLength);
        Curve(d, c, d, b + c, d, a + b + c);

        // Правый нижний.
        LineTo(x + width, y + height - p);
        Curve(0, a, 0, a + b, -d, a + b + c);
        Arc(-arcLength, arcLength);
        Curve(-c, d, -(b + c), d, -(a + b + c), d);

        // Левый нижний.
        LineTo(x + p, y + height);
        Curve(-a, 0, -(a + b), 0, -(a + b + c), -d);
        Arc(-arcLength, -arcLength);
        Curve(-d, -c, -d, -(b + c), -d, -(a + b + c));

        // Левый верхний.
        LineTo(x, y + p);
        Curve(0, -a, 0, -(a + b), d, -(a + b + c));
        Arc(arcLength, -arcLength);
        Curve(c, -d, b + c, -d, a + b + c, -d);

        return path;
    }

    private static double ToRadians(double degrees) => degrees * Math.PI / 180;
}

/// <summary>
/// «Перетяжка» между двумя кругами, как у капель: пока круги сближены или перекрываются, между ними тянется
/// гладкий мостик с вогнутыми боками. Когда параметр v падает до нуля, мостик истончается и исчезает без скачка.
/// Так остров и пузырь срастаются и отрываются друг от друга.
/// </summary>
public static class Metaball
{
    public static ShapePath? Bridge(double x1, double y1, double r1, double x2, double y2, double r2, double v)
    {
        if (v <= 0 || r1 <= 0 || r2 <= 0)
            return null;

        double dx = x2 - x1, dy = y2 - y1;
        var d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 1e-3 || d <= Math.Abs(r1 - r2) + 1e-6)
            return null; // круги совпали или один целиком внутри другого

        double u1 = 0, u2 = 0;
        if (d < r1 + r2)
        {
            u1 = Math.Acos(Math.Clamp((r1 * r1 + d * d - r2 * r2) / (2 * r1 * d), -1, 1));
            u2 = Math.Acos(Math.Clamp((r2 * r2 + d * d - r1 * r1) / (2 * r2 * d), -1, 1));
        }

        var center = Math.Atan2(dy, dx);
        var maxSpread = Math.Acos(Math.Clamp((r1 - r2) / d, -1, 1));

        var a1 = center + u1 + (maxSpread - u1) * v;
        var a2 = center - u1 - (maxSpread - u1) * v;
        var a3 = center + Math.PI - u2 - (Math.PI - u2 - maxSpread) * v;
        var a4 = center - Math.PI + u2 + (Math.PI - u2 - maxSpread) * v;

        var p1a = On(x1, y1, r1, a1);
        var p1b = On(x1, y1, r1, a2);
        var p2a = On(x2, y2, r2, a3);
        var p2b = On(x2, y2, r2, a4);

        var handle = Math.Min(v * 2.4, Distance(p1a, p2a) / (r1 + r2));
        handle *= Math.Min(1, d * 2 / (r1 + r2));
        var h1 = r1 * handle;
        var h2 = r2 * handle;

        var path = new ShapePath(p1a.X, p1a.Y);
        var c1 = Offset(p1a, h1, a1 - Math.PI / 2);
        var c2 = Offset(p2a, h2, a3 + Math.PI / 2);
        path.Cubic(c1.X, c1.Y, c2.X, c2.Y, p2a.X, p2a.Y);
        path.Line(p2b.X, p2b.Y);

        var c3 = Offset(p2b, h2, a4 - Math.PI / 2);
        var c4 = Offset(p1b, h1, a2 + Math.PI / 2);
        path.Cubic(c3.X, c3.Y, c4.X, c4.Y, p1b.X, p1b.Y);
        return path;
    }

    private static (double X, double Y) On(double cx, double cy, double r, double angle) =>
        (cx + r * Math.Cos(angle), cy + r * Math.Sin(angle));

    private static (double X, double Y) Offset((double X, double Y) from, double length, double angle) =>
        (from.X + length * Math.Cos(angle), from.Y + length * Math.Sin(angle));

    private static double Distance((double X, double Y) a, (double X, double Y) b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}

/// <summary>
/// Мягкая тень без эффекта размытия: несколько вложенных полупрозрачных фигур с убывающей непрозрачностью.
/// Размытие (DropShadowEffect) пересчитывается заново на каждом кадре, пока форма острова меняется, и даёт мерцание;
/// слои это обычная векторная заливка, она дешёвая и стабильная.
/// </summary>
public static class ShadowFalloff
{
    /// <summary>
    /// Непрозрачность каждого слоя от внешнего к внутреннему так, чтобы наложение слоёв давало плавный квадратичный спад
    /// от max у края фигуры до нуля на внешней границе тени.
    /// </summary>
    public static double[] Alphas(int layers, double max)
    {
        var result = new double[layers];
        for (var j = 1; j <= layers; j++)
        {
            // j = 1 внутренний слой. Итоговая непрозрачность в его полосе должна быть cum(j).
            var inner = Cumulative(j, layers, max);
            var outer = j == layers ? 0 : Cumulative(j + 1, layers, max);
            result[layers - j] = 1 - (1 - inner) / (1 - outer);
        }

        return result;
    }

    /// <summary>Целевая непрозрачность в полосе j (1 у края фигуры, layers на внешней границе).</summary>
    public static double Cumulative(int band, int layers, double max)
    {
        var t = (band - 1) / (double)layers;
        return max * (1 - t) * (1 - t);
    }
}
