using System.Text.Json;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Net.Http;
using System.Windows;
using Capslight.Menu;
using Capslight.Activities.Clipboard;
using Capslight.Activities.Countdown;
using Capslight.Activities.Home;
using Capslight.Activities.Music;
using Capslight.Core;
using Capslight.Services;
using Capslight.Services.Updates;

CheckBanners();
CheckMessengerToasts();
CheckGestures();
CheckExportConfirmation();
CheckBackups();
CheckSilence();
CheckPlayback();
CheckMediaTitles();
CheckTelegramPlayback();
CheckStorage();
CheckClipboardSearch();
CheckClipboardUndo();
CheckTime();
CheckSources();
CheckAudioSessions();
CheckCapture();
CheckShapeAndMotion();
CheckLanguages();
CheckReleaseHistory();
await CheckTranslation();
await CheckUpdateArchive();
Console.WriteLine("Проверены данные, таймеры, музыка, запись, геометрия, анимации и локализация.");

static void CheckMessengerToasts()
{
    var settings = new AppSettings { NotifyTelegram = true, NotifyDiscord = true };
    var logo = new System.Windows.Media.DrawingImage();
    foreach (var text in new[] { "Incoming video call", "ВХОДЯЩИЙ ЗВОНОК" })
        Check(MessengerToasts.Create("Telegram", [text], logo, settings) is { Kind: ToastKind.Good, Seconds: 25 },
            "Входящий звонок принят за обычное сообщение");

    foreach (var text in new[] { "@here", "Упомянули вас" })
        Check(MessengerToasts.Create("Discord", [text], logo, settings)?.Kind == ToastKind.Warning,
            "Не распознано упоминание Discord");
    Check(MessengerToasts.Create("Discord", ["Привет"], logo, settings)?.Kind == ToastKind.Neutral,
        "Обычное сообщение принято за упоминание");
}

static void CheckBanners()
{
    var name = "CapslightTest-" + Guid.NewGuid().ToString("N");
    var root = Microsoft.Win32.Registry.CurrentUser;
    try
    {
        using var key = root.CreateSubKey(name, true, Microsoft.Win32.RegistryOptions.Volatile);
        // После каждого вызова закрываем ключ, как при перезапуске процесса.
        void Apply(bool hide)
        {
            using var backup = key.CreateSubKey("Backup", true, Microsoft.Win32.RegistryOptions.Volatile);
            BannerSettings.Update(key, backup, name, hide);
            if (!hide)
                Check(backup.ValueCount == 0, "После восстановления осталась резервная копия");
        }

        foreach (var value in new int?[] { null, 0, 1 })
        {
            key.DeleteValue("ShowBanner", false);
            if (value.HasValue)
                key.SetValue("ShowBanner", value.Value);
            Apply(true);
            Apply(true);
            Check(key.GetValue("ShowBanner") is 0, "Баннер не скрыт");
            using (var saved = key.OpenSubKey("Backup"))
                Check(Equals(saved?.GetValue(name), value == 0 ? (int?)null : value ?? -1), "Неверная копия баннера после сбоя");
            Apply(false);
            Apply(false);
            Check(Equals(key.GetValue("ShowBanner"), value), "Изменена исходная настройка баннера");
        }

        key.DeleteValue("ShowBanner");
        Apply(true);
        key.SetValue("ShowBanner", 1);
        Apply(false);
        Check(key.GetValue("ShowBanner") is 1, "Потеряно изменение пользователя");
    }
    finally
    {
        root.DeleteSubKeyTree(name, false);
    }
}

