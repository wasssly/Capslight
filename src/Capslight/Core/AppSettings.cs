using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;

namespace Capslight.Core;

/// <summary>Настройки в %APPDATA%\Capslight\settings.json. Файл создаётся при первом сохранении.</summary>
public sealed class AppSettings
{

    /// <summary>Отступ острова от верхнего края экрана, DIP.</summary>
    public double TopMargin { get; set; } = 8;

    public bool HideWhenFullscreen { get; set; } = true;

    /// <summary>
    /// Игровой режим: в полноэкранных приложениях нет уведомлений на острове (они остаются в истории),
    /// спектра и лишних анимаций.
    /// </summary>
    public bool GameMode { get; set; } = true;

    /// <summary>Свёрнутый остров с текстом песни подстраивает ширину под текущую строку (иначе одна ширина на трек).</summary>
    public bool DynamicLyricWidth { get; set; } = true;

    /// <summary>
    /// Дополнительные источники текстов (Deezer, Kugou, LRCMUX), если в LRCLIB текста нет: для русских треков.
    /// Название и исполнитель трека уходят на серверы этих источников.
    /// </summary>
    public bool ExtraLyricSources { get; set; } = true;

    /// <summary>Порядок плиток быстрых действий (их коды); пусто: порядок по умолчанию. Меняется перетаскиванием.</summary>
    public List<string> QuickTileOrder { get; set; } = new();

    /// <summary>Ярлыки на рабочий стол и в «Пуск» уже предлагали при первом запуске (спрашиваем один раз).</summary>
    public bool ShortcutsOffered { get; set; }

    /// <summary>Индикатор записи экрана на острове (запись идёт через ffmpeg, см. ScreenRecorder).</summary>
    public bool RecorderEnabled { get; set; } = true;

    /// <summary>В записи экрана есть звук системы (loopback); склеивается с видео после остановки.</summary>
    public bool RecordAudio { get; set; } = true;
    public string CaptureArea { get; set; } = "Default";

    /// <summary>Значок в трее: клик раскрывает остров, в меню скрыть остров, настройки, автозапуск и выход.</summary>
    public bool TrayIcon { get; set; } = true;

    public bool ExpandOnHover { get; set; }

    /// <summary>Номер монитора: 0 — основной, дальше по порядку Windows.</summary>
    public int MonitorIndex { get; set; }

    /// <summary>auto, en или ru.</summary>
    public string Language { get; set; } = "auto";

    /// <summary>Размер острова в процентах (70–120): масштабирует весь остров.</summary>
    public int IslandScalePercent { get; set; } = 100;

    /// <summary>Сколько пикселей добавить к ширине свёрнутого острова (0–60).</summary>
    public int CompactExtraWidth { get; set; }

    /// <summary>Что показывает пустой свёрнутый остров: Time, Date, Battery или None.</summary>
    public string IdleDisplay { get; set; } = "Time";

    /// <summary>Формат часов: Auto (по системе), 24 или 12.</summary>
    public string ClockFormat { get; set; } = "Auto";

    public bool HomeShowDate { get; set; } = true;

    /// <summary>Панель на главном экране: быстрые действия, состояние системы, окна, будильники.</summary>
    public bool HomeShowTools { get; set; } = true;

    /// <summary>Вид вкладки «Микшер»: false список строк, true вертикальные ползунки.</summary>
    public bool MixerVertical { get; set; }

    /// <summary>Будильники острова: времена «ЧЧ:мм», срабатывают каждый день.</summary>
    public List<string> Alarms { get; set; } = new();
    public bool HomeShowBattery { get; set; } = true;
    public bool HomeShowTimer { get; set; } = true;

    /// <summary>Шапка главного экрана: Ribbon (лента), Centered (по центру) или Minimal.</summary>
    public string HomeStyle { get; set; } = "Ribbon";

    /// <summary>Стиль иконок: Duotone, Outline, Bold, Fill или Thin (наборы Phosphor, как в Lumisense).</summary>
    public string IconPack { get; set; } = "Duotone";

