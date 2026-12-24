using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Capslight.Controls;

public sealed class AlbumCover : Border
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(AlbumCover),
        new PropertyMetadata(null, (d, e) => ((AlbumCover)d).Replace((ImageSource?)e.NewValue)));

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private void Replace(ImageSource? source)
    {
        var old = Background;
        Background = source == null ? null : new ImageBrush(source) { Stretch = Stretch.UniformToFill };
        Child = null;
        if (Motion.Reduced || !IsVisible || old == null || source == null)
            return;

        var layer = new Border { Background = old, CornerRadius = CornerRadius };
        Child = layer;
        var fade = new DoubleAnimation(1, 0, Motion.Ms(CrossfadeMs));
        fade.Completed += (_, _) =>
        {
            if (Child == layer)
                Child = null;
        };
        layer.BeginAnimation(OpacityProperty, fade);
    }

    internal const int CrossfadeMs = 320;
}
