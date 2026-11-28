using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Из текстов уведомления Windows собирает карточку для острова: узнаёт Telegram и Discord, отделяет звонки
/// (карточка висит дольше, клик открывает приложение) и подкладывает значок приложения. Работает одинаково для обоих
/// источников: чтения центра уведомлений (нужен пакет) и чтения всплывающих баннеров (без настройки).
/// </summary>
internal static class MessengerToasts
{
    private static readonly Regex CallPattern = new(
        @"(incoming (voice |video )?call|is calling|calling you|started a call|started a video|ringing|" +
        @"звонит|звонок|вызывает|вызов|начал[аи]? (звонок|видеозвонок)|видеозвонок)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex MentionPattern = new(
        @"(@everyone|@here|mentioned you|упомянул[аи]? вас|упоминание)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "now", "сейчас", "dismiss", "close", "закрыть", "settings", "параметры"
    };

    private static readonly Dictionary<string, ImageSource?> Icons = new();
    private static readonly object IconGate = new();

    private static readonly List<(string Kind, string Handler)> Learned = new();

    /// <summary>Для журнала вместо самих текстов уведомления: личная переписка в нём не нужна.</summary>
    public static string Describe(IReadOnlyCollection<string> texts) => $"текстов {texts.Count}, символов {texts.Sum(t => t.Length)}";

    /// <summary>Для журнала: имена параметров адреса запуска без значений (в них идентификаторы).</summary>
    public static string LaunchKeys(string? launch) => string.IsNullOrEmpty(launch)
        ? "нет"
        : string.Join(", ", launch.Split('&').Select(p => p.Split('=')[0]));

    /// <summary>Загружает из настроек опознанные ранее приложения; вызывать до запуска наблюдателей.</summary>
    public static void Init(AppSettings settings)
    {
        lock (Learned)
        {
            Learned.Clear();
            foreach (var entry in settings.MessengerHandlers)
            {
                var parts = entry.Split('|', 2);
                if (parts.Length == 2)
                    Learned.Add((parts[0], parts[1]));
            }
        }
    }

    /// <summary>Опознанные приложения: вид (telegram или discord) и идентификатор из уведомления.</summary>
    public static IReadOnlyList<(string Kind, string Handler)> KnownHandlers
    {
        get
        {
            lock (Learned)
                return Learned.ToList();
        }
    }

    /// <summary>
    /// "telegram", "discord" или null: по названию и текстам, по адресу запуска (у Telegram он содержит peer=,
    /// так опознаются сборки с другим названием) и по приложениям, опознанным раньше.
    /// </summary>
    public static string? Detect(string app, IEnumerable<string> texts, string? launch = null)
    {
        var list = texts.ToList();
        foreach (var text in new[] { app }.Concat(list))
        {
            if (text.Contains("telegram", StringComparison.OrdinalIgnoreCase))
                return "telegram";

            if (text.Contains("discord", StringComparison.OrdinalIgnoreCase))
                return "discord";
        }

        if (launch != null && launch.Contains("peer=", StringComparison.Ordinal))
            return "telegram";

        lock (Learned)
        {
            foreach (var (kind, handler) in Learned)
            {
                if (app.Equals(handler, StringComparison.OrdinalIgnoreCase))
                    return kind;

                // Баннер подписан названием приложения, а оно обычно совпадает с началом идентификатора.
                var token = handler.Split('.', '!', '_', '-')[0];
                if (token.Length >= 4 && list.Any(t => t.Contains(token, StringComparison.OrdinalIgnoreCase)))
                    return kind;
            }
        }

        return null;
    }

    private static void Learn(string kind, string handler, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(handler) || !(handler.Contains('.') || handler.Contains('!')))
            return; // это название для людей, а не идентификатор приложения

        var entry = kind + "|" + handler;
        lock (Learned)
        {
            if (Learned.Any(l => l.Handler.Equals(handler, StringComparison.OrdinalIgnoreCase)))
                return;

            Learned.Add((kind, handler));
        }

