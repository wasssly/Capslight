using Capslight.Core;

namespace Capslight.Menu;

/// <summary>
/// Перечень всех настроек для поиска: название, страница, где настройка лежит, и слова, по которым её тоже ищут
/// (синонимы на русском и английском). Новая настройка на странице должна попасть и сюда, иначе поиск её не найдёт.
/// </summary>
internal static class SettingsIndex
{
    /// <summary>Страница настроек: раздел корня, в котором она стоит, и ключ её названия.</summary>
    private static readonly Dictionary<string, (string GroupKey, string TitleKey)> Pages = new()
    {
        ["look"] = ("settings.island", "settings.look"),
        ["behavior"] = ("settings.island", "settings.behavior"),
        ["home"] = ("settings.island", "settings.homeGroup"),
        ["music"] = ("settings.modules", "settings.sound"),
        ["indicators"] = ("settings.modules", "settings.indicators"),
        ["notifications"] = ("settings.modules", "settings.notifGroup"),
        ["capture"] = ("settings.modules", "settings.capture"),
        ["timers"] = ("settings.modules", "settings.timers"),
        ["clipboard"] = ("settings.modules", "settings.clipGroup"),
        ["shelf"] = ("settings.modules", "settings.shelfGroup"),
        ["general"] = ("settings.system", "settings.general"),
        ["history"] = ("settings.system", "update.history"),
        ["updates"] = ("settings.system", "settings.updates")
    };

    // Ключ названия, страница, дополнительные слова для поиска.
    private static readonly (string TitleKey, string Page, string Words)[] Entries =
    {
        ("settings.size", "look", "масштаб scale"),
        ("settings.extraWidth", "look", "ширина width"),
        ("settings.topMargin", "look", "отступ положение position margin"),
        ("settings.monitor", "look", "экран дисплей display screen"),
        ("settings.mascot", "look", "талисман уши глаза кот лис заяц mascot cat fox bunny eyes ears"),
        ("settings.lookBackground", "look", "фон цвет тема обои обложка чёрный белый background theme color"),
        ("settings.icons", "look", "иконки значки стиль icons style"),

        ("settings.hover", "behavior", "наведение курсор hover"),
        ("settings.hideFullscreen", "behavior", "полный экран игры fullscreen games"),
        ("settings.gameMode", "behavior", "игровой режим игры не беспокоить game mode do not disturb"),
        ("settings.trayIcon", "behavior", "трей область уведомлений tray"),
        ("settings.islandMotion", "behavior", "скорость анимация мягко быстро пружины motion speed gentle quick"),
        ("settings.clearEffect", "behavior", "анимация очистить история взрыв рассыпание эффект clear history animation explosion dissolve"),
        ("settings.followWindowsAnimations", "behavior", "windows виндовс системные анимации движение motion animations"),
        ("settings.reduceMotion", "behavior", "анимация движение animation motion"),
        ("settings.powerSaving", "behavior", "экономия энергии батарея ноутбук battery power saving"),

        ("settings.idleDisplay", "home", "пустой остров свёрнутый время дата idle clock"),
        ("settings.clockFormat", "home", "часы 24 12 формат clock"),
        ("settings.homeStyle", "home", "лента центр минимум вид шапка ribbon centered minimal style"),
        ("settings.homeDate", "home", "дата date"),
        ("settings.homeTools", "home", "быстрые действия плитки tools tiles"),
        ("settings.homeBattery", "home", "батарея заряд battery"),
        ("settings.homeTimer", "home", "быстрый таймер quick timer"),

        ("settings.music", "music", "плеер музыка player"),
        ("settings.localPlayers", "music", "aimp vlc foobar potplayer локальные"),
        ("settings.remainingTime", "music", "остаток время remaining"),
        ("settings.notifyTrack", "music", "смена трека track"),
        ("settings.swipe", "music", "свайп жесты gestures"),
        ("settings.roundCover", "music", "обложка круглая cover"),
        ("settings.musicHide", "music", "пауза скрыть hide pause"),
        ("settings.lyrics", "music", "текст песен lyrics"),
        ("settings.extraLyrics", "music", "источники текстов русские треки deezer kugou lrcmux sources lyrics russian"),
        ("settings.dynamicWidth", "music", "ширина остров строка динамическая width dynamic"),
        ("settings.lyricsOffset", "music", "сдвиг текста offset"),
        ("settings.wordRoll", "music", "каток букв смена строки анимация word roll"),
        ("settings.readAlong", "music", "подсветка слов пилюля read along караоке"),
        ("settings.playerWheel", "music", "громкость плеера колесо микшер player volume wheel"),
        ("settings.coverPulse", "music", "обложка ритм пульс cover beat pulse"),
        ("settings.spectrum", "music", "спектр эквалайзер visualizer"),
        ("settings.musicBackdrop", "music", "фон музыка live background"),
        ("settings.backdropStyle", "music", "фон спектр обложка космос дуотон backdrop album art cosmos duotone"),
        ("settings.spectrumStyle", "music", "полоски точки столбики пики волна кружки bars dots columns peaks wave circles"),

        ("settings.volume", "indicators", "громкость звук колесо volume sound"),
        ("settings.brightness", "indicators", "яркость экран ноутбука shift brightness"),

        ("settings.recorder", "capture", "запись экрана видео ffmpeg recording screen"),
        ("settings.captureArea", "capture", "экран монитор запись скриншот screen monitor capture"),
        ("record.recover", "capture", "вернуть звук видео ffmpeg recover audio wav"),
        ("record.clean", "capture", "удалить очистка исходники запись корзина cleanup recording files"),
        ("settings.recordAudio", "capture", "звук запись видео микрофон sound audio recording"),
        ("settings.openShots", "capture", "скриншоты папка снимки screenshots folder"),
        ("settings.openVideos", "capture", "записи видео папка videos folder"),

        ("settings.notifGroup", "notifications", "уведомления notifications"),
        ("settings.notifyPower", "notifications", "зарядка питание charging power"),
        ("settings.notifyNetwork", "notifications", "сеть wifi network"),
        ("settings.notifyVpn", "notifications", "vpn"),
        ("settings.notifyAudio", "notifications", "наушники устройство звука headphones audio device"),
        ("settings.notifyDownloads", "notifications", "загрузки downloads"),
        ("settings.notifyHotspot", "notifications", "хот-спот точка доступа hotspot"),
        ("settings.historyRemember", "notifications", "история history"),
        ("settings.historyClear", "notifications", "очистить история clear history"),
        ("settings.notifyWindows", "notifications", "windows почта mail"),
        ("settings.notifyTelegram", "notifications", "telegram телеграм"),
        ("settings.notifyDiscord", "notifications", "discord дискорд"),
        ("settings.hideBanners", "notifications", "баннеры системные banners"),

        ("settings.timer", "timers", "таймер timer"),
        ("settings.stopwatch", "timers", "секундомер stopwatch"),
        ("settings.timerSound", "timers", "звук мелодия будильник sound alarm"),
        ("settings.timerSoundStyle", "timers", "мелодия маримба melody"),
        ("settings.timerSoundVolume", "timers", "громкость volume"),
        ("settings.timerEntry", "timers", "ввод цифр клавиатура digits typing"),
        ("settings.timerPresetsReset", "timers", "пресеты сбросить presets reset"),
        ("settings.pomodoro", "timers", "помодоро pomodoro"),
        ("settings.pomoWork", "timers", "работа work focus"),
        ("settings.pomoShort", "timers", "перерыв break"),
        ("settings.pomoLong", "timers", "длинный перерыв long break"),
        ("settings.pomoRounds", "timers", "подходы rounds"),
        ("settings.pomoAuto", "timers", "автоматически дальше auto"),

        ("settings.clipboard", "clipboard", "буфер обмена clipboard"),
        ("settings.clipRetention", "clipboard", "хранить срок retention"),
        ("settings.clipClear", "clipboard", "очистить clear"),

        ("settings.shelf", "shelf", "полка файлы shelf files"),
        ("settings.shelfHours", "shelf", "хранить срок retention"),

        ("update.translate", "general", "перевод переводить журнал изменений changelog translation google release notes"),
        ("settings.language", "general", "язык language english русский"),
        ("settings.exportSettings", "general", "копия бэкап резервная сохранить экспорт настройки файл backup export settings file"),
        ("settings.exportFull", "general", "полная копия экспорт резервная пароль токен full backup export credentials"),
        ("settings.importSettings", "general", "загрузить импорт восстановить import restore"),
        ("settings.openLog", "general", "журнал логи log"),
        ("settings.shortcutDesktop", "general", "ярлык рабочий стол shortcut desktop"),
        ("settings.shortcutStart", "general", "ярлык пуск меню shortcut start menu"),

        ("update.check", "updates", "обновления версия update version"),
        ("update.auto", "updates", "автоматически проверка auto check"),
        ("update.history", "history", "релизы версии история изменений что нового changelog version history releases"),
        ("update.notes", "updates", "что нового изменения changelog release notes"),
        ("update.beta", "updates", "бета предварительные beta pre-release")
    };