    public bool MusicEnabled { get; set; } = true;
    public bool VolumeEnabled { get; set; } = true;

    /// <summary>Индикатор яркости экрана ноутбука; на компьютере без встроенного экрана ничего не показывает.</summary>
    public bool BrightnessEnabled { get; set; } = true;
    public bool TimerEnabled { get; set; } = true;
    public bool NotificationsEnabled { get; set; } = true;
    public bool ShelfEnabled { get; set; } = true;

    /// <summary>Искать синхронный текст на lrclib.net (название и исполнитель уходят в интернет).</summary>
    public bool LyricsEnabled { get; set; } = true;

    public bool SpectrumEnabled { get; set; } = true;

    /// <summary>Показывать музыку локальных плееров без медиасессии (foobar2000, AIMP и т. п.).</summary>
    public bool LocalPlayersEnabled { get; set; } = true;

    /// <summary>Имена процессов локальных плееров (без .exe), за которыми следит остров.</summary>
    public string[] LocalPlayerProcesses { get; set; } =
    {
        "foobar2000", "AIMP", "MusicBee", "vlc", "PotPlayerMini64", "PotPlayerMini", "PotPlayer64",
        "Winamp", "mpc-hc64", "mpc-hc", "mpc-be64", "mpc-be", "wmplayer", "mpv", "Clementine", "Strawberry",
        "dopamine", "Dopamine", "Lollypop", "Audacious", "MediaMonkey", "JRiver Media Center 31"
    };

    /// <summary>Пресеты окна выбора времени таймера (свои сохраняются, правый клик удаляет).</summary>
    public List<TimerPreset> TimerPresets { get; set; } = TimerPreset.Defaults();

    /// <summary>Как набираются цифры времени таймера: false справа налево (как на микроволновке), true слева направо.</summary>
    public bool TimerEntryFromLeft { get; set; }

    /// <summary>Мелодия, когда таймер дошёл до нуля, сменилась фаза помодоро или сработал будильник.</summary>
    public bool TimerSoundEnabled { get; set; } = true;

    /// <summary>Мелодия окончания: Marimba, Soft, Drops или Vibraphone.</summary>
    public string TimerSoundStyle { get; set; } = "Marimba";

    /// <summary>Громкость мелодии окончания, 10..100 %.</summary>
    public int TimerSoundVolume { get; set; } = 100;

    /// <summary>Запоминать показанные уведомления и листать их на главном экране.</summary>
    public bool NotificationHistoryEnabled { get; set; } = true;

    /// <summary>
    /// Фон острова: Black (как у iPhone), White (белый остров с тёмным текстом), Wallpaper (цвет обоев)
    /// или Cover (цвет обложки трека, без музыки остров чёрный).
    /// </summary>
    public string IslandLook { get; set; } = nameof(Capslight.Core.IslandLook.Black);

    /// <summary>Снизить движение: остров меняет состояние сразу, без пружин, размытия и перелётов.</summary>
    public bool ReduceMotion { get; set; }
    public bool FollowWindowsAnimations { get; set; } = true;

    public string IslandMotion { get; set; } = "Standard";
    public bool ExplodeOnClear { get; set; }

    /// <summary>Экономия энергии: на батарее остров двигается так же, как при «Снизить движение».</summary>
    public bool PowerSaving { get; set; }

    /// <summary>Талисман над островом. Значение None отключает его.</summary>
    public string Mascot { get; set; } = "None";

    public bool PlayerWheelVolume { get; set; }
    public bool CoverPulse { get; set; }

    /// <summary>Фон раскрытого плеера работает при включённом «Живом спектре».</summary>
    public bool MusicBackdrop { get; set; } = true;

    public string MusicBackdropStyle { get; set; } = "Cover";

    /// <summary>Обложка трека круглая (в раскрытом плеере, в компактном виде и в пузыре).</summary>
    public bool RoundCover { get; set; }

    /// <summary>Проверять обновления на GitHub при запуске и раз в 12 часов.</summary>
    public bool UpdateAutoCheck { get; set; } = true;

