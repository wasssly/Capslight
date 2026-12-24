using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Controls;
using Capslight.Core;

namespace Capslight.Activities.Music;

public partial class MusicExpandedView : UserControl
{
    private bool _scrubbing;
    private int _volumeRevision;

    internal async void ShowLevel(int? level)
    {
        var revision = ++_volumeRevision;
        Level.Text = level.HasValue ? Loc.T("music.level", level.Value) : Loc.T("music.noSession");
        Level.Visibility = Visibility.Visible;
        Metadata.Visibility = Visibility.Hidden;
        await Task.Delay(1100);
        if (revision != _volumeRevision)
            return;
        Level.Visibility = Visibility.Collapsed;
        Metadata.Visibility = Visibility.Visible;
    }

    public MusicExpandedView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MusicActivity old)
                old.PropertyChanged -= OnActivityChanged;
            if (Activity is { } current)
                current.PropertyChanged += OnActivityChanged;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Motion.Changed += ScrollTitle;
                ScrollTitle();
            }
            else
            {
                Motion.Changed -= ScrollTitle;
                EndPreview();
                TitleMove.BeginAnimation(TranslateTransform.XProperty, null);
            }
        };
    }

    private MusicActivity? Activity => DataContext as MusicActivity;

    private void Home_Click(object sender, RoutedEventArgs e) => Activity?.ShowHome();

    private void Title_SizeChanged(object sender, SizeChangedEventArgs e) => ScrollTitle();

    private void ScrollTitle()
    {
        TitleMove.BeginAnimation(TranslateTransform.XProperty, null);
        Song.MaxWidth = Motion.Reduced && TitleViewport.ActualWidth > 0
            ? TitleViewport.ActualWidth : double.PositiveInfinity;
        var overflow = Song.ActualWidth - TitleViewport.ActualWidth;
        if (!IsVisible || Motion.Reduced || overflow <= 1 || TitleViewport.ActualWidth <= 0)
            return;

        TitleMove.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, -overflow, Motion.Ms(Math.Clamp(overflow * 26, 900, 14000)))
            {
                BeginTime = Motion.Delay(1050), AccelerationRatio = 0.1, DecelerationRatio = 0.12
            });
    }

    internal void RevealControls()
    {
        Transport.BeginAnimation(OpacityProperty, null);
        if (!Motion.Reduced)
        {
            var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, TimeSpan.Zero));
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, Motion.Delay(150)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, Motion.Delay(335)));
            Transport.BeginAnimation(OpacityProperty, fade);
        }
    }

    private void OnActivityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsVisible && e.PropertyName == nameof(MusicActivity.Title))
        {
            ScrollTitle();
            if (!Motion.Reduced)
            {
                var shift = new TranslateTransform();
                Metadata.RenderTransform = shift;
                shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(
                    15 * (Activity?.TrackDirection ?? 1), 0, Motion.Ms(260)) { EasingFunction = new CubicEase() });
                Metadata.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, Motion.Ms(185)));
            }
        }

        if (IsVisible && !Motion.Reduced && e.PropertyName == nameof(MusicActivity.PlayPauseIcon))
        {
            var scale = new ScaleTransform();
            PlayGlyph.RenderTransform = scale;
            var pulse = new DoubleAnimation(0.77, 1, Motion.Ms(200)) { EasingFunction = new BackEase() };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
        }

        if (e.PropertyName is nameof(MusicActivity.Title) or nameof(MusicActivity.Artist) ||
            (e.PropertyName == nameof(MusicActivity.CanSeek) && Activity?.CanSeek != true))
            EndPreview();
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => _ = Activity?.PreviousAsync();

    private void PlayPause_Click(object sender, RoutedEventArgs e) => _ = Activity?.TogglePlayPauseAsync();

    private void Next_Click(object sender, RoutedEventArgs e) => _ = Activity?.NextAsync();

    // Перемотка: клик или перетаскивание по полоске. События гасим, чтобы остров не воспринял их как клик по себе.

    // Бегунок не доезжает до краёв на свой радиус.
    private double Fraction(MouseEventArgs e)
    {
        var span = BarHost.ActualWidth - 2 * SeekBar.KnobRadius;
        return span <= 0 ? 0 : Math.Clamp((e.GetPosition(BarHost).X - SeekBar.KnobRadius) / span, 0, 1);
    }

    private void Bar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (Activity?.CanSeek != true)
        {
            Log.Write($"Seek: нажатие, перемотка недоступна, длительность известна={Activity?.HasTimeline == true}");
            return;
        }
        if (!BarHost.CaptureMouse())
        {
            Log.Write("Seek: полоса не получила захват мыши");
            return;
        }

        Log.Write("Seek: нажатие на полосу");
        _scrubbing = true;
        Bar_MouseMove(sender, e);
    }

    private void Bar_MouseMove(object sender, MouseEventArgs e)
    {
        if (Activity is not { CanSeek: true } activity)
            return;

        var fraction = Fraction(e);
        Position.Visibility = Visibility.Hidden;
        PreviewTime.Visibility = Visibility.Visible;
        PreviewTime.Text = activity.PreviewTime(fraction);
        Track.Preview(fraction, _scrubbing);
    }

    private void Bar_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_scrubbing)
            EndPreview();
    }

    private void Bar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_scrubbing)
            Activity?.SeekFraction(Fraction(e));
        EndPreview();
    }

    private void Bar_LostMouseCapture(object sender, MouseEventArgs e) => EndPreview();

    private void EndPreview()
    {
        _scrubbing = false;
        Position.Visibility = Visibility.Visible;
        PreviewTime.Visibility = Visibility.Collapsed;
        Track.Preview(null, false);
        if (BarHost.IsMouseCaptured)
            BarHost.ReleaseMouseCapture();
    }

    private void Lyrics_Click(object sender, RoutedEventArgs e) => Activity?.ToggleLyricsPanel();

    private void LyricsVariant_Click(object sender, RoutedEventArgs e) => Activity?.NextLyricsVariant();

    // Щелчок по обложке открывает приложение с треком; события гасим, чтобы остров не принял их за щелчок по себе.
    private void Cover_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void Cover_MouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Activity?.OpenSourceApp();
    }

    // Подпись справа от полосы: щелчок переключает остаток времени и полную длительность.
    private void Remaining_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void Remaining_MouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Activity?.ToggleRemainingTime();
    }
}