static void CheckGestures()
{
    var swipe = new IslandGesture();
    swipe.Begin(0);
    swipe.Move(12, 4, 20);
    swipe.Move(45, 70, 200);
    Check(!swipe.Vertical && swipe.Direction == 1, "Жест сменил ось");
    swipe.Move(1, 0, 250);
    Check(swipe.Dragging && swipe.Direction == 0, "Возврат не отменил жест");
    swipe.Begin(0);
    swipe.Move(0, -20, 32);
    Check(swipe.Vertical && swipe.Direction == -1, "Не распознан взмах");
    swipe.Move(0, -20, 240);
    Check(swipe.Direction == 0, "Сохранилась устаревшая скорость");

    for (var index = 0; index < 11; index++)
    {
        var page = index / 6;
        var slot = ToolsPanel.QuickSlot(index);
        var center = new Point(slot.X - page * 447 + 74.5, slot.Y + 25);
        Check(ToolsPanel.QuickIndex(center, page, 11) == index, "Плитка попала в чужую ячейку");
    }
    Check(ToolsPanel.QuickIndex(new Point(446, 99), 1, 11) == 10, "Выход за конец неполной страницы");
}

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
        Check(!local.ExplodeOnClear, "По умолчанию должно использоваться рассыпание");
        var source = new AppSettings { VlcPassword = "test-vlc", YoutubeMusicToken = "test-music", MusicEnabled = false, ExplodeOnClear = true };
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
        Check(restored.ExplodeOnClear, "Не восстановлен эффект очистки");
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
    var lumisense = PlayerRemotes.ForAppId("Lumisense.exe");
    Check(MusicService.CanSeekFromClock(lumisense, TimeSpan.FromMinutes(3)), "Скрытый Lumisense потерял перемотку");
    Check(!MusicService.CanSeekFromClock(lumisense, TimeSpan.Zero), "Перемотка без длительности");
    Check(!MusicService.CanSeekFromClock(null, TimeSpan.FromMinutes(3)), "Неизвестный плеер получил перемотку");
    Check(LumisenseRemote.SeekSteps(TimeSpan.FromSeconds(126), TimeSpan.FromSeconds(141)) == 3,
        "Фоновая перемотка Lumisense вперёд");
    Check(LumisenseRemote.SeekSteps(TimeSpan.FromSeconds(172), TimeSpan.FromSeconds(126)) == -9,
        "Фоновая перемотка Lumisense назад");
    Check(LumisenseRemote.SeekSteps(TimeSpan.FromSeconds(126), TimeSpan.FromSeconds(128)) == 0,
        "Лишний шаг перемотки Lumisense");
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

static void CheckClipboardSearch()
{
    var text = new ClipboardEntry { Text = new string('x', 310) + "  Длинная\nстрока" };
    var match = ClipboardRow.Create(text, "длинная строка");
    Check(match?.Entry == text && match.SearchText.EndsWith("Длинная строка") && match.Preview.Length <= 160,
        "Поиск должен видеть текст за пределами превью и сохранять исходную запись");
    var files = new ClipboardEntry { Kind = ClipboardKind.Files, Text = "first.txt\nОтчёт.pdf" };
    var file = ClipboardRow.Create(files, "отчёт");
    Check(file?.Preview == "Отчёт.pdf  +1" && file.Entry == files, "Не найден второй файл в группе");
    Check(ClipboardRow.Create(text, "нет совпадений") == null, "Лишняя запись в результатах поиска");
    var image = new ClipboardEntry
    {
        Kind = ClipboardKind.Image,
        Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")
    };
    var thumb = ClipboardRow.Create(image, "")?.Thumb;
    Check(thumb != null && ReferenceEquals(thumb, ClipboardRow.Create(image, "1×1")?.Thumb),
        "Поиск повторно создаёт миниатюру");
}

static void CheckClipboardUndo()
{
    var history = new ClipboardHistory();
    history.AddText("first", "Session");
    history.AddText("second", "Session");
    history.AddText("third", "Session");
    var entry = history.Items[1];
    entry.Utc = history.Items[0].Utc;
    var restore = history.Remove(entry, "Session");
    history.AddText("fourth", "Session");
    restore?.Invoke();
    Check(history.Items.Count == 4 && history.Items[2] == entry, "После отмены изменился порядок записей");

    restore = history.Remove(entry, "Session");
    history.AddText("second", "Session");
    restore?.Invoke();
    Check(history.Items.Count == 4 && history.Items[0] != entry && history.Items[0].Text == "second",
        "Отмена заменила повторно скопированную запись");

    var expired = history.Items[0];
    expired.Utc = DateTime.UtcNow.AddHours(-2);
    history.Remove(expired, "Hour")?.Invoke();
    Check(!history.Items.Contains(expired), "Отмена вернула запись с истёкшим сроком хранения");

    var before = history.Items.ToArray();
    var latest = history.Remove(before[0], "Session");
    var previous = history.Remove(before[1], "Session");
    previous?.Invoke();
    latest?.Invoke();
    Check(history.Items.SequenceEqual(before), "Пошаговая отмена нарушила порядок записей");

    var after = new ClipboardHistory();
    after.AddText(before[0].Text, "Session");
    var duplicate = after.Items[0];
    after.AddText("new", "Session");
    after.RestoreCleared(before.Append(expired).ToArray(), "Hour");
    Check(after.Items.Count == before.Length + 1 && after.Items[0].Text == "new" && after.Items[1] == duplicate
        && after.Items.Skip(2).SequenceEqual(before.Skip(1)), "После отмены очистки потеряны новые записи или появились дубликаты");
}

