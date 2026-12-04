using System.Windows;
using System.Windows.Media;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>
/// Векторная иконка Phosphor по имени: Icon="Play". Стиль (Duotone, Outline, Bold, Fill, Thin) общий для всего
/// приложения и меняется на лету. Рисуется в сетке 256x256 и масштабируется под размер элемента.
/// </summary>
public sealed class IconView : FrameworkElement
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(IconView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnIconChanged));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(IconView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private Geometry? _back;
    private Geometry? _line;

    public IconView()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;

        Loaded += (_, _) =>
        {
            IconPacks.Changed += OnPackChanged;
            Resolve(); // стиль мог смениться, пока иконка была выгружена
        };
        Unloaded += (_, _) => IconPacks.Changed -= OnPackChanged;
    }

    public string? Icon
    {
        get => (string?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((IconView)d).Resolve();

    private void OnPackChanged() => Dispatcher.InvokeAsync(Resolve);

    private void Resolve()
    {
        var name = Icon;
        if (string.IsNullOrEmpty(name))
        {
            _back = _line = null;
        }
        else
        {
            (_back, _line) = IconCatalog.Get(IconPacks.Current, name);
        }

        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => LayoutHelper.Fit(availableSize, 20, 20);

    protected override void OnRender(DrawingContext dc)
    {
        if (_line == null || ActualWidth <= 0 || ActualHeight <= 0)
            return;

        // Запас по краям: у части иконок (батарея, молния, динамик) контур доходит до самого края сетки 256x256,
        // и без запаса сглаженный край упирался бы в границу элемента и выглядел обрезанным.
        const double inset = 0.07;
        var side = Math.Min(ActualWidth, ActualHeight);
        var scale = side * (1 - 2 * inset) / 256.0;
        var x = (ActualWidth - side) / 2 + side * inset;
        var y = (ActualHeight - side) / 2 + side * inset;

        dc.PushTransform(new TranslateTransform(x, y));
        dc.PushTransform(new ScaleTransform(scale, scale));

        if (_back != null)
        {
            dc.PushOpacity(0.2);
            dc.DrawGeometry(Fill ?? Theme.Ink(), null, _back);
            dc.Pop();
        }

        dc.DrawGeometry(Fill ?? Theme.Ink(), null, _line);
        dc.Pop();
        dc.Pop();
    }
}
