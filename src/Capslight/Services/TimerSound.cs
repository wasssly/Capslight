using System.IO;
using Capslight.Core;
using NAudio.Wave;

namespace Capslight.Services;

/// <summary>
/// Звук окончания таймера, смены фазы помодоро и будильника. Мелодия синтезируется в памяти (колокольчик из нескольких
/// нот), поэтому не зависит от звуковой схемы Windows, где системные сигналы часто выключены, и не требует файлов.
/// </summary>
public static class TimerSound
{
    public enum Kind
    {
        /// <summary>Таймер дошёл до нуля: восходящий трезвучный перезвон.</summary>
        Finish,

        /// <summary>Смена фазы помодоро: короткий мягкий перезвон из двух нот.</summary>
        Phase,

        /// <summary>Будильник: перезвон дважды подряд, настойчивее.</summary>
        Alarm
    }

    private const int SampleRate = 44100;

    private static readonly Dictionary<Kind, byte[]> Cache = new();
    private static AppSettings? _settings;

    /// <summary>Подключает настройки: переключатель «Звук по окончании времени».</summary>
    public static void Bind(AppSettings settings) => _settings = settings;

    /// <summary>Проигрывает звук в фоне. force включает его даже при выключенной настройке (кнопка «Проверить звук»).</summary>
    public static void Play(Kind kind, bool force = false)
    {
        if (!force && _settings?.TimerSoundEnabled == false)
            return;

        _ = Task.Run(() => PlayCore(kind));
    }

    private static void PlayCore(Kind kind)
    {
        try
        {
            var pcm = Samples(kind);
            var stream = new RawSourceWaveStream(new MemoryStream(pcm), new WaveFormat(SampleRate, 16, 1));
            var output = new WaveOutEvent();
            output.PlaybackStopped += (_, _) =>
            {
                output.Dispose();
                stream.Dispose();
            };
            output.Init(stream);
            output.Play();
        }
        catch (Exception ex)
        {
            // нет звукового устройства: остаётся карточка
            Log.Write(ex, "TimerSound.Play");
        }
    }

    private static byte[] Samples(Kind kind)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(kind, out var pcm))
                Cache[kind] = pcm = ToPcm16(Mix(Melody(kind)));

            return pcm;
        }
    }

    // Мелодия: частота ноты, время начала в секундах, громкость 0..1.
    internal static (double Frequency, double Start, double Gain)[] Melody(Kind kind)
    {
        const double e5 = 659.25, g5 = 783.99, c6 = 1046.50, e6 = 1318.51, g6 = 1567.98;
        return kind switch
        {
            Kind.Phase => new[] { (g5, 0.0, 0.8), (c6, 0.20, 0.9) },
            Kind.Alarm => new[]
            {
                (c6, 0.0, 0.9), (e6, 0.18, 0.9), (g6, 0.36, 1.0),
                (c6, 1.10, 0.9), (e6, 1.28, 0.9), (g6, 1.46, 1.0)
            },
            _ => new[] { (e5, 0.0, 0.85), (g5, 0.17, 0.9), (c6, 0.34, 1.0), (c6, 1.05, 0.5) }
        };
    }

    // Колокольчик: основной тон и два обертона, быстрое нарастание и плавное затухание; верхние обертоны гаснут быстрее.
    internal static float[] Mix((double Frequency, double Start, double Gain)[] melody)
    {
        const double tail = 1.8;
        var length = (int)((melody.Max(note => note.Start) + tail) * SampleRate);
        var buffer = new float[length];

        foreach (var (frequency, start, gain) in melody)
        {
            var first = (int)(start * SampleRate);
            for (var i = 0; first + i < length; i++)
            {
                var t = i / (double)SampleRate;
                var attack = Math.Min(1, t / 0.006);
                var tone =
                    Math.Sin(2 * Math.PI * frequency * t) * Math.Exp(-t * 3.0)
                    + 0.35 * Math.Sin(2 * Math.PI * frequency * 2 * t) * Math.Exp(-t * 5.4)
                    + 0.12 * Math.Sin(2 * Math.PI * frequency * 3 * t) * Math.Exp(-t * 8.0);

                buffer[first + i] += (float)(tone * attack * gain * 0.32);
            }
        }

        // Мягкое ограничение: наложение нот не должно давать щелчков.
        for (var i = 0; i < buffer.Length; i++)
            buffer[i] = (float)Math.Tanh(buffer[i] * 1.3);

        return buffer;
    }

    internal static byte[] ToPcm16(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var value = (short)Math.Round(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue);
            bytes[i * 2] = (byte)(value & 0xFF);
            bytes[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }

        return bytes;
    }
}