static void CheckStorage()
{
    var dir = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Path.GetRandomFileName()));
    try
    {
        var path = Path.Combine(dir.FullName, "settings.json");
        JsonStore.Write(path, """{"MusicEnabled":false}""");
        JsonStore.Write(path, """{"MusicEnabled":true}""", backup: true);
        File.WriteAllText(path, "{");
        Check(!AppSettings.Load(path).MusicEnabled, "Не восстановлена предыдущая копия");
        Check(dir.GetFiles("settings.json.corrupt-*").Length == 1, "Повреждённый файл не сохранён");
        var stamp = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(path, stamp);
        var before = File.GetLastWriteTimeUtc(path);
        AppSettings.Load(path);
        Check(File.GetLastWriteTimeUtc(path) == before, "Лишняя перезапись настроек");

        JsonStore.Write(path, """{"Alarms":[null]}""", backup: true);
        Check(!AppSettings.Load(path).MusicEnabled, "Неверная коллекция попала в настройки");

        var notes = Path.Combine(dir.FullName, "notes.json");
        var legacy = Path.Combine(dir.FullName, "notes.txt");
        File.WriteAllText(legacy, "legacy");
        Check(NotesStore.Load(notes, legacy)?.Single().Text == "legacy", "Потеря старой заметки");
        File.WriteAllText(notes, "{");
        Check(NotesStore.Load(notes, legacy) == null && File.ReadAllText(notes) == "{", "Повреждённый блокнот");
        JsonStore.Enqueue(notes, new[] { new Note { Text = "first" } }, "test");
        JsonStore.Enqueue(notes, new[] { new Note { Text = "last" } }, "test");
        var history = Path.Combine(dir.FullName, "history.json");
        var entry = new NotificationEntry { Title = "Встреча", Detail = "Офис", Source = "Calendar", Launch = "private" };
        Check(entry.Matches("встреч") && entry.Matches("ОФИС") && entry.Matches("calendar"),
            "Поиск по уведомлениям пропустил совпадение");
        Check(!entry.Matches("private") && !new NotificationEntry().Matches("текст") && entry.Matches(""),
            "Неверная фильтрация истории уведомлений");
        NotificationHistory.Save(history, new[] { new NotificationEntry { Title = "test" } });
        NotificationHistory.Save(history, Array.Empty<NotificationEntry>());
        JsonStore.Flush();
        Check(NotesStore.Load(notes, legacy)?.Single().Text == "last", "Неверный порядок сохранения заметок");
        Check(File.ReadAllText(history) == "[]", "Очистка истории не сохранилась");
    }
    finally
    {
        dir.Delete(recursive: true);
    }
}

static void CheckTime()
{
    var start = TimeSpan.FromDays(2);
    var timer = new CountdownItem(1, TimeSpan.FromSeconds(20), null, start);
    timer.Pause(start + TimeSpan.FromSeconds(4));
    timer.Resume(start + TimeSpan.FromHours(2));
    var end = start + TimeSpan.FromHours(2) + TimeSpan.FromSeconds(16);
    Check(!timer.Tick(end - TimeSpan.FromMilliseconds(1)) && timer.Tick(end) && !timer.Tick(end),
        "Таймер должен сработать ровно один раз после паузы");
    var now = new DateTime(2026, 8, 2, 0, 3, 0);
    var previous = now.AddMinutes(-6);
    Check(AlarmService.Due("23:59", previous, now, default), "Пропущен будильник через полночь");
    Check(!AlarmService.Due("23:59", previous, now, now.AddMinutes(-4)), "Повторный будильник");
    Check(!AlarmService.Due("23:01", now.AddHours(-2), now, default), "Устаревший сигнал");
    Check(!AlarmService.Due("25:10", previous, now, default), "Неверное время");
    var culture = System.Globalization.CultureInfo.CurrentCulture;
    try
    {
        var custom = (System.Globalization.CultureInfo)culture.Clone();
        custom.DateTimeFormat.TimeSeparator = ".";
        System.Globalization.CultureInfo.CurrentCulture = custom;
        Check(AlarmService.Due("00:03", previous, now, default), "Разделитель времени помешал сигналу");
    }
    finally
    {
        System.Globalization.CultureInfo.CurrentCulture = culture;
    }
}

