using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>
/// Мордочка в центре свёрнутого острова или справа от часов и текста песни.
/// </summary>
public sealed class MascotFace : FrameworkElement
{
    private const double SideInset = 28, SideScale = 0.82;

    // Контуры правой половины мордочки зеркально отражаются для левой.
    private static readonly Geometry Echo = Frozen("M-0.7 -3.5 Q-1.4 -4.8 0.7 -4.5 Q4 0 0.7 4.5 Q-1.4 4.8 -0.7 3.5 Q2 0 -0.7 -3.5 Z");
    private static readonly Geometry FoxCheek = Frozen("M13 6 Q16 4 19 0 L18 4 L21 3 Q19 8 13 6 Z");
    private static readonly Geometry Closed = Frozen("M-4.4 0 Q0 4 4.4 0");
    private static readonly Geometry Happy = Frozen("M-4.4 1 Q0 -5 4.4 1");
    private static readonly Geometry FoxNose = Frozen("M-2.3 2 Q0 1.3 2.3 2 Q0 6 -2.3 2 Z");
    private static readonly Geometry CatMouth = Frozen("M-4.2 5 Q-2.1 8.6 0 5 Q2.1 8.6 4.2 5");
    private static readonly Geometry FoxMouth = Frozen("M-3.5 6 Q0 8.5 4 5");
    private static readonly Geometry BunnyMouth = Frozen("M-2.6 3 L2.6 7 M2.6 3 L-2.6 7");
    private static readonly Geometry Heart = Frozen("M0 3 C-8 -2 -3 -6 0 -3 C3 -6 8 -2 0 3");
    private static readonly Geometry ZShape = Frozen("M0 0 L3.6 0 L0 4.4 L3.6 4.4");

    private static readonly Brush Pink = new SolidColorBrush(Color.FromRgb(255, 125, 149));
    private static readonly Pen WhiskerPen = StrokePen(1.2);
    private static readonly Pen LipPen = StrokePen(1.55);
    private static readonly Pen ArcPen = StrokePen(2);
    private static readonly Pen ZPen = StrokePen(1.2);

    private string _kind = "None";
    private bool _wanted;
    private bool _shown;

    public MascotFace()
    {
        IsHitTestVisible = false;
        Opacity = 0;
    }

    /// <summary>Лицо читает кадр у талисмана.</summary>
    public MascotEars? Owner { get; set; }