    /// <summary>Найденная настройка: что показать в строке, где она лежит и на какую страницу перейти.</summary>
    public sealed record Hit(string Title, string Path, string PageId);

    /// <summary>
    /// Все слова запроса должны встретиться в названии настройки, названии страницы или словах-синонимах.
    /// Совпадение с началом названия идёт выше остальных.
    /// </summary>
    public static IReadOnlyList<Hit> Search(string query, int limit = 12)
    {
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => token.ToLowerInvariant())
            .ToArray();
        if (tokens.Length == 0)
            return Array.Empty<Hit>();

        var hits = new List<(Hit Hit, int Rank)>();
        foreach (var (titleKey, page, words) in Entries)
        {
            var (groupKey, pageKey) = Pages[page];
            var title = Loc.T(titleKey);
            var pageTitle = Loc.T(pageKey);
            var haystack = $"{title} {pageTitle} {words}".ToLowerInvariant();
            if (!tokens.All(token => haystack.Contains(token)))
                continue;

            var rank = title.StartsWith(tokens[0], StringComparison.CurrentCultureIgnoreCase) ? 0
                : title.Contains(tokens[0], StringComparison.CurrentCultureIgnoreCase) ? 1 : 2;
            hits.Add((new Hit(title, $"{Loc.T(groupKey)} › {pageTitle}", page), rank));
        }

        return hits.OrderBy(item => item.Rank).Take(limit).Select(item => item.Hit).ToList();
    }
}