static void CheckSources()
{
    var paused = new MusicInfo("A", "", false, null, TimeSpan.Zero, TimeSpan.Zero, DateTime.UtcNow, 1);
    var local = paused with { Title = "B", IsPlaying = true, IsLocal = true };
    var playing = paused with { IsPlaying = true };
    Check(MusicActivity.SelectSource(paused, local) == local, "Игнорируется локальный плеер");
    Check(MusicActivity.SelectSource(playing, local) == playing, "Неверный приоритет системного плеера");
    Check(MusicActivity.SelectSource(null, null) == null, "Плеер остался после закрытия");
}

static void CheckMediaTitles()
{
    const string title = "СПЛИН — Катись, колесо [Клип]";
    Check(MusicActivity.DisplayTrack(title, "Сплин - Topic", "YouTube Music") == ("Катись, колесо", "Сплин"),
        "Исполнитель остался в названии");
    Check(MusicActivity.DisplayTrack(title, "Канал", "chrome.exe") == ("Катись, колесо", "СПЛИН"),
        "Название клипа из браузера не разобрано");
    Check(MusicActivity.DisplayTrack("A - B – Live", "", "YouTube Music") == ("B – Live", "A"),
        "Потеряна часть названия");
    Check(MusicActivity.DisplayTrack("Раз — два", "Другая группа", "Spotify.exe").Title == "Раз — два",
        "Разрезано настоящее название");
    Check(MusicActivity.DisplayTrack("MK SZ_1.mp4", "", "Telegram.exe").Title == "MK SZ_1.mp4",
        "Изменено имя медиафайла");
}

static void CheckTelegramPlayback()
{
    Check(AudioMixer.ClassifyTelegramAudio([12], [12]) == TelegramAudio.Shared, "Звонок принят за воспроизведение");
    Check(AudioMixer.ClassifyTelegramAudio([12, 12], [12]) == TelegramAudio.Media, "Звонок скрыл отдельную сессию плеера");
    Check(AudioMixer.ClassifyTelegramAudio([12], [14]) == TelegramAudio.Media, "Чужой микрофон скрыл воспроизведение");
    Check(AudioMixer.ClassifyTelegramAudio([], [12]) == TelegramAudio.Silent, "Один микрофон принят за плеер");
    var idle = new TelegramPlayback();
    var message = new MusicInfo("Канал", "MK SZ_1.mp4", true, null, TimeSpan.Zero,
        TimeSpan.Zero, DateTime.UnixEpoch, 1, Source: "Telegram.TelegramDesktop_test!Telegram");
    Check(!idle.IsStalled(message, 0, () => TelegramAudio.Silent), "Первый снимок принят за конец");
    Check(!idle.IsStalled(message, 2000, () => TelegramAudio.Silent), "Слишком раннее скрытие");
    Check(idle.IsStalled(message, 3500, () => TelegramAudio.Silent), "Зависшее сообщение без длительности");
    Check(idle.IsStalled(message, 4000, () => TelegramAudio.Silent), "Повторная публикация вернула сообщение");
    Check(!idle.IsStalled(message, 5000, () => TelegramAudio.Media), "Возобновившийся звук не распознан");
    Check(!idle.IsStalled(message, 6500, () => TelegramAudio.Silent) && !idle.IsStalled(message, 8000, () => null),
        "Ошибка аудиоустройства принята за тишину");
    var voice = message with { Artist = "Voice", Duration = TimeSpan.FromSeconds(8), Position = TimeSpan.FromSeconds(8) };
    Check(!idle.IsStalled(voice, 9000, () => TelegramAudio.Silent) && !idle.IsStalled(voice, 11000, () => TelegramAudio.Silent) &&
          idle.IsStalled(voice, 12500, () => TelegramAudio.Silent), "Зависшее голосовое на последней секунде");
    Check(!idle.IsStalled(voice with { Position = TimeSpan.Zero }, 13000, () => TelegramAudio.Silent), "Не распознан повтор");
    Check(!idle.IsStalled(message with { Source = "Spotify.exe" }, 20000, () => throw new InvalidOperationException()),
        "Проверка Telegram затронула другой плеер");
    var probes = 0;
    TelegramAudio? Silent() { probes++; return TelegramAudio.Silent; }
    for (var now = 0; now <= 12000; now += 500)
        idle.IsStalled(message, now, Silent, 2);
    Check(probes == 4, "После скрытия аудиосессии опрашиваются слишком часто");
    Check(!idle.IsStalled(message, 12500, () => TelegramAudio.Media, 2), "Пропущено возобновление без смены позиции");
    Check(!idle.IsStalled(message with { Position = TimeSpan.FromSeconds(1) }, 13000, Silent, 2),
        "Движение позиции не вернуло сообщение");

    Check(AudioMixer.ClassifyTelegramPeaks([(12, 0f)], []) == TelegramAudio.Quiet,
        "Открытый поток без звука принят за воспроизведение");
    Check(AudioMixer.ClassifyTelegramPeaks([(12, 0f), (12, 0.001f)], [12]) == TelegramAudio.Shared,
        "Молчащий поток сообщения превратил звонок в плеер");
    var quiet = new TelegramPlayback();
    for (var now = 0; now < 4500; now += 500)
        Check(!quiet.IsStalled(message, now, () => TelegramAudio.Quiet), "Пауза в речи скрыла сообщение");
    Check(quiet.IsStalled(message, 4500, () => TelegramAudio.Quiet), "Активный поток тишины удерживает видео");
    Check(!quiet.IsStalled(message, 6000, () => TelegramAudio.Media), "Возврат звука не вернул видео");

    for (var now = 7000; now <= 11500; now += 500)
    {
        var frame = voice with { Position = voice.Duration - TimeSpan.FromMilliseconds(now % 1000 == 0 ? 20 : 80) };
        var stalled = quiet.IsStalled(frame, now, () => TelegramAudio.Quiet);
        Check(stalled == (now == 11500), "Колебания позиции на последнем кадре помешали скрытию");
    }

    var call = new TelegramPlayback();
    var shared = voice with { Position = TimeSpan.FromSeconds(2), Rate = 1.5 };
    for (var now = 0; now < 6500; now += 500)
        Check(!call.IsStalled(shared, now, () => TelegramAudio.Shared), "Звонок скрыл сообщение до конца");
    Check(call.IsStalled(shared, 6500, () => TelegramAudio.Shared), "Звонок удерживает завершённое сообщение");
    Check(!call.IsStalled(shared with { Position = TimeSpan.FromSeconds(3) }, 7000, () => TelegramAudio.Shared),
        "Позиция не вернула плеер во время звонка");
    Check(!call.IsStalled(message, 8000, () => TelegramAudio.Shared) &&
          !call.IsStalled(message, 10000, () => TelegramAudio.Shared) &&
          call.IsStalled(message, 11500, () => TelegramAudio.Shared), "Звонок удерживает старое видео без длительности");
}

