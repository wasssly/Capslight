using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Capslight.Activities.Music;
using Capslight.Controls;
using Capslight.Core;

namespace Capslight.Menu;

internal sealed class PlayerMotionPreview : Canvas
{
    private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        "Phase", typeof(double), typeof(PlayerMotionPreview),
        new PropertyMetadata(0d, (owner, args) => ((PlayerMotionPreview)owner).ArrangePlayer((double)args.NewValue)));

    private readonly Border _body = new() { Background = Theme.Body };
    private readonly Border _art = new() { Background = Theme.Ink(0x20) };
    private readonly AlbumCover _cover = new();
    private readonly IconView _note = Icon("MusicNote", 12);
    private readonly SpectrumBars _bars = new() { BarCount = 5, BarWidth = 3 };
    private readonly TextBlock _title = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _artist = new() { FontSize = 10, Foreground = Theme.Ink(0x99) };
    private readonly IconView _playPause = Icon("Pause", 20);
    private readonly Canvas _controls = new();
    private readonly Border _played = new() { Height = 4, Background = Theme.Ink(), CornerRadius = new CornerRadius(2) };
    private readonly Func<MusicActivity?> _music;

    internal PlayerMotionPreview(Func<MusicActivity?> music)
    {
        _music = music;
        Width = 260;
        Height = 120;
        IsHitTestVisible = false;
        Children.Add(_body);
        _art.Child = new Grid { Children = { _note, _cover } };
        Children.Add(_art);
        _title.TextTrimming = _artist.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.Foreground = Theme.Ink();
        Children.Add(_title);
        Children.Add(_artist);
        Children.Add(_bars);
        Children.Add(_controls);
        _controls.Children.Add(new Border
        {
            Width = 204, Height = 4, Background = Theme.Ink(0x40), CornerRadius = new CornerRadius(2)
        });
        _controls.Children.Add(_played);
        foreach (var (icon, x) in new[] { (Icon("Previous", 20), 52), (_playPause, 92), (Icon("Next", 20), 132) })
        {
            Place(icon, x, 14);
            _controls.Children.Add(icon);
        }
        Loaded += (_, _) => RefreshTrack();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Stop(); };
        RefreshTrack();
        ArrangePlayer(0);
    }

    private static IconView Icon(string name, double size) => new()
    {
        Icon = name, Width = size, Height = size, Fill = Theme.Ink(),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private void RefreshTrack()
    {
        var track = _music() is { IsActive: true } active ? active : null;
        _cover.Source = track?.Cover;
        _note.Visibility = track?.Cover == null ? Visibility.Visible : Visibility.Hidden;
        _title.Text = string.IsNullOrWhiteSpace(track?.Title) ? Loc.T("settings.motionSong") : track.Title;
        _artist.Text = string.IsNullOrWhiteSpace(track?.Artist) ? Loc.T("settings.motionArtist") : track.Artist;
        _played.Width = 204 * (track?.Progress ?? 0.38);
        _playPause.Icon = track?.PlayPauseIcon ?? "Pause";
        _bars.Fill = track?.AccentColor ?? Theme.InkRgb;
    }

    internal void Stop() => BeginAnimation(PhaseProperty, null);

    internal void Play()
    {
        if (Motion.Reduced)
            return;

        RefreshTrack();
        var spring = new Spring((double)GetValue(PhaseProperty), 360, Spring.DampingFor(360, Motion.OpeningDamping))
        {
            Target = 1
        };
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(spring.Value, TimeSpan.Zero));
        for (var frame = 1; frame <= 112; frame++)
        {
            if (frame == 70)
            {
                spring.Tune(340, Spring.DampingFor(340, 0.9));
                spring.Target = 0;
            }
            spring.Advance(1.0 / 60);
            animation.KeyFrames.Add(new LinearDoubleKeyFrame(spring.Value, Motion.Delay(frame * 1000.0 / 60)));
        }
        BeginAnimation(PhaseProperty, animation);
    }

    private void ArrangePlayer(double phase)
    {
        var t = Math.Clamp(phase, 0, 1);
        var width = _body.Width = 166 + 70 * phase;
        var height = _body.Height = 34 + 74 * phase;
        var left = (Width - width) / 2;
        var top = (Height - height) / 2;
        Place(_body, left, top);
        _body.CornerRadius = new CornerRadius(17 + 7 * t);
        var size = _art.Width = _art.Height = 22 + 18 * t;
        _art.CornerRadius = _cover.CornerRadius = new CornerRadius(6 + 4 * t);
        _note.Width = _note.Height = size * 0.5;
        Place(_art, left + 6 + 10 * t, top + 6 + 6 * t);
        var textX = left + 36 + 30 * t;
        _title.Width = _artist.Width = width - 80 - 36 * t;
        Place(_title, textX, top + 9 + 6 * t);
        Place(_artist, textX, top + 33);
        _bars.Width = 24 + 6 * t;
        _bars.Height = 14 + 6 * t;
        Place(_bars, left + width - _bars.Width - 12, top + 10 + 12 * t);
        _bars.ShowPreview(phase * 2);
        Place(_controls, 28, top + 60);
        _artist.Opacity = Math.Clamp((t - 0.38) * 2.5, 0, 1);
        _controls.Opacity = Math.Clamp((t - 0.8) * 5, 0, 1);
    }

    private static void Place(UIElement item, double x, double y)
    {
        SetLeft(item, x);
        SetTop(item, y);
    }
}
