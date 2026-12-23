using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Controls;

namespace Capslight.Activities.Music;

public partial class MusicExpandedView : UserControl
{
    private bool _scrubbing;

    public MusicExpandedView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private MusicActivity? Activity => DataContext as MusicActivity;

    private void Home_Click(object sender, RoutedEventArgs e) => Activity?.ShowHome();

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is INotifyPropertyChanged old)
            old.PropertyChanged -= OnPropertyChanged;

        if (e.NewValue is INotifyPropertyChanged current)
        {
            current.PropertyChanged += OnPropertyChanged;
            SetCoverScale(Activity?.IsPlaying != false, animate: false);
        }
    }

    // Как в Apple Music: на паузе обложка слегка уменьшается.
    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MusicActivity.IsPlaying))
            SetCoverScale(Activity?.IsPlaying != false, animate: true);
    }

    private void SetCoverScale(bool playing, bool animate)
    {
        var target = playing ? 1.0 : 0.86;

        if (!animate)
        {
            CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CoverScale.ScaleX = target;
            CoverScale.ScaleY = target;
            return;
        }

        var animation = new DoubleAnimation(target, Motion.Ms(380))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }
        };

        CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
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
        if (BarHost.ActualWidth <= 0)
            return;

        _scrubbing = true;
        BarHost.CaptureMouse();
        Activity?.SeekFraction(Fraction(e), commit: false);
    }

    private void Bar_MouseMove(object sender, MouseEventArgs e)
    {
        if (_scrubbing)
            Activity?.SeekFraction(Fraction(e), commit: false);
    }

    private void Bar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_scrubbing)
            return;

        _scrubbing = false;
        Activity?.SeekFraction(Fraction(e), commit: true);
        BarHost.ReleaseMouseCapture();
    }

    private void Bar_LostMouseCapture(object sender, MouseEventArgs e) => _scrubbing = false;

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