static void CheckAudioSessions()
{
    const string app = "Example.Package_123!Music";
    Check(AudioMixer.MatchesPlayer(app, "PlayerHost", app), "Не распознано приложение Windows");
    Check(!AudioMixer.MatchesPlayer(app, "Music", "Other_123!Music"), "Выбрано другое приложение");
    Check(!AudioMixer.MatchesPlayer(app, "Music", null), "Совпадение по общему слову");
    Check(AudioMixer.MatchesPlayer(@"C:\Music\VLC.exe", "vlc", null), "Не распознан путь к плееру");
    Check(AudioMixer.MatchesPlayer("velopack.Lumisense", "Lumisense", null), "Не распознан Lumisense");
    Check(AudioMixer.MatchesPlayer("YouTube Music", "youtube-music", null), "Не распознан YouTube Music");
    Check(!AudioMixer.MatchesPlayer("Spotify.exe", "SpotifyHelper", null), "Выбран вспомогательный процесс");
}

static void CheckCapture()
{
    var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, Path.GetRandomFileName()));
    try
    {
        var video = Path.Combine(folder.FullName, "sample.mp4");
        var wav = Path.ChangeExtension(video, ".wav");
        File.WriteAllBytes(video, new byte[2048]);
        Check(ScreenRecorder.AudioPair.Read(video, 0) == null, "Предложено восстановление без звука");
        File.WriteAllBytes(wav, new byte[128]);
        var pair = ScreenRecorder.AudioPair.Read(video, 0.45);
        Check(pair?.Offset == 0.45 && ScreenRecorder.AudioPair.Read(video, double.NaN) == null,
            "Неверная проверка сдвига звука");
        var copy = Path.ChangeExtension(video, ".recovered.mp4");
        var metadata = video + ".audio.json";
        File.WriteAllBytes(copy, new byte[3096]);
        File.WriteAllText(metadata, JsonSerializer.Serialize(pair));
        var removed = new List<string>();
        Check(ScreenRecorder.CleanSources(copy, true, removed.Add) == null, "Нет отметки восстановления");
        File.WriteAllText(metadata, JsonSerializer.Serialize(pair! with
        {
            RecoveredBytes = 3096, RecoveredTime = File.GetLastWriteTimeUtc(copy).Ticks
        }));
        Check(ScreenRecorder.CleanSources(copy, false, removed.Add) == null && removed.Count == 0,
            "Очистка без подтверждения");
        Check(ScreenRecorder.CleanSources(copy, true, removed.Add)?.Complete == true &&
            removed.SequenceEqual(new[] { video, wav, metadata }), "Ошибочный набор исходников");
        removed.Clear();
        var partial = ScreenRecorder.CleanSources(copy, true, path =>
        {
            if (path == wav)
                throw new IOException();
            removed.Add(path);
        });
        Check(partial is { Video: ScreenRecorder.CleanupStatus.Moved, Audio: ScreenRecorder.CleanupStatus.Failed,
            Metadata: ScreenRecorder.CleanupStatus.Skipped } && removed.SequenceEqual(new[] { video }),
            "Потерян результат частичной очистки");
        File.Delete(video);
        removed.Clear();
        var retry = ScreenRecorder.CleanSources(copy, true, removed.Add);
        Check(retry is { Video: ScreenRecorder.CleanupStatus.Missing, Complete: true } &&
            removed.SequenceEqual(new[] { wav, metadata }), "Повторная очистка не завершена");
        removed.Clear();
        File.WriteAllBytes(video, new byte[2048]);
        File.SetLastWriteTimeUtc(video, new DateTime(pair!.VideoTime, DateTimeKind.Utc));
        var cancelled = ScreenRecorder.CleanSources(copy, true, _ => throw new OperationCanceledException());
        Check(cancelled is { Video: ScreenRecorder.CleanupStatus.Cancelled, Audio: ScreenRecorder.CleanupStatus.Skipped,
            Metadata: ScreenRecorder.CleanupStatus.Skipped }, "После отмены очистка продолжилась");
        File.WriteAllBytes(copy, new byte[4000]);
        Check(ScreenRecorder.CleanSources(copy, true, removed.Add) == null && removed.Count == 0,
            "Очистка после замены готового файла");
        File.WriteAllBytes(wav, new byte[256]);
        Check(ScreenRecorder.AudioPair.Read(video, 0.45) != pair, "Подменённая запись принята");
    }
    finally
    {
        folder.Delete(recursive: true);
    }

    Check(ScreenRecorder.CanReplace(true, 0, 4096), "Исправная запись отклонена");
    Check(!ScreenRecorder.CanReplace(false, 0, 4096) && !ScreenRecorder.CanReplace(true, 1, 4096)
          && !ScreenRecorder.CanReplace(true, 0, 12), "Нельзя заменять запись неполным результатом");
}