    public bool ChangelogAutoTranslate { get; set; }

    /// <summary>Предлагать и предварительные версии (beta). Если уже запущена предварительная, они предлагаются всегда.</summary>
    public bool UpdateIncludePreReleases { get; set; }

    /// <summary>Версия, о которой не напоминать (ручная проверка всё равно её покажет).</summary>
    public string? SkippedUpdateVersion { get; set; }

    public bool NotifyPower { get; set; } = true;
    public bool NotifyNetwork { get; set; } = true;
    public bool NotifyVpn { get; set; } = true;
    public bool NotifyDownloads { get; set; } = true;
    public bool NotifyHotspot { get; set; } = true;

    public bool NotifyWindows { get; set; } = true;

    public bool NotifyTelegram { get; set; } = true;

    /// <summary>Убирать системный баннер Windows у сообщений Telegram и Discord, показанных на острове.</summary>
    public bool HideWindowsBanners { get; set; } = true;

    /// <summary>
    /// Приложения, опознанные как Telegram или Discord («вид|идентификатор»): нужны, чтобы убирать баннеры
    /// и у сборок с другим названием (например, «exDesktop.exDesktop»), и сразу после запуска.
    /// </summary>
    public List<string> MessengerHandlers { get; set; } = new();
    public bool NotifyDiscord { get; set; } = true;
    public bool NotifyAudioDevice { get; set; } = true;

    /// <summary>Вид эквалайзера музыки: Bars (полоски) или Dots (столбики из точек).</summary>
    public string SpectrumStyle { get; set; } = "Bars";

    /// <summary>Через сколько секунд после паузы остров убирает музыку (раньше было 30).</summary>
    public int MusicHideAfterPauseSeconds { get; set; } = 6;

    public int VlcPort { get; set; } = 8080;

    /// <summary>Приложение YouTube Music (th-ch): брать трек из его локального API (плагин «API Server»).</summary>
    public bool YoutubeMusicApiEnabled { get; set; } = true;

    public int YoutubeMusicPort { get; set; } = 26538;

    /// <summary>Ключ доступа к API YouTube Music: остров получает его сам, когда приложение разрешает доступ.</summary>
    public string YoutubeMusicToken { get; set; } = string.Empty;

    /// <summary>Сдвиг текста песни, мс: плюс показывает строки раньше (Bluetooth отстаёт от звука).</summary>
    public int LyricsOffsetMs { get; set; }

    /// <summary>Строка в раскрытом плеере читается по словам: за словом едет пилюля, как «Read along» в Lumisense.</summary>
    public bool LyricsReadAlong { get; set; } = true;

    /// <summary>В свёрнутом острове строка меняется «катком»: буквы старой по очереди уезжают вверх, новой выезжают снизу.</summary>
    public bool LyricsWordRoll { get; set; } = true;

    /// <summary>В раскрытом плеере открыта колода синхронного текста (кнопка рядом с управлением).</summary>
    public bool LyricsPanelOpen { get; set; }

    /// <summary>Пароль веб-интерфейса VLC; без него VLC не принимает запросы, и перемотка выключена.</summary>
    public string VlcPassword { get; set; } = string.Empty;

    public int MpcPort { get; set; } = 13579;

    /// <summary>Порт плагина beefweb для foobar2000.</summary>
    public int FoobarPort { get; set; } = 8880;

    /// <summary>Имя канала mpv (--input-ipc-server=\\.\pipe\имя).</summary>
    public string MpvPipeName { get; set; } = "mpv";

    /// <summary>
    /// Дополнительные папки с музыкой для поиска файла локального плеера (кроме «Музыки» пользователя).
    /// Нужны, только если плеер не держит файл открытым и трек не найден иначе.
    /// </summary>
    public List<string> LocalMusicFolders { get; set; } = new();

    /// <summary>Справа от полосы: остаток времени (с минусом) или полная длительность; переключается щелчком.</summary>
    public bool ShowRemainingTime { get; set; } = true;

    public bool ClipboardEnabled { get; set; } = true;

