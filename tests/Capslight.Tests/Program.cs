using System.Text.Json;
using System.Windows;
using Capslight.Menu;
using Capslight.Core;
using Capslight.Services;

CheckExportConfirmation();
CheckBackups();
CheckSilence();
CheckPlayback();
Console.WriteLine("Проверены копии настроек, тишина и позиция трека.");

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static void CheckExportConfirmation()
{
    var saved = new List<bool>();
    IslandSettingsView.RequestExport(false, () => throw new InvalidOperationException("Лишний запрос"), saved.Add);
    Check(saved.SequenceEqual(new[] { false }), "Обычная копия должна сохраняться без запроса.");
    saved.Clear();
    foreach (var answer in new[] { MessageBoxResult.No, MessageBoxResult.Cancel, MessageBoxResult.None })
        IslandSettingsView.RequestExport(true, () => answer, saved.Add);
    Check(saved.Count == 0, "При отмене нельзя открывать сохранение полной копии.");
    IslandSettingsView.RequestExport(true, () => MessageBoxResult.Yes, saved.Add);
    Check(saved.SequenceEqual(new[] { true }), "Подтверждение должно сохранять одну полную копию.");
}

static void CheckBackups()
{
    var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Path.GetRandomFileName()));
    try
    {
        var backup = Path.Combine(folder.FullName, "backup.json");
        var destination = Path.Combine(folder.FullName, "settings.json");
        var local = new AppSettings { VlcPassword = "local-vlc", YoutubeMusicToken = "local-music" };
        var source = new AppSettings { VlcPassword = "test-vlc", YoutubeMusicToken = "test-music", MusicEnabled = false };
        AppSettings Read() => AppSettings.Load(destination);
        source.Export(destination, true);
        source.Export(destination + ".bak", true);
        Check(Read().VlcPassword == source.VlcPassword, "Не перенесён старый пароль");
        foreach (var file in new[] { destination, destination + ".bak" })
        {
            var stored = File.ReadAllText(file);
            Check(!stored.Contains(source.VlcPassword) && !stored.Contains(source.YoutubeMusicToken),
                "В настройках остались открытые данные доступа");
        }

        source.Export(backup, includeCredentials: false);
        var json = File.ReadAllText(backup);
        Check(!json.Contains(nameof(AppSettings.VlcPassword)) && !json.Contains(nameof(AppSettings.YoutubeMusicToken))
            && !json.Contains(source.VlcPassword) && !json.Contains(source.YoutubeMusicToken), "В копии остались данные доступа");
        Check(local.TryImport(backup, destination), "Не удалось восстановить копию без данных доступа");
        var restored = Read();
        Check(!restored.MusicEnabled && restored.VlcPassword == local.VlcPassword &&
            restored.YoutubeMusicToken == local.YoutubeMusicToken, "Потеряны местные подключения");

        source.Export(backup, includeCredentials: true);
        Check(local.TryImport(backup, destination), "Не удалось восстановить полную копию");
        restored = Read();
        Check(restored.VlcPassword == "test-vlc" && restored.YoutubeMusicToken == "test-music", "Неполная копия");

        var original = File.ReadAllText(destination);
        foreach (var invalid in new[] { "{}", "[1]", "{", """{"Unknown":true}""", """{"Language":null}""",
                     """{"Alarms":[null]}""", """{"MusicEnabled":7}""" })
        {
            File.WriteAllText(backup, invalid);
            Check(!local.TryImport(backup, destination), "Принята неверная копия");
            Check(File.ReadAllText(destination) == original, "Неверная копия затёрла настройки");
        }

        File.WriteAllText(backup, """{"VlcPassword":"","FutureOption":2}""");
        using (File.Open(destination, FileMode.Open, FileAccess.Read, FileShare.None))
            Check(!local.TryImport(backup, destination), "Импорт сообщил об успехе при блокировке файла");
        Check(File.ReadAllText(destination) == original, "После сбоя изменились настройки");
        Check(local.TryImport(backup, destination), "Не принята частичная копия");
        restored = Read();
        Check(restored.VlcPassword == "" && restored.YoutubeMusicToken == local.YoutubeMusicToken,
            "Пустое значение и отсутствующий ключ обработаны одинаково");
    }
    finally
    {
        folder.Delete(recursive: true);
    }
}

static void CheckSilence()
{
    var meter = new BandMeter(3);
    var bands = new float[SpectrumAnalyzer.Bands];
    foreach (var level in new[] { 0f, 9.9e-8f, 1e-7f, 0.25f, 0f, 0.25f })
    {
        Array.Fill(bands, level);
        meter.Measure(bands, 0.03);
        Check(meter.Heights.All(h => level < 0.25f ? h < 1e-6 : h > 0.5), "Неверная реакция на тишину или звук");
    }
    Array.Clear(bands);
    bands[0] = 1;
    meter.Measure(bands, 0.03);
    Check(meter.Heights[0] > 0 && meter.Heights[1] == 0 && meter.Heights[2] == 0, "Движутся тихие полосы");
}

static void CheckPlayback()
{
    var clock = new PlayerClock();
    var start = DateTime.UnixEpoch;
    var duration = TimeSpan.FromMinutes(3);
    PlayerClock.Result At(int seconds, bool playing = true, double rate = 1, RemoteState? state = null) =>
        clock.Resolve("a", playing, rate, state, start.AddSeconds(seconds), start.AddSeconds(seconds), start, duration);

    Check(At(2).Position.TotalSeconds == 2, "Не учтена задержка загрузки обложки");
    At(5, playing: false);
    Check(At(10, playing: false).Position.TotalSeconds == 5, "На паузе идёт время");
    At(11, rate: 2);
    Check(At(13, rate: 2).Position.TotalSeconds == 9, "Не учтена скорость воспроизведения");
    clock.Seeked(TimeSpan.FromSeconds(30), start.AddSeconds(13));
    Check(At(14, rate: 2).Position.TotalSeconds == 32, "Потеряна перемотка");
    var frozen = new RemoteState(TimeSpan.FromSeconds(42), duration);
    Check(At(15, state: frozen).Live, "Первое показание отклонено");
    var later = At(19, state: frozen);
    Check(!later.Live && later.Position.TotalSeconds == 46, "Часы вернулись к застывшему показанию");
    var now = start.AddSeconds(20);
    var next = clock.Resolve("b", true, 1, frozen, now, now, now, TimeSpan.Zero);
    Check(!next.Live && next.Position == TimeSpan.Zero && next.Duration == TimeSpan.Zero,
        "Новый трек унаследовал время предыдущего");
}
