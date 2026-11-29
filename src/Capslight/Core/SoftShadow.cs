using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Capslight.Core;

/// <summary>
/// Тень острова из вложенных фигур (см. ShadowFalloff). Живёт на пустом Canvas нулевого размера, который стоит по центру
/// верхнего края острова, поэтому координаты фигур отсчитываются от этой точки.
/// </summary>
public sealed class SoftShadow
{
    private readonly Canvas _canvas;
    private readonly StreamGeometry[] _layers;
    private readonly double _spread;
    private readonly double _depth;

    public SoftShadow(Canvas canvas, double spread, double depth, double maxAlpha, int layers)
    {
        _canvas = canvas;
        _spread = spread;
        _depth = depth;
        _layers = new StreamGeometry[layers];

        var alphas = ShadowFalloff.Alphas(layers, maxAlpha);
        for (var i = 0; i < layers; i++)
        {
            _layers[i] = new StreamGeometry();
            canvas.Children.Add(new Path
            {
                Data = _layers[i],
                Fill = Brushes.Black,
                Opacity = alphas[i],
                IsHitTestVisible = false
            });
        }
    }

    /// <summary>Общая прозрачность тени: ноль у компактного острова, единица у раскрытого.</summary>
    public double Opacity
    {
        get => _canvas.Opacity;
        set => _canvas.Opacity = value;
    }

    /// <summary>Перестраивает слои под текущую форму острова. Слой 0 самый широкий и самый бледный.</summary>
    public void Update(double width, double height, double radius)
    {
        var count = _layers.Length;
        for (var i = 0; i < count; i++)
        {
            var grow = _spread * (count - i) / count;
            ShapeGeometry.Fill(_layers[i], SmoothShape.RoundedRect(
                -width / 2 - grow, -grow + _depth, width + 2 * grow, height + 2 * grow, radius + grow));
        }
    }
}
