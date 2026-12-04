using System.Globalization;

namespace Capslight.Core;

/// <summary>Минимальная локализация: английский и русский. Язык выбирается при запуске.</summary>
public static class Loc
{
    private static bool _russian;
    private static string _cultureName = string.Empty;

    private static readonly Dictionary<string, (string En, string Ru)> Strings = new()
    {
        ["menu.autostart"] = ("Start with Windows", "Запускать с Windows"),
        ["menu.settings"] = ("Settings...", "Настройки..."),
        ["menu.openFolder"] = ("Open settings folder", "Открыть папку настроек"),
        ["menu.exit"] = ("Exit", "Выход"),

        ["toast.charging"] = ("Charging", "Зарядка"),
        ["toast.onBattery"] = ("On battery", "От батареи"),
        ["toast.fullyCharged"] = ("Fully charged", "Заряжено"),
        ["toast.batteryLow"] = ("Low battery", "Низкий заряд"),
        ["toast.batteryVeryLow"] = ("Battery very low", "Критический заряд"),
        ["toast.wifi"] = ("Wi-Fi connected", "Wi-Fi подключён"),
        ["toast.ethernet"] = ("Ethernet connected", "Сеть подключена"),
        ["toast.noNetwork"] = ("No connection", "Нет подключения"),
        ["toast.downloadDone"] = ("Saved to Downloads", "Сохранено в «Загрузки»"),
        ["toast.hotspotOn"] = ("Hotspot on", "Точка доступа включена"),
        ["toast.hotspotOff"] = ("Hotspot off", "Точка доступа выключена"),
        ["toast.vpnOn"] = ("VPN connected", "VPN включён"),
        ["toast.vpnOff"] = ("VPN disconnected", "VPN отключён"),
        ["toast.audioOutput"] = ("Audio output", "Вывод звука"),

        ["timer.title"] = ("Timer", "Таймер"),
        ["timer.set"] = ("Set timer", "Установить таймер"),
        ["timer.paused"] = ("Paused", "Пауза"),
        ["timer.timesUp"] = ("Time's up", "Время вышло"),
        ["timer.unitMin"] = ("min", "мин"),
        ["timer.unitSec"] = ("sec", "сек"),
        ["timer.minutes"] = ("{0} min", "{0} мин"),
        ["timer.seconds"] = ("{0} s", "{0} с"),
        ["timer.custom"] = ("Custom...", "Своё время..."),
        ["timer.stop"] = ("Stop timer", "Остановить таймер"),
        ["timer.start"] = ("Start", "Старт"),
        ["timer.snooze"] = ("+5 min", "+5 мин"),

        ["home.customTimer"] = ("Custom timer", "Своё время"),
        ["shelf.hint"] = ("Drop files on the island to keep them here", "Перетащите файлы на остров, чтобы сохранить их здесь"),
        ["shelf.drop"] = ("Drop to add to shelf", "Отпустите, чтобы добавить на полку"),
        ["shelf.added"] = ("Added to shelf", "Добавлено на полку"),

        ["settings.title"] = ("Settings", "Настройки"),
        ["settings.island"] = ("Island", "Остров"),
        ["settings.hideFullscreen"] = ("Hide in fullscreen apps", "Прятать при полном экране"),
        ["settings.hover"] = ("Expand on hover", "Раскрывать при наведении"),
        ["settings.monitor"] = ("Monitor", "Монитор"),
        ["settings.monitorN"] = ("Monitor {0}", "Монитор {0}"),
        ["settings.monitorPrimary"] = ("Monitor {0} (primary)", "Монитор {0} (основной)"),
        ["settings.topMargin"] = ("Top margin", "Отступ сверху"),
        ["settings.language"] = ("Language", "Язык"),
        ["settings.langAuto"] = ("Auto", "Авто"),
        ["settings.modules"] = ("Modules", "Модули"),
        ["settings.music"] = ("Music", "Музыка"),
        ["settings.volume"] = ("Volume", "Громкость"),
        ["settings.timer"] = ("Timer", "Таймер"),
        ["settings.notifications"] = ("Notifications (charger, network, VPN, audio device)", "Уведомления (зарядка, сеть, VPN, аудиоустройство)"),
        ["settings.shelf"] = ("File shelf", "Полка для файлов"),
        ["settings.musicGroup"] = ("Music", "Музыка"),
        ["settings.lyrics"] = ("Synced lyrics (lrclib.net)", "Текст песен (lrclib.net)"),
        ["settings.spectrum"] = ("Live spectrum", "Живой спектр"),
        ["settings.shelfHours"] = ("Keep shelf files for", "Хранить файлы на полке"),
        ["settings.hours"] = ("{0} h", "{0} ч"),
        ["settings.days"] = ("{0} days", "{0} дн."),
        ["settings.icons"] = ("Icon style", "Стиль иконок"),
        ["settings.size"] = ("Island size", "Размер острова"),
        ["settings.extraWidth"] = ("Island width", "Ширина острова"),
        ["settings.idleDisplay"] = ("Collapsed island shows", "Свёрнутый остров показывает"),
        ["settings.idleTime"] = ("Time", "Время"),
        ["settings.idleDate"] = ("Date", "Дату"),
        ["settings.idleBattery"] = ("Battery", "Заряд"),
        ["settings.idleNone"] = ("Nothing", "Ничего"),
        ["settings.clockFormat"] = ("Clock format", "Формат часов"),
        ["settings.clock24"] = ("24 h", "24 ч"),
        ["settings.clock12"] = ("12 h", "12 ч"),
        ["settings.homeGroup"] = ("Main screen", "Главный экран"),
        ["settings.homeDate"] = ("Date", "Дата"),
        ["settings.homeBattery"] = ("Battery", "Заряд батареи"),
        ["settings.homeTimer"] = ("Timer shortcuts", "Быстрый таймер"),
        ["settings.localPlayers"] = ("Local players", "Локальные плееры"),
        ["settings.percent"] = ("{0}%", "{0}%"),
        ["settings.px"] = ("{0} px", "{0} px"),
        ["settings.notifGroup"] = ("Notifications", "Уведомления"),
        ["settings.notifyPower"] = ("Charger and battery", "Зарядка и батарея"),
        ["settings.notifyNetwork"] = ("Network", "Сеть"),
        ["settings.notifyVpn"] = ("VPN", "VPN"),
        ["settings.notifyAudio"] = ("Audio device", "Аудиоустройство"),
        ["settings.notifyDownloads"] = ("Downloaded files", "Скачанные файлы"),
        ["settings.notifyHotspot"] = ("Mobile hotspot", "Мобильный хот-спот"),
        ["settings.homeTools"] = ("Tools panel (quick actions, system, windows, alarms)", "Панель инструментов (быстрые действия, система, окна, будильники)"),
        ["tools.quick"] = ("Quick", "Быстро"),
        ["tools.system"] = ("System", "Система"),
        ["tools.windows"] = ("Windows", "Окна"),
        ["tools.alarms"] = ("Alarms", "Будильники"),
        ["tools.mute"] = ("Mute", "Звук"),
        ["tools.wifi"] = ("Wi-Fi", "Wi-Fi"),
        ["tools.bluetooth"] = ("Bluetooth", "Bluetooth"),
        ["tools.screenshot"] = ("Screenshot", "Снимок"),
        ["tools.nightlight"] = ("Night light", "Ночной свет"),
        ["tools.focus"] = ("Focus", "Фокус"),
        ["tools.lock"] = ("Lock", "Блокировка"),
        ["tools.cpu"] = ("CPU", "Процессор"),
        ["tools.ram"] = ("Memory", "Память"),
        ["tools.disk"] = ("Disk", "Диск"),
        ["tools.net"] = ("Network", "Сеть"),
        ["tools.mbs"] = ("MB/s", "МБ/с"),
        ["tools.kbs"] = ("KB/s", "КБ/с"),
        ["tools.noBt"] = ("Bluetooth: no battery data", "Bluetooth: нет данных о заряде"),
        ["tools.showDesktop"] = ("Show desktop", "Рабочий стол"),
        ["tools.windowHint"] = ("Click to switch, right-click to close", "Клик: перейти, правый клик: закрыть"),
        ["tools.addAlarm"] = ("Add", "Добавить"),
        ["tools.removeAlarm"] = ("Click to remove", "Клик: удалить"),
        ["tools.noAlarms"] = ("No alarms. Calendar and Windows alarm reminders show up on the island by themselves.", "Будильников нет. Напоминания календаря и будильники Windows появляются на острове сами."),
        ["alarm.title"] = ("Alarm", "Будильник"),
        ["discord.unread"] = ("New messages", "Новые сообщения"),
        ["discord.unreadMany"] = ("{0} unread", "Непрочитанных: {0}"),
        ["settings.reduceMotion"] = ("Reduce motion", "Снизить движение"),
        ["settings.musicBackdrop"] = ("Live player background", "Живой фон плеера"),
        ["settings.look"] = ("Appearance", "Внешний вид"),
        ["settings.behavior"] = ("Behavior", "Поведение"),
        ["settings.sound"] = ("Music and sound", "Музыка и звук"),
        ["settings.timers"] = ("Timers", "Таймеры"),
        ["settings.system"] = ("System", "Система"),
        ["settings.on"] = ("On", "Вкл"),
        ["settings.off"] = ("Off", "Выкл"),
        ["settings.grpSizePos"] = ("Size and position", "Размер и положение"),
        ["settings.grpStyle"] = ("Style", "Оформление"),
        ["settings.grpIdle"] = ("Collapsed island", "Свёрнутый остров"),
        ["settings.grpPlayer"] = ("Player", "Плеер"),
        ["settings.grpLyrics"] = ("Lyrics", "Текст песни"),
        ["settings.grpSpectrum"] = ("Spectrum and background", "Спектр и фон"),
        ["settings.grpVolume"] = ("Volume indicator", "Индикатор громкости"),
        ["settings.grpEvents"] = ("System events", "События системы"),
        ["settings.grpApps"] = ("Apps", "Приложения"),
        ["settings.grpTimerSound"] = ("Time's-up sound", "Звук окончания"),
        ["settings.timerSound"] = ("Play a chime when time is up", "Мелодия по окончании времени"),
        ["settings.timerSoundTest"] = ("Play sample", "Проверить звук"),
        ["settings.lookBackground"] = ("Island background", "Фон острова"),
        ["settings.lookBlack"] = ("Black", "Чёрный"),
        ["settings.lookWhite"] = ("White", "Белый"),
        ["settings.lookWallpaper"] = ("Wallpaper", "Обои"),
        ["settings.updates"] = ("Updates", "Обновления"),
        ["update.version"] = ("Version", "Версия"),
        ["update.status"] = ("Status", "Состояние"),
        ["update.check"] = ("Check for updates", "Проверить обновления"),
        ["update.install"] = ("Install {0} and restart", "Установить {0} и перезапустить"),
        ["update.notes"] = ("Release notes", "Что нового"),
        ["update.skip"] = ("Skip this version", "Пропустить эту версию"),
        ["update.auto"] = ("Check automatically", "Проверять автоматически"),
        ["update.beta"] = ("Include pre-releases (beta)", "Предварительные версии (beta)"),
        ["update.idle"] = ("Not checked yet", "Ещё не проверялось"),
        ["update.checking"] = ("Checking...", "Проверка..."),
        ["update.upToDate"] = ("Up to date", "Установлена последняя версия"),
        ["update.available"] = ("{0} is available", "Доступна версия {0}"),
        ["update.downloading"] = ("Downloading {0}%", "Загрузка {0}%"),
        ["update.installing"] = ("Installing...", "Установка..."),
        ["update.toast"] = ("Update available", "Доступно обновление"),
        ["update.err.network"] = ("No connection to GitHub", "Нет связи с GitHub"),
        ["update.err.rate"] = ("GitHub limit reached, try later", "Лимит GitHub, попробуйте позже"),
        ["update.err.noChecksum"] = ("The release has no checksum", "У релиза нет контрольной суммы"),
        ["update.err.checksum"] = ("Checksum mismatch, file discarded", "Контрольная сумма не совпала, файл удалён"),
        ["update.err.access"] = ("No write access to the app folder", "Нет доступа на запись в папку программы"),
        ["update.err.notPublished"] = ("Install works only from the published Capslight.exe", "Установка работает только из опубликованного Capslight.exe"),
        ["update.err.untrusted"] = ("Update address is not trusted", "Адрес обновления не доверенный"),
        ["update.err.unknown"] = ("Update failed, see the log", "Не удалось обновить, подробности в логе"),
        ["settings.openLog"] = ("Open logs folder", "Открыть папку с логами"),
        ["settings.notifyWindows"] = ("Windows notifications", "Уведомления Windows"),
        ["settings.hideBanners"] = ("Hide the Windows popup for these", "Убирать всплывающее окно Windows у таких сообщений"),
        ["settings.notifyTelegram"] = ("Telegram messages", "Сообщения Telegram"),
        ["settings.notifyDiscord"] = ("Discord (calls, mentions)", "Discord (звонки, упоминания)"),
        ["notif.call.detail"] = ("Incoming call, tap to open {0}", "Входящий звонок, нажмите, чтобы открыть {0}"),
        ["notif.win.noIdentity"] = (
            "Without the one-time setup Capslight reads the banners Windows shows: a message appears on the island only while Windows shows its banner (turn off Focus assist and allow banners for Telegram and Discord). To catch everything, run Install-NotificationAccess (see README).",
            "Без разовой настройки Capslight читает баннеры, которые показывает Windows: сообщение появится на острове, только пока Windows показывает свой баннер (выключите «Не беспокоить» и разрешите баннеры для Telegram и Discord). Чтобы ловить всё, запустите Install-NotificationAccess (см. README)."),
        ["notif.win.needsAccess"] = (
            "Allow access in Windows: Settings, Privacy & security, Notifications.",
            "Разрешите доступ в Windows: Параметры, Конфиденциальность и защита, Уведомления."),
        ["notif.win.active"] = ("Windows notifications are shown on the island.", "Уведомления Windows показываются на острове."),
        ["notif.win.error"] = ("Could not start the notification listener; see the log.", "Не удалось запустить чтение уведомлений, подробности в журнале."),
        ["notif.win.setup"] = ("Set up notification access", "Настроить доступ к уведомлениям"),
        ["notif.win.openSettings"] = ("Open Windows notification settings", "Открыть настройки уведомлений Windows"),
        ["stopwatch.title"] = ("Stopwatch", "Секундомер"),
        ["stopwatch.paused"] = ("paused", "пауза"),
        ["pomo.title"] = ("Pomodoro", "Помодоро"),
        ["pomo.work"] = ("Focus {0}/{1}", "Работа {0}/{1}"),
        ["pomo.break"] = ("Break", "Перерыв"),
        ["pomo.longBreak"] = ("Long break", "Длинный перерыв"),
        ["pomo.toastWork"] = ("Time to focus", "Пора работать"),
        ["pomo.toastBreak"] = ("Take a break", "Перерыв"),
        ["pomo.toastLongBreak"] = ("Long break", "Длинный перерыв"),
        ["settings.stopwatch"] = ("Stopwatch", "Секундомер"),
        ["settings.pomodoro"] = ("Pomodoro", "Помодоро"),
        ["settings.pomoGroup"] = ("Pomodoro", "Помодоро"),
        ["settings.pomoWork"] = ("Focus", "Работа"),
        ["settings.pomoShort"] = ("Short break", "Короткий перерыв"),
        ["settings.pomoLong"] = ("Long break", "Длинный перерыв"),
        ["settings.pomoRounds"] = ("Rounds before long break", "Подходов до длинного перерыва"),
        ["settings.pomoAuto"] = ("Start next phase automatically", "Следующая фаза стартует сама"),
        ["clip.title"] = ("Clipboard", "Буфер обмена"),
        ["clip.clear"] = ("Clear", "Очистить"),
        ["clip.empty"] = ("Copy something and it will appear here", "Скопируйте что-нибудь, и оно появится здесь"),
        ["clip.copied"] = ("Copied", "Скопировано"),
        ["clip.image"] = ("Image", "Картинка"),
        ["clip.filesGone"] = ("Files no longer exist", "Файлов больше нет на месте"),
        ["clip.failed"] = ("Could not copy", "Не удалось скопировать"),
        ["clip.now"] = ("now", "сейчас"),
        ["clip.min"] = ("{0} min", "{0} мин"),
        ["clip.hour"] = ("{0} h", "{0} ч"),
        ["clip.day"] = ("{0} d", "{0} д"),
        ["settings.clipboard"] = ("Clipboard history", "История буфера обмена"),
        ["settings.clipGroup"] = ("Clipboard", "Буфер обмена"),
        ["settings.clipRetention"] = ("Keep history", "Хранить историю"),
        ["settings.clipSession"] = ("Until exit", "До выхода"),
        ["settings.clipHour"] = ("1 hour", "1 час"),
        ["settings.clipDay"] = ("1 day", "1 день"),
        ["settings.clipWeek"] = ("1 week", "1 неделю"),
        ["settings.clipForever"] = ("Forever", "Всегда"),
        ["settings.clipClear"] = ("Clear history", "Очистить историю"),
        ["settings.spectrumStyle"] = ("Equalizer style", "Вид эквалайзера"),
        ["settings.styleBars"] = ("Bars", "Полоски"),
        ["settings.styleDots"] = ("Dots", "Точки"),
        ["settings.lyricsOffset"] = ("Lyrics shift (+ earlier, - later)", "Сдвиг текста песен (+ раньше, − позже)"),
        ["settings.secondsShort"] = ("s", "с"),
        ["settings.musicHide"] = ("Hide music after pause", "Убирать музыку после паузы"),
        ["settings.seconds"] = ("{0} s", "{0} с"),
        ["settings.remainingTime"] = ("Time left instead of length", "Остаток времени вместо длительности"),
        ["settings.notifyTrack"] = ("Card on track change", "Карточка при смене трека"),
        ["settings.swipe"] = ("Swipe gestures (track, collapse)", "Свайпы (трек, свернуть)"),
        ["settings.shelfGroup"] = ("File shelf", "Полка для файлов"),
    };

    /// <summary>Язык сменился: подписанные виды обновляют свои тексты.</summary>
    public static event Action? Changed;

    /// <summary>Культура для дат и времени: следует выбранному языку.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.CurrentCulture;

    /// <param name="language">auto, en или ru.</param>
    public static void Init(string? language)
    {
        var russian = language?.ToLowerInvariant() switch
        {
            "ru" => true,
            "en" => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru"
        };

        Culture = language?.ToLowerInvariant() switch
        {
            "ru" => new CultureInfo("ru-RU"),
            "en" => new CultureInfo("en-US"),
            _ => CultureInfo.CurrentCulture
        };

        var changed = russian != _russian || Culture.Name != _cultureName;
        _russian = russian;
        _cultureName = Culture.Name;

        if (changed)
            Changed?.Invoke();
    }

    public static string T(string key, params object[] args)
    {
        if (!Strings.TryGetValue(key, out var pair))
            return key; // лучше показать ключ, чем упасть

        var text = _russian ? pair.Ru : pair.En;
        return args.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, args);
    }
}