static void CheckShapeAndMotion()
{
    var motionSettings = new AppSettings();
    Check(Capslight.Controls.Motion.Reason(motionSettings, true, false, false) == "settings.motionWindows",
        "По умолчанию остров должен следовать Windows");
    motionSettings.FollowWindowsAnimations = false;
    Check(Capslight.Controls.Motion.Reason(motionSettings, true, false, false) == null &&
          Capslight.Controls.Motion.Reason(motionSettings, true, false, true) == "settings.motionGame",
        "Неверный приоритет анимаций Windows и игрового режима");
    motionSettings.PowerSaving = true;
    Check(Capslight.Controls.Motion.Reason(motionSettings, true, true, false) == "settings.motionBattery",
        "Потеряна экономия энергии на батарее");
    motionSettings.ReduceMotion = true;
    Check(Capslight.Controls.Motion.Reason(motionSettings, true, false, false) == "settings.motionOff",
        "Явное отключение движения должно сохраняться");

    var path = SmoothShape.RoundedRect(0, 0, 260, 34, 17);
    Check(path.Segments.Count > 0 && path.Segments.All(p => double.IsFinite(p.X) && double.IsFinite(p.Y)),
        "Неверный контур острова");
    Check(Metaball.Bridge(0, 0, 10, 0, 0, 10, 1) == null, "Лишняя перемычка");
    foreach (var hz in new[] { 60, 120, 144 })
    {
        var spring = new Spring(34) { Target = 184 };
        for (var i = 0; i < hz * 2; i++)
            spring.Advance(1d / hz);
        Check(spring.IsSettled && spring.Value == 184, "Пружина не остановилась");
        spring.Snap(34);
        Check(spring.IsSettled && spring.Value == 34, "Мгновенное сворачивание не завершилось");
    }
}

