using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Capslight.Activities.Volume;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Brightness;

/// <summary>
/// Индикатор яркости экрана ноутбука: появляется при смене яркости (клавиши Fn, ползунок Windows).
/// Shift и колесо мыши над островом меняют яркость, как колесо без Shift меняет громкость.
/// Вид тот же, что у громкости.
/// </summary>
public sealed class BrightnessActivity : IslandActivity
{
    private const int WheelStep = 5;
    private static readonly TimeSpan ShowTime = TimeSpan.FromMilliseconds(1800);

    private readonly BrightnessService _brightness = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private float _level;
    private float _shown;       // что нарисовано сейчас: догоняет _level плавно
    private bool _framesRunning;
    private double _lastFrame;

    public BrightnessActivity()
    {
        CompactView = new VolumeView { DataContext = this };
        _brightness.Changed += OnChanged;
    }

    public override string Id => "brightness";
    public override int Priority => 41;

    public override Size CompactSize => new(250, 34);
    public override FrameworkElement CompactView { get; }

    // Имена свойств те же, что у громкости: общий вид привязан к ним.
    public GridLength FillStar => new(_shown, GridUnitType.Star);
    public GridLength RestStar => new(1 - _shown, GridUnitType.Star);
    public string PercentText => Math.Round(_level * 100).ToString("0");
    public string Icon => "Sun";

    // Клик во время показа убирает индикатор, и остров раскрывает то, что под ним.
    public override bool HandleClick()
    {
        if (IsActive)
            EndPulse();

        return false;
    }

    public override bool HandleMouseWheel(int delta)
    {
        if (!_brightness.IsSupported || (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            return false;

        _brightness.Adjust(delta > 0 ? WheelStep : -WheelStep);
        return true;
    }

    public override void Stop()
    {
        base.Stop();
        _brightness.Changed -= OnChanged;
        _brightness.Dispose();
        StopFrames();
    }

    private void OnChanged(int percent)
    {
        _level = Math.Clamp(percent / 100f, 0f, 1f);

        // Если индикатор только появляется, полоска сразу на месте; если уже виден, она плавно доезжает.
        if (!IsActive)
            _shown = _level;

        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(FillStar));
        OnPropertyChanged(nameof(RestStar));

        StartFrames();
        Pulse(ShowTime);
    }

    private void StartFrames()
    {
        if (_framesRunning)
            return;

        _framesRunning = true;
        _lastFrame = _clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopFrames()
    {
        if (!_framesRunning)
            return;

        CompositionTarget.Rendering -= OnFrame;
        _framesRunning = false;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Min(now - _lastFrame, 0.05);
        _lastFrame = now;

        var difference = _level - _shown;
        if (Math.Abs(difference) < 0.002f)
        {
            _shown = _level;
            StopFrames();
        }
        else
        {
            _shown += difference * (float)(1 - Math.Exp(-dt * 22));
        }

        OnPropertyChanged(nameof(FillStar));
        OnPropertyChanged(nameof(RestStar));
    }
}
