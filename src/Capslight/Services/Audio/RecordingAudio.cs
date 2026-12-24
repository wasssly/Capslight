using System.Diagnostics;
using System.IO;
using Capslight.Core;
using NAudio.Wave;

namespace Capslight.Services;

/// <summary>
/// Звук системы для записи экрана: WASAPI loopback пишется в WAV, потом ffmpeg склеивает его с видео.
/// Loopback ничего не присылает, пока в системе тишина, поэтому паузы заполняются нулями по часам: иначе звук
/// «сжимался» бы и уезжал вперёд относительно картинки.
/// </summary>
internal sealed class RecordingAudio : IDisposable
{
    private readonly WasapiLoopbackCapture _capture;
    private readonly WaveFileWriter _writer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ManualResetEventSlim _stopped = new(false);
    private readonly object _gate = new();
    private long _writtenBytes;
    private bool _disposed;

    private RecordingAudio(string path)
    {
        _capture = new WasapiLoopbackCapture();
        try
        {
            _writer = new WaveFileWriter(path, _capture.WaveFormat);
        }
        catch
        {
            _capture.Dispose();
            throw;
        }
        _capture.DataAvailable += OnData;
        _capture.RecordingStopped += (_, _) =>
        {
            lock (_gate)
                if (!_disposed)
                    _stopped.Set();
        };
    }

    /// <summary>Начать запись звука в файл; null, если устройство вывода недоступно (причина в журнале).</summary>
    public static RecordingAudio? TryStart(string path)
    {
        RecordingAudio? audio = null;
        try
        {
            audio = new RecordingAudio(path);
            audio._capture.StartRecording();
            return audio;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException
                                       or InvalidOperationException)
        {
            audio?.Dispose();
            Log.Write(ex, "RecordingAudio.TryStart");
            return null;
        }
    }

    /// <summary>Остановить, дописать тишину до конца записи и закрыть файл.</summary>
    public void Stop()
    {
        if (_disposed)
            return;

        try
        {
            _capture.StopRecording();
            _stopped.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Write(ex, "RecordingAudio.Stop");
        }

        try
        {
            lock (_gate)
                FillSilence(0);
        }
        finally
        {
            Dispose();
        }
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            FillSilence(e.BytesRecorded);
            _writer.Write(e.Buffer, 0, e.BytesRecorded);
            _writtenBytes += e.BytesRecorded;
        }
    }

    // Нулевые отсчёты на всё время, которое по часам прошло, а данных не было (кроме приходящего блока).
    private void FillSilence(int incomingBytes)
    {
        var format = _capture.WaveFormat;
        var expected = (long)(_clock.Elapsed.TotalSeconds * format.AverageBytesPerSecond);
        var gap = expected - _writtenBytes - incomingBytes;
        gap -= gap % format.BlockAlign;
        if (gap < format.AverageBytesPerSecond / 20) // меньше 50 мс: обычный джиттер буферов
            return;

        var zeros = new byte[Math.Min(gap, 1 << 20)];
        while (gap > 0)
        {
            var count = (int)Math.Min(gap, zeros.Length);
            _writer.Write(zeros, 0, count);
            _writtenBytes += count;
            gap -= count;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
        }

        try { _writer.Dispose(); }
        finally
        {
            _capture.Dispose();
            _stopped.Dispose();
        }
    }
}
