using System.Windows.Media;
using Capslight.Core;

namespace Capslight.Controls;

public sealed partial class MascotEars
{
    // Основания уходят под остров с запасом на поворот и подскок.
    private sealed record EarStyle(Geometry Outer, Geometry Inner, Brush Light, Brush Dark, double Tilt, double Spread)
    {
        public Brush Lining => Theme.IsLight ? Dark : Light;
    }

    private static readonly EarStyle CatEars = new(
        Frozen("M-14 9 Q-10 -5 5 -14 Q11 -17 10 9 Z"),
        Lining("M-10 5 Q-3 -5 5 -10 Q7 -9 6 -4"),
        FrozenBrush(Color.FromRgb(138, 232, 215)), FrozenBrush(Color.FromRgb(16, 111, 99)), 4, 0.23);

    private static readonly EarStyle FoxEars = new(
        Frozen("M-13 9 Q-12 -4 9 -17 Q13 -20 10 -7 L7 9 Z"),
        Lining("M-10 5 L7 -12 L5 -4"),
        FrozenBrush(Color.FromRgb(255, 175, 110)), FrozenBrush(Color.FromRgb(178, 69, 20)), 9, 0.27);

    private static readonly EarStyle BunnyEars = new(
        Frozen("M-6 9 C-8 -15 1 -25 6 -19 Q10 -14 5 9 Z"),
        Lining("M-3 5 Q1 -17 4 -16 Q6 -14 2 -4"),
        FrozenBrush(Color.FromRgb(212, 181, 255)), FrozenBrush(Color.FromRgb(112, 64, 170)), 4, 0.14);

    private static readonly Pen Rim = new(Theme.Ink(0x44), 0.9) { LineJoin = PenLineJoin.Round };
    private static readonly Brush Pink = FrozenBrush(Color.FromRgb(255, 119, 161));

    internal Brush Detail => Design.Lining;

    private EarStyle Design => _kind switch
    {
        "Fox" => FoxEars,
        "Bunny" => BunnyEars,
        _ => CatEars
    };

    protected override void OnRender(DrawingContext dc)
    {
        if (_kind == "None" || ActualWidth <= 0)
            return;

        var style = Design;
        var frame = _earFrame;
        var centre = ActualWidth / 2;

        // Уши стоят на плоской части верха: у узкого острова они иначе оказались бы над скруглением угла и «повисли» бы.
        var offset = Math.Max(14, Math.Min(_pillWidth * style.Spread, _pillWidth / 2 - 28));
        var seconds = Now;
        var calm = Motion.Reduced ? 0 : 1;

        // Под музыку середина ушей светится цветом обложки в такт басу.
        var glow = _music * (0.25f + 0.5f * Math.Min(1f, _beat * 1.6f));
        Brush? accent = null;
        if (glow > 0.02f)
        {
            if (_accentBrush == null || _accentColor != Accent)
            {
                var brush = new SolidColorBrush(Accent);
                brush.Freeze();
                _accentBrush = brush;
                _accentColor = Accent;
            }

            accent = _accentBrush;
        }

        for (var i = 0; i < 2; i++)
        {
            var side = i == 0 ? -1 : 1;
            var wiggle = Math.Sin(seconds * 30) * (_poke * 8 + _excite * 6) * calm + Math.Sin(seconds * 24) * frame.Shake * 9;
            var angle = _angle[i].Value + wiggle * side;
            var lift = Math.Clamp(_lift[i].Value, -4, 4.5);

            dc.PushTransform(new TranslateTransform(centre + side * (offset + 2 * frame.Shake), Room - lift));
            dc.PushTransform(new RotateTransform(angle));
            dc.PushTransform(new ScaleTransform(side, 1 - _fold[i] * 0.6));

            dc.DrawGeometry(Theme.Body, Rim, style.Outer);
            dc.DrawGeometry(style.Lining, null, style.Inner);
            if (accent != null)
            {
                dc.PushOpacity(glow);
                dc.DrawGeometry(accent, null, style.Inner);
                dc.Pop();
            }

            if (frame.Tint > 0)
            {
                dc.PushOpacity(frame.Tint);
                dc.DrawGeometry(Pink, null, style.Inner);
                dc.Pop();
            }

            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }

    private static Geometry Frozen(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    // Готовую полосу можно перекрашивать цветом обложки без создания пера на каждом кадре.
    private static Geometry Lining(string data)
    {
        var pen = new Pen(Brushes.Transparent, 2.1)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        var geometry = Geometry.Parse(data).GetWidenedPathGeometry(pen);
        geometry.Freeze();
        return geometry;
    }

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