    public string Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            Apply();
            InvalidateVisual();
        }
    }

    /// <summary>Показывает или прячет лицо плавным появлением.</summary>
    public void Show(bool wanted)
    {
        _wanted = wanted;
        Apply();
    }

    private void Apply()
    {
        var shown = _wanted && _kind != "None";
        if (shown == _shown)
            return;

        _shown = shown;
        BeginAnimation(OpacityProperty, new DoubleAnimation(shown ? 1 : 0, Motion.Ms(shown ? 260 : 140)));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var owner = Owner;
        if (owner == null || _kind == "None" || ActualWidth < 60 || Opacity < 0.01)
            return;

        var p = owner.Pose;
        if (p.Bars == null)
            return; // талисман ещё не сделал первый шаг

        var detail = owner.Detail;
        var mix = Math.Clamp(p.Slot, 0, 1);
        var centreX = ActualWidth / 2 + (ActualWidth - SideInset - ActualWidth / 2) * mix;
        var size = 1 - (1 - SideScale) * mix;
        var music = p.Music;

        // Лицо чуть следует за курсором и кивает под бас; во сне дышит и слегка оседает.
        var drift = 2.2 * p.GazeX + 1.8 * p.Sway + 2.4 * p.Shake;
        var x = centreX + drift * (1 - 0.7 * mix);
        var y = ActualHeight / 2 - 1.5 + 1.1 * p.GazeY + p.Sleep + 3.1 * p.Nod + 1.0 * p.Breath - 1.2 * p.Yawn;
        var angle = 3.2 * p.Sway + 8 * p.Shake + 5 * p.GazeX * (1 - music);

        var face = Matrix.Identity;
        face.Scale(size, size * (1 - 0.12 * p.Nod));
        if (angle != 0)
            face.Rotate(angle);

        face.Translate(x, y);
        dc.PushTransform(new MatrixTransform(face));

        var sleepy = Math.Max(p.Sleep, p.Squint);
        var happy = Math.Max(p.Smile, p.Enjoy);
        var lid = Math.Clamp(Math.Max(Math.Max(sleepy, happy), p.Blink), 0, 1);

        for (var side = -1; side <= 1; side += 2)
        {
            dc.PushTransform(new ScaleTransform(side, 1));
            DrawEye(dc, detail, side, lid, happy > sleepy, p);
            DrawCheek(dc, p);
            DrawEcho(dc, detail, side, p);
            dc.Pop();
        }

        DrawMuzzle(dc, p);

        if (p.Sleep > 0.7)
            DrawSleepZ(dc, p);

        // Сердечко: при приветствии и радости.
        var heart = Math.Max(p.Smile, p.Enjoy * 0.8);
        if (heart > 0.15)
        {
            dc.PushOpacity(Math.Min(1, heart));
            dc.PushTransform(new TranslateTransform(21, -5 - 2 * heart));
            dc.DrawGeometry(Pink, null, Heart);
            dc.Pop();
            dc.Pop();
        }

        dc.Pop();
    }

    private void DrawEye(DrawingContext dc, Brush detail, int side, double lid, bool happy, FacePose p)
    {
        var gaze = Math.Clamp(p.GazeX, -1, 1);
        dc.PushTransform(new TranslateTransform(10 + side * gaze, -1 + p.GazeY));

        if (lid > 0.87)
        {
            dc.DrawGeometry(null, ArcPen, happy ? Happy : Closed);
        }
        else
        {
            var tilt = _kind switch { "Fox" => -19, "Cat" => -5, _ => 0 };
            dc.PushTransform(new RotateTransform(tilt));
            var width = 5.3 + p.Surprise;
            var height = 9.6 * (1 + 0.18 * p.Surprise + 0.24 * p.Nod) * (1 - lid);
            dc.DrawRoundedRectangle(detail, null, new Rect(-width / 2, -height / 2, width, height), width / 2, width / 2);
            dc.Pop();
        }

        dc.Pop();
    }

    private static void DrawEcho(DrawingContext dc, Brush detail, int side, FacePose p)
    {
        if (p.Music < 0.01 || Motion.Reduced)
            return;

        var index = side < 0 ? 0 : 3;
        var level = (p.Bars[index] + p.Bars[index + 1] + p.Bars[index + 2]) / 3;
        var strength = p.Music * Math.Min(1, level * 3);
        if (strength < 0.02)
            return;

        // Справа от текста песни под мордочку и обе волны отведено 55 единиц.
        var travel = 11 - 4.5 * p.Slot;
        var count = p.Slot > 0.5 ? 2 : 3;
        for (var i = 0; i < count; i++)
        {
            var t = (p.EchoPhase + (double)i / count) % 1;
            var wave = Matrix.Identity;
            wave.Scale(1 + 0.4 * t, 0.55 + (0.65 + 0.6 * strength) * t);
            wave.Translate(22 + travel * t, 0);
            dc.PushTransform(new MatrixTransform(wave));
            dc.PushOpacity(strength * Math.Pow(Math.Sin(Math.PI * t), 1.25));
            dc.DrawGeometry(detail, null, Echo);
            dc.Pop();
            dc.Pop();
        }
    }

    private void DrawCheek(DrawingContext dc, FacePose p)
    {
        switch (_kind)
        {
            case "Fox":
                dc.DrawGeometry(Theme.Ink(), null, FoxCheek);
                break;
            case "Bunny":
                dc.DrawRoundedRectangle(Pink, null, new Rect(13, 5, 5, 2.6), 1.3, 1.3);
                break;
            default:
                var twitch = p.Whiskers + p.Nod * 0.5;
                dc.DrawLine(WhiskerPen, new Point(15, 4), new Point(19, 3 - twitch));
                dc.DrawLine(WhiskerPen, new Point(15, 6), new Point(18, 7 + twitch));
                break;
        }
    }

    private void DrawMuzzle(DrawingContext dc, FacePose p)
    {
        if (_kind == "Fox")
            dc.DrawGeometry(Theme.Ink(), null, FoxNose);

        var bass = (p.Bars[0] + p.Bars[1] + p.Bars[2]) / 3;
        var open = Math.Max(p.Yawn, p.Music * Math.Clamp((bass - 0.45) * 2, 0, 0.6));
        if (open > 0.18)
        {
            var height = 1.2 + 4.6 * open;
            dc.DrawEllipse(Pink, null, new Point(0, 5 + height * 0.5), 2.6 + open * 0.8, height * 0.5);
            return;
        }

        dc.DrawGeometry(null, LipPen, _kind switch { "Fox" => FoxMouth, "Bunny" => BunnyMouth, _ => CatMouth });
    }

    // Во сне над мордочкой всплывают два «z».
    private static void DrawSleepZ(DrawingContext dc, FacePose p)
    {
        var phase = (DateTime.UtcNow.Ticks / (double)TimeSpan.TicksPerSecond) % 3.2 / 3.2;
        for (var i = 0; i < 2; i++)
        {
            var t = (phase + i * 0.5) % 1;
            dc.PushOpacity(Math.Sin(t * Math.PI) * 0.9 * Math.Min(1, (p.Sleep - 0.7) * 3.3));
            dc.PushTransform(new TranslateTransform(19 + t * 4, -3 - t * 7));
            dc.PushTransform(new ScaleTransform(0.7 + 0.4 * t, 0.7 + 0.4 * t));
            dc.DrawGeometry(null, ZPen, ZShape);
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }

    private static Pen StrokePen(double width) => new(Theme.Ink(), width)
    {
        StartLineCap = PenLineCap.Round,
        EndLineCap = PenLineCap.Round,
        LineJoin = PenLineJoin.Round
    };

    private static Geometry Frozen(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }
}