static void CheckReleaseHistory()
{
    Check(ReleaseHistory.Entries.Count > 0 && ReleaseHistory.Entries.All(entry => entry.Count > 0),
        "В сборке нет истории изменений");
    var entries = ReleaseHistory.Parse("""
        [
          {"prerelease":true,"date":"20.12.2026","changes":[{"type":"added","text":"Вторая"}]},
          {"prerelease":true,"date":"01.12.2026","changes":[{"type":"fixed","text":"Первая"}]},
          {"changes":[{"type":"fixed","text":"Релиз"}]}
        ]
        """);
    Check(entries[0].Version == "1.0.0" && entries[1].Version == "1.0.0 beta 2" &&
          entries[2].Notes.Contains("Первая"), "Нарушен порядок выпусков");
    var sequence = new ReleaseSequence();
    Check(sequence.Next("", false, ["Релиз"]) == "1.0.0" &&
          sequence.Next("", true, ["Добавлен новый режим"]) == "1.1.0-beta.1" &&
          sequence.Next("", true, ["Исправление"]) == "1.1.0-beta.2" &&
          sequence.Next("", false, ["Исправление"]) == "1.1.0" &&
          sequence.Next("", false, ["Исправление"]) == "1.1.1" &&
          sequence.Next("", true, ["Несовместимые изменения"]) == "2.0.0-beta.1" &&
          sequence.Next("", false, ["Релиз"]) == "2.0.0", "Сбой нумерации выпусков после стабильной версии");
    Check(SettingsIndex.Search("changelog").Any(hit => hit.PageId == "history"), "История отсутствует в поиске");
}

static async Task CheckTranslation()
{
    Check(!new AppSettings().ChangelogAutoTranslate, "Перевод должен включаться явно");
    Check(ChangelogMachineTranslator.ParseResponse("[]") == null, "Принят пустой ответ переводчика");
    Check(!ChangelogMachineTranslator.IsPlausible("Текст", "Текст"), "Оригинал принят за перевод");
    var path = Path.Combine(AppContext.BaseDirectory, Path.GetRandomFileName());
    try
    {
        using var handler = new TranslationHandler();
        using var http = new System.Net.Http.HttpClient(handler);
        ChangelogMachineTranslator Create() => new(() => http, path, TimeSpan.Zero, 1);
        var translator = Create();
        var count = await translator.TranslateAsync(["Новая версия", "Новая версия", "English"], null, default);
        Check(count == 1 && handler.Requests == 1, "Повторный перевод или запрос английского текста");
        var cached = Create();
        Check(cached.TryGetCached("Новая версия", out var text) && text == "New version", "Не восстановлен кэш");
        await cached.TranslateAsync(["Новая версия"], null, default);
        Check(handler.Requests == 1, "Пункт из кэша отправлен повторно");
        handler.Blocked = true;
        await cached.TranslateAsync(["Ошибка"], null, default);
        await cached.TranslateAsync(["Повтор"], null, default);
        Check(handler.Requests == 2 && !cached.TryGetCached("Ошибка", out _), "Нет паузы после отказа сервиса");
    }
    finally
    {
        File.Delete(path);
    }
}

static void CheckLanguages()
{
    foreach (var code in new[] { "ru", "en" })
    {
        Loc.Init(code);
        Check(Capslight.Services.Updates.UpdateService.DisplayVersion("1.0.0-beta.4") == "1.0.0 beta 4",
            "Неверная подпись предварительной версии");
        foreach (var status in Enum.GetNames<ScreenRecorder.CleanupStatus>())
            Check(Loc.T("record.status" + status) != "record.status" + status, $"Нет перевода статуса {status}");
        foreach (var key in new[] { "record.clean", "record.copies", "record.confirmClean", "record.cleaned", "record.cleanFailed",
                     "record.cleanDetails", "settings.motionSong", "settings.motionArtist",
                     "settings.islandMotion", "settings.motionGentle", "settings.motionStandard", "settings.motionQuick",
                     "settings.clearEffect", "settings.clearDissolve", "settings.clearExplosion", "settings.clearPreview",
                     "history.search", "history.searchHint", "history.clearSearch", "history.matches", "history.top",
                     "change.added", "change.changed", "change.improved", "change.performance",
                     "change.fixed", "change.removed", "change.security",
                     "update.history", "update.historyHint", "update.historyCount",
                     "update.translate", "update.translateHint", "update.translated", "update.currentNotes", "update.emptyNotes", "history.undoCount", "clip.searchHint",
                     "settings.followWindowsAnimations", "settings.followWindowsHint",
                     "settings.motionWindows", "settings.motionBattery", "settings.motionGame",
                     "settings.motionPreview", "settings.motionOff", "settings.coverPulse", "settings.playerWheel", "music.level", "music.noSession",
                     "record.separate", "record.retryHint", "record.recover", "record.files", "record.recovered",
                     "record.retryFailed", "record.stopHint", "tools.undo", "tools.notesError", "shot.fileOnly", "record.noAudio",
                     "settings.captureArea", "settings.captureCursor", "settings.captureAll", "settings.captureDefault" })
            Check(Loc.T(key) != key && !string.IsNullOrWhiteSpace(Loc.T(key)), $"Нет перевода {key} ({code})");
    }
}

