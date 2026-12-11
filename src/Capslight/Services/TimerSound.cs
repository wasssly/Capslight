using System.IO;
using Capslight.Core;
using NAudio.Wave;

namespace Capslight.Services;

/// <summary>
/// Звук окончания таймера, смены фазы помодоро и будильника. Мелодия синтезируется в памяти (несколько нот одним из тембров
/// на выбор), поэтому не зависит от звуковой схемы Windows, где системные сигналы часто выключены, и не требует файлов.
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

    /// <summary>Тембр и рисунок мелодии; выбирается в настройках таймеров.</summary>
    public enum Style
    {
        /// <summary>Маримба: короткие мягкие «деревянные» удары, по умолчанию.</summary>
        Marimba,

        /// <summary>Мягкий: низкие ноты с плавным нарастанием, без звона.</summary>
        Soft,

        /// <summary>Капли: короткие тихие «буль» с лёгким спуском высоты.</summary>
        Drops,

        /// <summary>Вибрафон: тёплый тон средней высоты с лёгким дрожанием.</summary>
        Vibraphone
    }

    /// <summary>Коды стилей в порядке показа в настройках; хранятся в AppSettings.TimerSoundStyle.</summary>
    public static readonly string[] StyleCodes = Enum.GetNames<Style>();

    private const int SampleRate = 44100;

    // Громкость новых тембров подобрана так, чтобы на слух они были не тише и не громче маримбы.
    private const double PeakSoft = 0.30;
    private const double PeakDrops = 0.42;
    private const double PeakVibraphone = 0.26;

    private static readonly Dictionary<(Style, Kind), float[]> Cache = new();
    private static AppSettings? _settings;

    /// <summary>Подключает настройки: переключатель «Звук по окончании времени», мелодию и громкость.</summary>
    public static void Bind(AppSettings settings) => _settings = settings;

    /// <summary>Проигрывает звук в фоне. force включает его даже при выключенной настройке (кнопка «Проверить звук»).</summary>
    public static void Play(Kind kind, bool force = false)
    {
        if (!force && _settings?.TimerSoundEnabled == false)
            return;

        var style = CurrentStyle;
        var gain = Gain(_settings?.TimerSoundVolume ?? 100);
        _ = Task.Run(() => PlayCore(style, kind, gain));
    }

    // Неизвестное значение (например, мелодия, которой больше нет) даёт маримбу.
    private static Style CurrentStyle =>
        Enum.TryParse<Style>(_settings?.TimerSoundStyle, out var style) && Enum.IsDefined(style) ? style : Style.Marimba;

    // Слух воспринимает громкость нелинейно: квадрат делает шаги ползунка примерно равными на слух.
    private static float Gain(int percent)
    {
        var level = Math.Clamp(percent, 0, 100) / 100f;
        return level * level;
    }

    private static void PlayCore(Style style, Kind kind, float gain)
    {
        try
        {
            var pcm = ToPcm16(Samples(style, kind), gain);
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

    private static float[] Samples(Style style, Kind kind)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue((style, kind), out var samples))
                Cache[(style, kind)] = samples = Mix(Melody(style, kind), style);

            return samples;
        }
    }

    // Мелодия: частота ноты, время начала в секундах, громкость 0..1. Новые мелодии держатся в низком и среднем
    // регистре: высокие ноты и яркие обертоны режут слух.
    internal static (double Frequency, double Start, double Gain)[] Melody(Style style, Kind kind)
    {
        const double c4 = 261.63, e4 = 329.63, g4 = 392.00, a4 = 440.00;
        const double c5 = 523.25, d5 = 587.33, e5 = 659.25, g5 = 783.99, a5 = 880.00, c6 = 1046.50;
        return (style, kind) switch
        {
            (Style.Soft, Kind.Phase) => new[] { (e4, 0.0, 0.9), (a4, 0.30, 1.0) },
            (Style.Soft, Kind.Alarm) => new[]
            {
                (c4, 0.0, 0.9), (e4, 0.28, 0.9), (g4, 0.56, 1.0),
                (c4, 1.60, 0.9), (e4, 1.88, 0.9), (g4, 2.16, 1.0)
            },
            (Style.Soft, _) => new[] { (c4, 0.0, 0.9), (e4, 0.28, 0.95), (g4, 0.56, 1.0), (c5, 0.84, 0.8) },

            (Style.Drops, Kind.Phase) => new[] { (g4, 0.0, 0.9), (c5, 0.16, 1.0) },
            (Style.Drops, Kind.Alarm) => new[]
            {
                (c5, 0.0, 0.9), (g4, 0.15, 0.9), (e5, 0.30, 1.0), (c5, 0.45, 0.9),
                (c5, 1.10, 0.9), (g4, 1.25, 0.9), (e5, 1.40, 1.0), (c5, 1.55, 0.9)
            },
            (Style.Drops, _) => new[] { (e5, 0.0, 0.9), (c5, 0.15, 0.9), (g4, 0.30, 0.9), (c5, 0.55, 1.0) },

            (Style.Vibraphone, Kind.Phase) => new[] { (d5, 0.0, 0.9), (g4, 0.26, 0.9) },
            (Style.Vibraphone, Kind.Alarm) => new[]
            {
                (c5, 0.0, 0.9), (e5, 0.22, 0.9), (g5, 0.44, 1.0),
                (c5, 1.40, 0.9), (e5, 1.62, 0.9), (g5, 1.84, 1.0)
            },
            (Style.Vibraphone, _) => new[] { (g4, 0.0, 0.9), (c5, 0.24, 0.95), (e5, 0.48, 1.0) },

            (_, Kind.Phase) => new[] { (e5, 0.0, 0.8), (a5, 0.16, 0.9) },
            (_, Kind.Alarm) => new[]
            {
                (c5, 0.0, 0.9), (e5, 0.13, 0.9), (g5, 0.26, 0.9), (c6, 0.39, 1.0),
                (c5, 1.10, 0.9), (e5, 1.23, 0.9), (g5, 1.36, 0.9), (c6, 1.49, 1.0)
            },
            _ => new[] { (g5, 0.0, 0.85), (e5, 0.15, 0.85), (c6, 0.30, 1.0), (c6, 0.62, 0.7) }
        };
    }

    internal static float[] Mix((double Frequency, double Start, double Gain)[] melody, Style style)
    {
        var tail = style switch
        {
            Style.Marimba => 0.9,
            Style.Drops => 0.5,
            _ => 1.8
        };

        var length = (int)((melody.Max(note => note.Start) + tail) * SampleRate);
        var buffer = new float[length];

        foreach (var (frequency, start, gain) in melody)
        {
            var first = (int)(start * SampleRate);
            for (var i = 0; first + i < length; i++)
            {
                var t = i / (double)SampleRate;
                buffer[first + i] += (float)(Voice(style, frequency, t) * gain);
            }
        }

        // Мягкое ограничение: наложение нот не должно давать щелчков.
        for (var i = 0; i < buffer.Length; i++)
            buffer[i] = (float)Math.Tanh(buffer[i] * 1.3);

        return buffer;
    }

    // Одна нота заданным тембром, t секунд от её начала.
    private static double Voice(Style style, double frequency, double t)
    {
        double Sine(double multiple) => Math.Sin(2 * Math.PI * frequency * multiple * t);

        switch (style)
        {
            // Мягкий: плавное нарастание 25 мс и слабая вторая гармоника, поэтому нет удара и звона.
            case Style.Soft:
            {
                var attack = Math.Min(1, t / 0.025);
                var tone = Sine(1) * Math.Exp(-t * 2.4) + 0.12 * Sine(2) * Math.Exp(-t * 4.0);
                return tone * attack * PeakSoft;
            }

            // Капли: чистый тон, который в начале на четверть выше и быстро опускается к ноте.
            case Style.Drops:
            {
                var attack = Math.Min(1, t / 0.003);
                var phase = 2 * Math.PI * frequency * (t + 0.25 * (1 - Math.Exp(-t * 30)) / 30);
                return Math.Sin(phase) * Math.Exp(-t * 11.0) * attack * PeakDrops;
            }

            // Вибрафон: почти чистый тон с дрожанием громкости 5,5 Гц, как у вибрафона с включённым мотором.
            case Style.Vibraphone:
            {
                var attack = Math.Min(1, t / 0.005);
                var tremolo = 1 + 0.22 * Math.Sin(2 * Math.PI * 5.5 * t);
                var tone = Sine(1) * Math.Exp(-t * 1.9) + 0.06 * Sine(4) * Math.Exp(-t * 9.0);
                return tone * tremolo * attack * PeakVibraphone;
            }

            // Маримба: почти чистый тон и призвук на четвёртой гармонике, оба гаснут быстро.
            default:
            {
                var attack = Math.Min(1, t / 0.003);
                var tone = Sine(1) * Math.Exp(-t * 7.0) + 0.25 * Sine(4) * Math.Exp(-t * 20.0);
                return tone * attack * 0.38;
            }
        }
    }

    internal static byte[] ToPcm16(float[] samples, float gain = 1f)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var value = (short)Math.Round(Math.Clamp(samples[i] * gain, -1f, 1f) * short.MaxValue);
            bytes[i * 2] = (byte)(value & 0xFF);
            bytes[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }

        return bytes;
    }
}