        settings.MessengerHandlers.Add(entry);
        settings.Save();
        Log.Write($"Опознано приложение сообщений: {kind}, идентификатор \"{handler}\"");
        BannerSettings.Apply(settings.HideWindowsBanners, settings);
    }

    /// <summary>Нужна ли карточка при текущих настройках (раньше разбора, чтобы не тратить время зря).</summary>
    public static bool Wanted(string? kind, AppSettings settings) => kind switch
    {
        "telegram" => settings.NotifyTelegram,
        "discord" => settings.NotifyDiscord,
        _ => settings.NotifyWindows
    };

    /// <summary>Собирает карточку; null, если показывать нечего или это отключено в настройках.</summary>
    public static Toast? Create(string app, IReadOnlyList<string> texts, ImageSource? logo, AppSettings settings, bool isCall = false, string? launch = null, string? scenario = null)
    {
        var kind = Detect(app, texts, launch);
        if (!Wanted(kind, settings))
            return null;

        if (kind != null)
            Learn(kind, app, settings);

        var body = texts
            .Where(t => !string.IsNullOrWhiteSpace(t) && !Noise.Contains(t.Trim()))
            .Where(t => kind == null || !t.Trim().Equals(app.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(t => kind == null || !IsAppLabel(t, kind))
            .Select(t => t.Trim())
            .ToList();

        var display = kind switch { "telegram" => "Telegram", "discord" => "Discord", _ => app };
        if (kind == "discord")
            LastDiscordAt = Environment.TickCount64;

        var title = body.Count > 0 ? body[0] : display;
        if (string.IsNullOrWhiteSpace(title))
            return null;

        var detail = body.Count > 1 ? string.Join(" ", body.Skip(1)) : (body.Count == 1 && !string.IsNullOrWhiteSpace(display) ? display : null);
        var joined = string.Join(" ", texts);
        // Окно ищем по идентификатору: так находятся и сборки с другим названием.
        var hasId = app.Contains('.') || app.Contains('!');
        var source = kind switch
        {
            "telegram" => hasId ? app : "Telegram",
            "discord" => hasId ? app : "Discord",
            _ => string.IsNullOrWhiteSpace(app) ? null : app
        };
        var cover = logo ?? (kind == null ? null : AppIcon(display));
        var target = LaunchTarget(kind, app, launch);

        if (kind == null)
        {
            // Будильники и напоминания календаря: висят дольше обычного (полминуты), чтобы их не пропустить.
            var id = app.ToLowerInvariant();
            var alarm = scenario is "alarm" or "reminder" || id.Contains("alarms");
            var calendar = id.Contains("calendar") || id.Contains("windowscommunicationsapps") || id.Contains("outlook");
            if (alarm || calendar)
                return new Toast(ToastKind.Warning, alarm ? "Alarm" : "Clock", title, detail, cover, source, 30, target);
        }

        if (isCall || (kind != null && CallPattern.IsMatch(joined)))
        {
            // Звонок: висит дольше обычного, клик открывает приложение (принять звонок снаружи Windows не даёт).
            return new Toast(ToastKind.Good, "Bell", title, Loc.T("notif.call.detail", display), cover, source, 25, target);
        }

        if (kind == "discord" && MentionPattern.IsMatch(joined))
            return new Toast(ToastKind.Warning, "Bell", title, detail, cover, source, 5, target);

        return new Toast(ToastKind.Neutral, "Bell", title, detail, cover, source, kind == null ? 0 : 5, target);
    }

    // Если Windows передала адрес запуска (у Telegram это бывает ссылка на чат), берём его.
    // Иначе адрес самого приложения, а для остальных идентификатор из уведомления.
    private static string? LaunchTarget(string? kind, string app, string? launch)
    {
        if (!string.IsNullOrWhiteSpace(launch)
            && (launch.StartsWith("tg:", StringComparison.OrdinalIgnoreCase)
                || launch.StartsWith("discord:", StringComparison.OrdinalIgnoreCase)))
        {
            return launch;
        }

        var hasId = app.Contains('.') || app.Contains('!');
        return kind switch
        {
            "telegram" => hasId ? app : "tg://",
            "discord" => hasId ? app : "discord://",
            _ => string.IsNullOrWhiteSpace(app) ? null : app
        };
    }

    /// <summary>TickCount последнего уведомления Discord: нужен наблюдателю за значком на панели задач.</summary>
    public static long LastDiscordAt { get; private set; }

    private static readonly Dictionary<string, long> Recent = new();

    /// <summary>
    /// Одно уведомление могут прочитать несколько путей (база, баннер, центр):
    /// повтор в течение шести секунд не показываем.
    /// </summary>
    public static bool IsDuplicate(Toast toast)
    {
        var key = toast.Title + "\u001f" + toast.Detail;
        var now = Environment.TickCount64;

        lock (Recent)
        {
            foreach (var old in Recent.Where(p => now - p.Value > 6000).Select(p => p.Key).ToList())
                Recent.Remove(old);

            if (Recent.ContainsKey(key))
                return true;

            Recent[key] = now;
            return false;
        }
    }

    private static bool IsAppLabel(string text, string kind)
    {
        var t = text.Trim();
        return kind switch
        {
            "telegram" => t.Equals("Telegram", StringComparison.OrdinalIgnoreCase)
                          || t.Equals("Telegram Desktop", StringComparison.OrdinalIgnoreCase),
            "discord" => t.Equals("Discord", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    /// <summary>Значок запущенного приложения (из его exe); запоминается.</summary>
    public static ImageSource? AppIcon(string name)
    {
        lock (IconGate)
        {
            if (Icons.TryGetValue(name, out var cached))
                return cached;
        }

        ImageSource? icon = null;
        try
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(path) && (icon = ShellIcon.Get(path)) != null)
                        break;
                }
                catch
                {
                    // нет доступа к процессу: пробуем следующий
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "MessengerToasts.AppIcon " + name);
        }

        if (icon != null)
        {
            lock (IconGate)
                Icons[name] = icon;
        }

        return icon;
    }
}
