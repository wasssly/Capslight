using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Volume;

/// <summary>Индикатор громкости. Колесо мыши над островом тоже меняет громкость.</summary>
public sealed class VolumeActivity : IslandActivity
{
    private const float WheelStep = 0.02f;
    private static readonly TimeSpan ShowTime = TimeSpan.FromMilliseconds(1800);

    private readonly AudioEndpointService _audio;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private float _level;
    private float _shown;       // что нарисовано сейчас: догоняет _level плавно
    private bool _muted;
    private bool _framesRunning;
    private double _lastFrame;

    public VolumeActivity(AudioEndpointService audio)
    {
        _audio = audio;
        CompactView = new VolumeView { DataContext = this };

        _audio.VolumeChanged += OnAudioVolumeChanged;
    }

    private void OnAudioVolumeChanged(float level, bool muted)
        => Application.Current.Dispatcher.InvokeAsync(() => Show(level, muted));

    public override string Id => "volume";
    public override int Priority => 40;

    public override Size CompactSize => new(250, 34);
    public override FrameworkElement CompactView { get; }

    /// <summary>Доли двух колонок полоски: заполнено и осталось.</summary>
    public GridLength FillStar => new(_muted ? 0 : _shown, GridUnitType.Star);
    public GridLength RestStar => new(1 - (_muted ? 0 : _shown), GridUnitType.Star);

    public string PercentText => Math.Round((_muted ? 0 : _level) * 100).ToString("0");

    public string Icon
    {
        get
        {
            if (_muted)
                return "VolumeOff";

            return _level switch
            {
                <= 0.001f => "VolumeMute",
                < 0.5f => "VolumeDown",
                _ => "VolumeUp"
            };
        }
    }

    // Клик во время показа громкости убирает индикатор, и остров сразу раскрывает то, что под ним (главную или музыку).
    public override bool HandleClick()
    {
        if (IsActive)
            EndPulse();

        return false;
    }

    public override bool HandleMouseWheel(int delta)
    {
        // Shift и колесо управляют яркостью (BrightnessActivity), Ctrl и колесо источником музыки (MusicActivity),
        // без них колесо меняет громкость.
        if ((Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0)
            return false;

        _audio.AdjustVolume(delta > 0 ? WheelStep : -WheelStep);
        return true;
    }

    public override void Stop()
    {
        base.Stop();
        _audio.VolumeChanged -= OnAudioVolumeChanged;
        StopFrames();
    }

    /// <summary>Показать индикатор (системное событие громкости и демо-режим).</summary>
    public void Show(float level, bool muted)
    {
        _level = Math.Clamp(level, 0f, 1f);
        _muted = muted;

        // Если индикатор только появляется, полоска сразу на месте; если уже виден, она плавно доезжает.
        if (!IsActive || Controls.Motion.Reduced)
            _shown = _level;

        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(FillStar));
        OnPropertyChanged(nameof(RestStar));

        if (Controls.Motion.Reduced)
            StopFrames();
        else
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
