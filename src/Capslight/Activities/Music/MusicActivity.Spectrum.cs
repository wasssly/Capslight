using System.Windows.Media;
using Capslight.Core;

namespace Capslight.Activities.Music;

public sealed partial class MusicActivity
{
    private void UpdateRunning()
    {
        var visible = IsActive && Presentation != Presentation.Hidden;
        var playing = _info?.IsPlaying == true;

        var wantSpectrum = visible && playing && !_demo && _settings.SpectrumEnabled && _spectrum != null;
        if (wantSpectrum && !_spectrumAcquired)
        {
            _spectrum!.Acquire();
            _spectrumAcquired = true;
            _lastSpectrumRestart = _clock.Elapsed.TotalSeconds;
            Volatile.Write(ref _lastSpectrumAt, Environment.TickCount64); // отсчёт «нет данных» идёт с этого момента
        }
        else if (!wantSpectrum && _spectrumAcquired)
        {
            _spectrum!.Release();
            _spectrumAcquired = false;
        }

        var spectrumActive = visible && playing && (_settings.SpectrumEnabled || _demo);
        if (spectrumActive != _spectrumActive)
        {
            _spectrumActive = spectrumActive;
            OnPropertyChanged(nameof(SpectrumActive));
        }

        if (!visible)
        {
            StopFrames();
            Bass = _bassLevel = 0;
        }
        else if (playing || HasEnergy())
            StartFrames();
    }

    private bool HasEnergy() => _bassLevel > 0;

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
        _hadSound = false;
    }

    private void OnSpectrumFrame(float[] frame)
    {
        Volatile.Write(ref _target, frame);
        Volatile.Write(ref _lastSpectrumAt, Environment.TickCount64);
    }

    // От кадров отрисовки, а не от таймера: полоски и перемотка идут в такт анимации острова.
    private void OnFrame(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Min(now - _lastFrame, 0.05);
        _lastFrame = now;

        if (dt <= 0)
            return;

        var visible = IsActive && Presentation != Presentation.Hidden;
        var playing = _info?.IsPlaying == true && visible;

        var frame = Volatile.Read(ref _target);
        var fresh = Environment.TickCount64 - Volatile.Read(ref _lastSpectrumAt) < 220;
        var audible = playing && fresh && Array.Exists(frame, static f => f > 0);
        if (audible && !_hadSound)
            SoundResumed?.Invoke();
        _hadSound = audible;
        var attack = (float)(1 - Math.Exp(-dt * 32));
        var decay = (float)(1 - Math.Exp(-dt * 9));

        // Захват мог «залипнуть» (сменилось устройство, драйвер остановил поток): играет, а кадров нет.
        if (playing && _spectrumAcquired && !_demo
            && Environment.TickCount64 - Volatile.Read(ref _lastSpectrumAt) > 3000
            && now - _lastSpectrumRestart > 6)
        {
            _lastSpectrumRestart = now;
            _spectrum?.Restart();
        }

        // Бас для свечения обложки: нулевая группа полос по тому же BandMeter, что и у эквалайзера.
        float bassTarget = 0;
        if (playing && fresh && frame.Length > 0)
        {
            _bassMeter.Measure(frame, dt);
            bassTarget = (float)_bassMeter.Heights[0];
        }

        var bassLevel = _bassLevel;
        bassLevel += (bassTarget - bassLevel) * (bassTarget > bassLevel ? attack : decay);
        if (bassLevel < 0.004f)
            bassLevel = 0;

        _bassLevel = bassLevel;
        Bass = bassLevel;
        var max = bassLevel;

        // Перемотка и текст: в раскрытом плеере каждый кадр, иначе десять раз в секунду.
        _sinceTimeline += dt;
        if (Presentation == Presentation.Expanded || _sinceTimeline >= 0.1)
        {
            _sinceTimeline = 0;
            UpdateTimeline();
        }

        if (!playing && max <= 0)
            StopFrames();
    }
}