    public bool StopwatchEnabled { get; set; } = true;
    public bool PomodoroEnabled { get; set; } = true;
    public int PomodoroWorkMinutes { get; set; } = 25;
    public int PomodoroShortBreakMinutes { get; set; } = 5;
    public int PomodoroLongBreakMinutes { get; set; } = 15;

    /// <summary>Сколько подходов работы до длинного перерыва.</summary>
    public int PomodoroRounds { get; set; } = 4;

    /// <summary>Следующая фаза стартует сама; иначе ждёт нажатия.</summary>
    public bool PomodoroAutoNext { get; set; } = true;

    /// <summary>Как долго хранить историю: Session (до выхода, на диск не пишется), Hour, Day, Week, Forever.</summary>
    public string ClipboardRetention { get; set; } = "Session";

    /// <summary>Короткая карточка с обложкой при смене трека, пока остров не раскрыт.</summary>
    public bool NotifyTrackChange { get; set; } = true;

    /// <summary>Свайп по острову: влево и вправо — предыдущий и следующий трек, вверх — свернуть.</summary>
    public bool SwipeGestures { get; set; } = true;

    public int ShelfRetentionHours { get; set; } = 24;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string SettingsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Capslight");

    private static string FilePath => Path.Combine(SettingsDirectory, "settings.json");