static async Task CheckUpdateArchive()
{
    const string root = "https://github.com/wasssly/Capslight/releases/download/v1.2.3/";
    const string name = "Capslight-v1.2.3-win-x64.zip";
    var exe = new byte[8192];
    var hash = SHA256.HashData(exe);
    byte[] Pack(params string[] names)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            foreach (var file in names)
            {
                using var output = zip.CreateEntry(file).Open();
                output.Write(exe);
            }
        }
        return buffer.ToArray();
    }

    var data = Pack("Capslight.exe", "script.cmd");
    var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(data));
    UpdateArchive? Parse(string zipHash, int size, string url = root + name) =>
        UpdateCore.ParseReleases(JsonSerializer.Serialize(new[] { new
        {
            tag_name = "v1.2.3",
            assets = new[]
            {
                new { name, size, digest = zipHash, browser_download_url = url },
                new { name = "Capslight.exe", size = exe.Length, digest = Convert.ToHexString(hash), browser_download_url = root + "Capslight.exe" }
            }
        } })).Single().Archive;

    var archive = Parse(digest, data.Length) ?? throw new InvalidOperationException("Не выбран компактный ZIP");
    Check(Parse("", data.Length) == null && Parse(digest, exe.Length) == null &&
          Parse(digest, data.Length, "https://example.org/" + name) == null, "Выбран неподходящий ZIP");

    var folder = Directory.CreateTempSubdirectory("CapslightTests");
    try
    {
        async Task Download(byte[] body, byte[] expected, UpdateArchive? zip, bool valid)
        {
            using var client = new HttpClient(new DownloadHandler(body, zip?.Url ?? new Uri(root + "Capslight.exe")));
            try
            {
                var path = await UpdateCore.DownloadAsync(client, new Uri(root + "Capslight.exe"), expected,
                    folder.FullName, "1.2.3", null, CancellationToken.None, zip);
                Check(valid && File.ReadAllBytes(path).SequenceEqual(exe), "Ошибочно принято обновление");
                File.Delete(path);
            }
            catch (UpdateException ex) when (!valid && ex.Error == UpdateError.Checksum) { }
            Check(!folder.EnumerateFileSystemInfos().Any(), "Лишний файл после загрузки обновления");
        }

        await Download(data, hash, archive, true);
        await Download(exe, hash, null, true);
        await Download(data, new byte[32], archive, false);
        await Download(data, hash, archive with { Hash = new byte[32] }, false);
        foreach (var bad in new[] { Pack("nested/Capslight.exe"), Pack("Capslight.exe", "Capslight.exe") })
            await Download(bad, hash, archive with { Hash = SHA256.HashData(bad) }, false);
    }
    finally
    {
        folder.Delete(true);
    }
}

sealed class DownloadHandler(byte[] body, Uri expected) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri != expected)
            throw new InvalidOperationException("Неверный адрес обновления");
        return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(body) });
    }
}

sealed class TranslationHandler : System.Net.Http.HttpMessageHandler
{
    public int Requests { get; private set; }
    public bool Blocked { get; set; }

    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
        System.Net.Http.HttpRequestMessage request, CancellationToken token)
    {
        Requests++;
        return Task.FromResult(new System.Net.Http.HttpResponseMessage(
            Blocked ? System.Net.HttpStatusCode.TooManyRequests : System.Net.HttpStatusCode.OK)
        {
            Content = new System.Net.Http.StringContent("""[[["New "],["version"]]]""")
        });
    }
}
