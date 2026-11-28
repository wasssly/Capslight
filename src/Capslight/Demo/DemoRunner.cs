using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Capslight.Activities.Countdown;
using Capslight.Activities.Music;
using Capslight.Activities.Notifications;
using Capslight.Activities.Volume;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Demo;

/// <summary>
/// Запуск с ключом --demo: остров сам проходит по всем состояниям (музыка, громкость, уведомления,
/// таймер, главная) без реального плеера. Удобно, чтобы посмотреть вид и снять скриншоты.
/// </summary>
public sealed class DemoRunner
{
    private readonly MainWindow _window;
    private readonly ActivityManager _activities;
    private readonly SpectrumService _spectrum;
    private readonly DispatcherTimer _spectrumTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public DemoRunner(MainWindow window, ActivityManager activities, SpectrumService spectrum)
    {
        _window = window;
        _activities = activities;
        _spectrum = spectrum;
        _spectrumTimer.Tick += (_, _) => PushSpectrum();
    }

    public async Task RunAsync(CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(1200, cancellation);

            while (!cancellation.IsCancellationRequested)
            {
                await MusicAsync(cancellation);
                await VolumeAsync(cancellation);
                await ToastsAsync(cancellation);
                await TimerAsync(cancellation);
                await MenuAsync(cancellation);
                await SettingsAsync(cancellation);
                await HomeAsync(cancellation);
            }
        }
        catch (OperationCanceledException)
        {
            // демо остановили вместе с приложением
        }
    }

    private async Task MusicAsync(CancellationToken ct)
    {
        var music = _activities.Find<MusicActivity>();
        if (music == null)
            return;

        music.ShowDemo(MakeTrack(), MakeLyrics());
        _spectrumTimer.Start();

        await Task.Delay(7000, ct);   // компактный вид со строкой текста
        _window.SetExpanded(true);
        await Task.Delay(8000, ct);   // раскрытый плеер
        _window.SetExpanded(false);
        await Task.Delay(1200, ct);
    }

    private async Task VolumeAsync(CancellationToken ct)
    {
        var volume = _activities.Find<VolumeActivity>();
        if (volume == null)
            return;

        volume.Show(0.30f, false);
        await Task.Delay(900, ct);
        volume.Show(0.55f, false);
        await Task.Delay(900, ct);
        volume.Show(0.85f, false);
        await Task.Delay(1300, ct);
        volume.Show(0.85f, true);
        await Task.Delay(2000, ct);
    }

    private async Task ToastsAsync(CancellationToken ct)
    {
        var notifications = _activities.Find<NotificationActivity>();
        if (notifications == null)
            return;

        var toasts = new[]
        {
            new Toast(ToastKind.Good, "BatteryCharging", Loc.T("toast.charging"), "72%"),
            new Toast(ToastKind.Neutral, "BatteryFull", Loc.T("toast.onBattery"), "72%"),
            new Toast(ToastKind.Warning, "BatteryAlert", Loc.T("toast.batteryLow"), "20%"),
            new Toast(ToastKind.Good, "BatteryFull", Loc.T("toast.fullyCharged"), "100%"),
            new Toast(ToastKind.Neutral, "Headphones", "Studio Headphones", Loc.T("toast.audioOutput")),
            new Toast(ToastKind.Good, "Wifi", Loc.T("toast.wifi")),
            new Toast(ToastKind.Warning, "WifiOff", Loc.T("toast.noNetwork")),
            new Toast(ToastKind.Good, "Shield", Loc.T("toast.vpnOn"))
        };

        foreach (var toast in toasts)
        {
            notifications.Post(toast);
            await Task.Delay(2300, ct);
        }

        await Task.Delay(1500, ct);
    }

    private async Task TimerAsync(CancellationToken ct)
    {
        var countdown = _activities.Find<CountdownActivity>();
        if (countdown == null)
            return;

        countdown.Start(TimeSpan.FromSeconds(45)); // при музыке уходит в «пузырь»
        await Task.Delay(5500, ct);

        countdown.BeginSetting(7);                 // выбор минут
        await Task.Delay(4000, ct);

        countdown.Cancel();
        await Task.Delay(800, ct);
    }

    private async Task MenuAsync(CancellationToken ct)
    {
        _window.SetMenuOpen(true);   // меню острова
        await Task.Delay(3500, ct);
        _window.SetMenuOpen(false);
        await Task.Delay(900, ct);
    }

    private async Task SettingsAsync(CancellationToken ct)
    {
        _window.SetSettingsOpen(true);   // настройки прямо в острове
        await Task.Delay(4500, ct);
        _window.SetSettingsOpen(false);
        await Task.Delay(900, ct);
    }

    private async Task HomeAsync(CancellationToken ct)
    {
        _activities.Find<MusicActivity>()?.EndDemo();
        _spectrumTimer.Stop();
        await Task.Delay(1800, ct);

        _window.SetExpanded(true);
        await Task.Delay(6500, ct);
        _window.SetExpanded(false);
        await Task.Delay(1500, ct);
    }

    private void PushSpectrum()
    {
        var t = _clock.Elapsed.TotalSeconds;
        var beat = Math.Pow(Math.Max(0, Math.Sin(t * Math.PI * 2 * 1.9)), 4);
        var bands = new float[SpectrumService.Bands];

        for (var i = 0; i < bands.Length; i++)
        {
            // Полосы спектра приходят мощностью, поэтому уровень 0..1 переводим в децибелы и обратно в мощность.
            var position = i * 16.0 / bands.Length;
            var baseLevel = 0.55 * Math.Exp(-position * 0.12) + 0.12;
            var value = baseLevel * (0.6 + 0.4 * Math.Sin(t * (2.1 + position * 0.43) + position));
            if (position < 4)
                value += 0.4 * beat;

            bands[i] = (float)Math.Pow(10, (-62 + 45 * Math.Clamp(value, 0, 1)) / 10);
        }

        _spectrum.Inject(bands);
    }

    private static MusicInfo MakeTrack() => new(
        "Night Drive",
        "Capslight Demo",
        true,
        MakeCover(Color.FromRgb(0xFF, 0x5E, 0x7E), Color.FromRgb(0x4B, 0x2C, 0xC7)),
        TimeSpan.FromSeconds(222),
        TimeSpan.FromSeconds(4),
        DateTime.UtcNow,
        1.0,
        CanSeek: true);

    // Строки придуманы для демо и не относятся ни к какой настоящей песне.
    private static IReadOnlyList<LyricLine> MakeLyrics() => new[]
    {
        new LyricLine(TimeSpan.FromSeconds(5), "Streetlights hum a quiet tune"),
        new LyricLine(TimeSpan.FromSeconds(11), "Neon rivers on the glass"),
        new LyricLine(TimeSpan.FromSeconds(17), "Every window holds a moon"),
        new LyricLine(TimeSpan.FromSeconds(23), "Every second slipping past"),
        new LyricLine(TimeSpan.FromSeconds(29), "Hold the night a little longer"),
        new LyricLine(TimeSpan.FromSeconds(36), "Let the morning wait"),
        new LyricLine(TimeSpan.FromSeconds(44), "Let the morning wait for us")
    };

    private static BitmapSource MakeCover(Color from, Color to)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(from, to, 45), null, new Rect(0, 0, 256, 256));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), null, new Point(184, 72), 72, 72);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(55, 0, 0, 0)), null, new Point(64, 204), 96, 96);
        }

        var bitmap = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