    private static bool IsSettings(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return false;

        // Старые копии могут содержать лишь часть параметров, а новые — незнакомые ключи.
        var recognized = root.TryGetProperty(nameof(VlcPassword) + ProtectedSuffix, out _) ||
                         root.TryGetProperty(nameof(YoutubeMusicToken) + ProtectedSuffix, out _);
        foreach (var field in root.EnumerateObject())
        {
            if (typeof(AppSettings).GetProperty(field.Name)?.CanWrite != true)
                continue;
            if (field.Value.ValueKind == JsonValueKind.Null && field.Name != nameof(SkippedUpdateVersion))
                return false;
            if (field.Value.ValueKind == JsonValueKind.Array &&
                field.Value.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Null))
                return false;
            recognized |= field.Value.ValueKind != JsonValueKind.Null;
        }
        return recognized;
    }

    public static AppSettings Load() => Load(FilePath, Log.Write);

    internal static AppSettings Load(string path, Action<Exception, string>? report = null)
    {
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            if (!File.Exists(candidate))
                continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(candidate));
                var root = document.RootElement;
                if (!IsSettings(root) || root.Deserialize<AppSettings>() is not { } settings)
                    throw new JsonException();
                settings.ReadConnections(root);
                try
                {
                    if (candidate != path || HasPlainConnections(root))
                        JsonStore.Write(path, settings.LocalJson(root));
                    MigrateBackup(path + ".bak");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
                {
                    report?.Invoke(ex, "AppSettings.Migrate");
                }
                return settings;
            }
            catch (JsonException ex)
            {
                report?.Invoke(ex, "AppSettings.Load");
                try { File.Move(candidate, candidate + ".corrupt-" + Guid.NewGuid().ToString("N")); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    report?.Invoke(error, "AppSettings.Preserve");
                    return new AppSettings();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                report?.Invoke(ex, "AppSettings.Load");
                return new AppSettings();
            }
        }

        var defaults = new AppSettings();
        try { defaults.WriteSettings(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report?.Invoke(ex, "AppSettings.Create");
        }
        return defaults;
    }

    /// <summary>Копия текущих настроек в файл по выбору пользователя (резервная копия на случай переустановки).</summary>
    public void Export(string path, bool includeCredentials)
    {
        var backup = JsonSerializer.SerializeToNode(this)!.AsObject();
        if (!includeCredentials)
        {
            backup.Remove(nameof(YoutubeMusicToken));
            backup.Remove(nameof(VlcPassword));
        }
        JsonStore.Write(path, backup.ToJsonString(JsonOptions));
    }

    /// <summary>
    /// Принять файл настроек: проверить, что это настройки Capslight, и записать на место текущих.
    /// Объект в памяти не меняется, поэтому после импорта программу нужно перезапустить.
    /// </summary>
    public bool TryImport(string path) =>
        TryImport(path, FilePath, ex => Log.Write($"AppSettings.TryImport: {ex.GetType().Name}, 0x{ex.HResult:X8}"));

    internal bool TryImport(string path, string destination, Action<Exception>? reportError = null)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (!IsSettings(root) || root.Deserialize<AppSettings>() is not { } imported)
                return false;

            imported.ReadConnections(root);
            if (imported._unreadable.Count > 0)
                return false;
            // Отсутствующий ключ сохраняет местное подключение, пустая строка в полной копии его сбрасывает.
            if (!root.TryGetProperty(nameof(YoutubeMusicToken), out _) && !root.TryGetProperty(nameof(YoutubeMusicToken) + ProtectedSuffix, out _))
            {
                imported.YoutubeMusicToken = YoutubeMusicToken;
                if (_unreadable.TryGetValue(nameof(YoutubeMusicToken), out var token))
                    imported._unreadable[nameof(YoutubeMusicToken)] = token;
            }
            if (!root.TryGetProperty(nameof(VlcPassword), out _) && !root.TryGetProperty(nameof(VlcPassword) + ProtectedSuffix, out _))
            {
                imported.VlcPassword = VlcPassword;
                if (_unreadable.TryGetValue(nameof(VlcPassword), out var password))
                    imported._unreadable[nameof(VlcPassword)] = password;
            }

            imported.WriteSettings(destination);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or CryptographicException)
        {
            reportError?.Invoke(ex);
            return false;
        }
    }

    private const string ProtectedSuffix = "Protected";
    private readonly Dictionary<string, string> _unreadable = new();

    private static bool HasPlainConnections(JsonElement root) =>
        root.TryGetProperty(nameof(VlcPassword), out _) || root.TryGetProperty(nameof(YoutubeMusicToken), out _);

    private static void MigrateBackup(string path)
    {
        if (!File.Exists(path))
            return;

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (!IsSettings(root) || !HasPlainConnections(root) || root.Deserialize<AppSettings>() is not { } backup)
            return;

        backup.ReadConnections(root);
        JsonStore.Write(path, backup.LocalJson(root));
    }

    private void ReadConnections(JsonElement root)
    {
        VlcPassword = Read(nameof(VlcPassword), VlcPassword);
        YoutubeMusicToken = Read(nameof(YoutubeMusicToken), YoutubeMusicToken);

        string Read(string key, string fallback)
        {
            if (root.TryGetProperty(key, out _) || !root.TryGetProperty(key + ProtectedSuffix, out var value))
                return fallback;
            if (value.ValueKind != JsonValueKind.String)
                throw new JsonException();
            var data = value.GetString()!;
            if (data.Length == 0)
                return string.Empty;
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(data),
                    null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                // Чужой профиль Windows не может расшифровать копию. Сохраняем исходные данные до замены.
                _unreadable[key] = data;
                Log.Write($"AppSettings.ReadConnections: {ex.GetType().Name}");
                return string.Empty;
            }
        }
    }

    private string LocalJson(JsonElement? original = null)
    {
        var node = original is { } root ? JsonObject.Create(root)! : JsonSerializer.SerializeToNode(this)!.AsObject();
        Protect(nameof(VlcPassword), VlcPassword);
        Protect(nameof(YoutubeMusicToken), YoutubeMusicToken);
        return node.ToJsonString(JsonOptions);

        void Protect(string key, string value)
        {
            node.Remove(key);
            var data = _unreadable.GetValueOrDefault(key, "");
            if (value.Length > 0)
            {
                data = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value),
                    null, DataProtectionScope.CurrentUser));
                _unreadable.Remove(key);
            }
            node[key + ProtectedSuffix] = data;
        }
    }

    private void WriteSettings(string destination) =>
        JsonStore.Write(destination, LocalJson(), backup: true);

    public void Save()
    {
        try
        {
            WriteSettings(FilePath);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AppSettings.Save");
        }
    }
}
