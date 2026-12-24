using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Threading;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>Одна запись истории уведомлений. Картинка (аватар, значок приложения) хранится только до перезапуска.</summary>
public sealed class NotificationEntry
{
    public DateTime Time { get; set; }
    public ToastKind Kind { get; set; }
    public string Icon { get; set; } = "Bell";
    public string Title { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public string? Source { get; set; }
    public string? Launch { get; set; }

    [JsonIgnore]
    public ImageSource? Cover { get; set; }

    internal bool Matches(string query) =>
        query.Length == 0 ||
        Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
        Detail?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
        Source?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>
/// История уведомлений острова: всё, что показал остров (события системы, мессенджеры, будильники, загрузки), хранится
/// и листается на главном экране. Последние 200 записей сохраняются в файле и переживают перезапуск.
/// Мелкие подтверждения вроде «Скопировано» и смены трека в историю не попадают (Toast.Remember = false).
/// </summary>
public static class NotificationHistory
{
    private const int MaxEntries = 200;

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Capslight", "notifications.json");

    private static AppSettings? _settings;
    private static DispatcherTimer? _saveTimer;

    /// <summary>Записи от новых к старым. Меняется только в UI-потоке.</summary>
    public static ObservableCollection<NotificationEntry> Entries { get; } = new();

    public static void Start(AppSettings settings)
    {
        _settings = settings;
        Load();
    }

    public static void Add(Toast toast)
    {
        if (!toast.Remember || _settings?.NotificationHistoryEnabled == false)
            return;

        var title = toast.Title?.Trim();
        if (string.IsNullOrEmpty(title))
            return;

        var now = DateTime.Now;

        // Повтор того же уведомления за три секунды (событие сети, мигающий значок) записывать не нужно.
        if (Entries.Count > 0)
        {
            var last = Entries[0];
            if (last.Title == title && last.Detail == toast.Detail && last.Source == toast.Source
                && (now - last.Time).TotalSeconds < 3)
            {
                return;
            }
        }

        Entries.Insert(0, new NotificationEntry
        {
            Time = now,
            Kind = toast.Kind,
            Icon = string.IsNullOrEmpty(toast.Icon) ? "Bell" : toast.Icon,
            Title = title,
            Detail = toast.Detail,
            Source = toast.Source,
            Launch = toast.Launch,
            Cover = toast.Cover
        });

        while (Entries.Count > MaxEntries)
            Entries.RemoveAt(Entries.Count - 1);

        ScheduleSave();
    }

    internal static Action? Remove(NotificationEntry entry)
    {
        var index = Entries.IndexOf(entry);
        if (index < 0)
            return null;
        var next = Entries.ElementAtOrDefault(index + 1);
        Entries.RemoveAt(index);
        ScheduleSave();
        return () => Restore(entry, next);
    }

    private static void Restore(NotificationEntry entry, NotificationEntry? next)
    {
        if (_settings?.NotificationHistoryEnabled == false || Entries.Contains(entry))
            return;

        // Время у соседних записей может совпадать, а за шесть секунд сверху могут прийти новые.
        var index = next == null ? -1 : Entries.IndexOf(next);
        Entries.Insert(index < 0 ? Entries.Count : index, entry);
        if (Entries.Count > MaxEntries)
            Entries.RemoveAt(Entries.Count - 1);
        ScheduleSave();
    }

    internal static Action ClearWithUndo()
    {
        var removed = Entries.ToArray();
        Clear();
        return () =>
        {
            if (_settings?.NotificationHistoryEnabled == false)
                return;

            foreach (var entry in removed.Take(MaxEntries - Entries.Count))
                Entries.Add(entry);
            ScheduleSave();
        };
    }

    public static void Clear()
    {
        Entries.Clear();
        ScheduleSave();
    }

    /// <summary>Подпись времени: сегодня «14:32», вчера «Вчера 22:10», раньше «12 нояб., 09:00».</summary>
    public static string TimeText(DateTime time)
    {
        var today = DateTime.Today;
        var clock = time.ToString("t", System.Globalization.CultureInfo.CurrentCulture);

        if (time.Date == today)
            return clock;

        if (time.Date == today.AddDays(-1))
            return Loc.T("history.yesterday") + " " + clock;

        return time.ToString("d MMM", System.Globalization.CultureInfo.CurrentCulture) + ", " + clock;
    }

    private static void Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return;

            var saved = JsonSerializer.Deserialize<List<NotificationEntry>>(File.ReadAllText(FilePath));
            if (saved == null)
                return;

            Entries.Clear();
            foreach (var entry in saved.Take(MaxEntries))
                Entries.Add(entry);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "NotificationHistory.Load");
        }
    }

    // Сохраняем не на каждое уведомление, а через две секунды после последнего.
    private static void ScheduleSave()
    {
        _saveTimer ??= CreateTimer();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private static DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Save();
        };
        return timer;
    }

    private static void Save() => Save(FilePath, Entries);

    internal static void Save(string path, IEnumerable<NotificationEntry> entries) =>
        JsonStore.Enqueue(path, entries.ToList(), "NotificationHistory.Save");

    internal static void Flush()
    {
        if (_saveTimer?.IsEnabled != true)
            return;
        _saveTimer.Stop();
        Save();
    }
}
