using System.Diagnostics;
using Capslight.Core;
using NAudio.Wave;

namespace Capslight.Services;

/// <summary>
/// Живой спектр по звуку системы (WASAPI loopback): 40 логарифмических полос, примерно 35 кадров в секунду.
/// Захват работает, только пока он кому-то нужен (Acquire/Release).
/// </summary>
public sealed class SpectrumService : IDisposable
{
    public const int Bands = SpectrumAnalyzer.Bands;
    private const long MinFrameIntervalMs = 28;

    private readonly object _gate = new();
    private readonly float[] _bands = new float[Bands];
    private float[] _chunk = new float[4096];
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private readonly CallAudioFilter _calls = new();
    private WasapiLoopbackCapture? _capture;
    private SpectrumAnalyzer? _analyzer;
    private int _channels;
    private int _bits;
    private int _users;
    private long _lastEmit;
    private System.Threading.Timer? _retry;
    private Task _worker = Task.CompletedTask;

    /// <summary>Новый кадр: <see cref="Bands"/> значений мощности. Приходит не из UI-потока.</summary>
    public event Action<float[]>? Frame;

    // Запуск и остановка захвата звука идут не в потоке интерфейса: драйверы (особенно Bluetooth-наушники)
    // иногда отвечают на это сотни миллисекунд и дольше, и остров на это время переставал бы реагировать на мышь.
    // Работы выстроены в одну очередь, так что запуск и остановка не пересекаются.
    public void Acquire()
    {
        lock (_gate)
            _users++;

        Enqueue(Apply);
    }

    public void Release()
    {
        lock (_gate)
        {
            if (_users > 0)
                _users--;
        }

        Enqueue(Apply);
    }

    /// <summary>Перезапуск захвата, например после смены устройства вывода.</summary>
    public void Restart()
    {
        lock (_gate)
        {
            if (_users == 0)
                return;
        }

        Enqueue(() =>
        {
            StopCapture();
            Apply();
        });
    }

    private void Apply()
    {
        bool wanted;
        lock (_gate)
            wanted = _users > 0;

        if (wanted && _capture == null)
            StartCapture();
        else if (!wanted && _capture != null)
            StopCapture();
    }

    private void Enqueue(Action work)
    {
        lock (_gate)
        {
            _worker = _worker.ContinueWith(_ =>
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    Log.Write(ex, "SpectrumService.Worker");
                }
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Подмена кадра для демо-режима.</summary>
    public void Inject(float[] bands) => Frame?.Invoke(bands);

    private void StartCapture()
    {
        try
        {
            var capture = new WasapiLoopbackCapture();
            var format = capture.WaveFormat;

            _channels = Math.Max(1, format.Channels);
            _bits = format.BitsPerSample;
            _analyzer = new SpectrumAnalyzer(format.SampleRate);

            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;

            // Сначала запоминаем захват, потом запускаем: первые блоки данных приходят сразу из другого потока,
            // и раньше они отбрасывались, пока поле ещё не было заполнено.
            _capture = capture;
            capture.StartRecording();
            _calls.Start();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "SpectrumService.StartCapture");
            _capture = null;
            _analyzer = null;
            ScheduleRetry(); // устройство могло быть занято или в момент переключения: пробуем снова
        }
    }

    private void StopCapture()
    {
        var capture = _capture;
        _capture = null;
        _analyzer = null;
        _calls.Stop();

        if (capture == null)
            return;

        try
        {
            capture.DataAvailable -= OnDataAvailable;
            capture.RecordingStopped -= OnRecordingStopped;
            capture.StopRecording();
            capture.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "SpectrumService.StopCapture");
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception == null)
            return;

        Log.Write(e.Exception, "SpectrumService.RecordingStopped"); // обычно устройство отключили
        ScheduleRetry();
    }

    private void ScheduleRetry()
    {
        _retry?.Dispose();
        _retry = new System.Threading.Timer(_ => Restart(), null, 2000, Timeout.Infinite);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (GameMode.Active)
            return; // игровой режим: спектр не считаем, процессор нужен игре
        var analyzer = _analyzer;
        if (analyzer == null || !ReferenceEquals(sender, _capture))
            return;

        var bytesPerSample = _bits / 8;
        if (bytesPerSample != 2 && bytesPerSample != 4)
            return; // 24 бита в loopback почти не встречаются

        var frameSize = bytesPerSample * _channels;
        var frames = e.BytesRecorded / frameSize;
        var total = frames * _channels;
        if (total == 0)
            return;

        if (_chunk.Length < total)
            _chunk = new float[total];

        var buffer = e.Buffer;
        for (var i = 0; i < total; i++)
        {
            var position = i * bytesPerSample;
            _chunk[i] = bytesPerSample == 4
                ? BitConverter.ToSingle(buffer, position)
                : BitConverter.ToInt16(buffer, position) / 32768f;
        }

        analyzer.Push(_chunk.AsSpan(0, total), _channels);

        var now = _clock.ElapsedMilliseconds;
        if (now - _lastEmit < MinFrameIntervalMs)
            return;

        _lastEmit = now;
        analyzer.Analyze(_bands);
        var frame = (float[])_bands.Clone();

        // Звук звонка (Discord, Teams и подобные) не должен двигать спектр музыки; полосы это мощность, поэтому квадрат.
        var share = _calls.Share;
        if (share < 0.999f)
        {
            var scale = share * share;
            for (var i = 0; i < frame.Length; i++)
                frame[i] *= scale;
        }

        Frame?.Invoke(frame);

        // Бас для талисмана: среднее самых низких полос.
        if (Beat != null && frame.Length >= 4)
            Beat((frame[0] + frame[1] + frame[2] + frame[3]) / 4f);

        // Верхние частоты тише басов, поэтому усиливаем их для правой стороны талисмана.
        if (Eyes != null && frame.Length >= 12)
        {
            var bars = new float[6];
            for (var group = 0; group < bars.Length; group++)
            {
                var from = frame.Length * group / bars.Length;
                var to = frame.Length * (group + 1) / bars.Length;
                var sum = 0f;
                for (var i = from; i < to; i++)
                    sum += frame[i];

                bars[group] = Math.Min(1f, sum / (to - from) * EyeGain[group]);
            }

            Eyes(bars);
        }
    }

    private static readonly float[] EyeGain = { 1f, 1.4f, 2f, 2.8f, 3.6f, 4.5f };

    /// <summary>Шесть уровней 0..1 (от басов к верхам) на каждом кадре спектра. Вызывается из потока звука.</summary>
    public static event Action<float[]>? Eyes;


    /// <summary>Уровень баса 0..1 на каждом кадре спектра. Вызывается из потока звука.</summary>
    public static event Action<float>? Beat;

    public void Dispose()
    {
        _retry?.Dispose();
        _calls.Dispose();

        lock (_gate)
            _users = 0;

        // При выходе ждём остановки: очередь доведёт её до конца.
        Enqueue(Apply);
        _worker.Wait(TimeSpan.FromSeconds(2));
    }
}
