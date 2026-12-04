using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Capslight.Core;

namespace Capslight.Controls;

/// <summary>Переключатель в стиле iOS: бегунок плавно переезжает, дорожка меняет цвет.</summary>
public sealed class ToggleSwitch : Border
{
    private static Color OffColor => Theme.IsLight ? Color.FromRgb(0xD1, 0xD1, 0xD6) : Color.FromRgb(0x39, 0x39, 0x3D);
    private static readonly Color OnColor = Color.FromRgb(0x30, 0xD1, 0x58);

    private readonly SolidColorBrush _track = new(OffColor);
    private readonly TranslateTransform _move = new();
    private bool _on;

    public ToggleSwitch()
    {
        Width = 42;
        Height = 26;
        CornerRadius = new CornerRadius(13);
        Background = _track;
        Cursor = Cursors.Hand;
        UseLayoutRounding = false;

        Child = new Ellipse
        {
            Width = 22,
            Height = 22,
            Fill = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
            RenderTransform = _move
        };

        // Нажатие и отпускание забираем себе, иначе остров решит, что кликнули по нему самому.
        MouseLeftButtonDown += (_, e) => e.Handled = true;
        MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Flip();
        };
    }

    public event Action<bool>? Toggled;

    public bool IsOn => _on;

    /// <summary>Поставить значение без анимации и без события (при построении панели).</summary>
    public void Initialize(bool on)
    {
        _on = on;
        _track.BeginAnimation(SolidColorBrush.ColorProperty, null);
        _track.Color = on ? OnColor : OffColor;
        _move.BeginAnimation(TranslateTransform.XProperty, null);
        _move.X = on ? 16 : 0;
    }

    public void Flip()
    {
        _on = !_on;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _track.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(_on ? OnColor : OffColor, Motion.Ms(220)) { EasingFunction = ease });
        _move.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(_on ? 16 : 0, Motion.Ms(260)) { EasingFunction = ease });

        Toggled?.Invoke(_on);
    }
}
