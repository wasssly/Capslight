using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Баннер уведомления это обычное окно «Новое уведомление»: его тексты читаются через UI Automation.
/// Пока баннер не показан (режим «Не беспокоить»), читать нечего.
/// </summary>
internal sealed class ToastBannerWatcher : IDisposable
{
    private const string CoreWindowClass = "Windows.UI.Core.CoreWindow";

    private static readonly Regex BannerName = new(
        @"(notification|уведомлен|benachrichtigung|notificaci|notifica|powiadomien|bildirim)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly Action<Toast> _post;
    private readonly AppSettings _settings;
    private readonly object _gate = new();

    private System.Threading.Timer? _timer;
    private bool _busy;
    private string _lastKey = string.Empty;
    private long _lastSeenAt;
    private int _dumps;
    private bool _announced;
    private long _diagUntil;
    private readonly HashSet<string> _seenWindows = new();

    public ToastBannerWatcher(Action<Toast> post, AppSettings settings)
    {
        _post = post;
        _settings = settings;
    }

    /// <summary>Пришло уведомление: ближайшие секунды записываем в журнал окна оболочки (где искать баннер).</summary>
    public void Hint() => _diagUntil = Environment.TickCount64 + 5000;

    public void Start() => _timer = new System.Threading.Timer(_ => Tick(), null, 1500, 400);

    private void Tick()
    {
        lock (_gate)
        {
            if (_busy)
                return;

            _busy = true;
        }

        try
        {
            if (!(_settings.NotifyWindows || _settings.NotifyTelegram || _settings.NotifyDiscord))
                return;

            if (!_announced)
            {
                _announced = true;
                Log.Write("Баннеры уведомлений: читаем всплывающие уведомления Windows через UI Automation");
            }

            if (Environment.TickCount64 < _diagUntil)
                LogShellWindows();

            var banner = FindBanner();
            if (banner == null)
            {
                // Баннер исчез: через секунду такое же сообщение снова считается новым.
                if (_lastKey.Length > 0 && Environment.TickCount64 - _lastSeenAt > 1200)
                    _lastKey = string.Empty;

                return;
            }

            _lastSeenAt = Environment.TickCount64;
            var texts = ReadTexts(banner);

            if (texts.Count == 0)
            {
                if (_dumps++ < 3)
                    Dump(banner);

                return;
            }

            var key = string.Join("\u001f", texts);
            if (key == _lastKey)
                return;

            _lastKey = key;
            Log.Write("Баннер уведомления Windows: " + MessengerToasts.Describe(texts));

            var kind = MessengerToasts.Detect(string.Empty, texts);
            if (!MessengerToasts.Wanted(kind, _settings))
                return;

            var toast = MessengerToasts.Create(string.Empty, texts, null, _settings);
            if (toast != null && !MessengerToasts.IsDuplicate(toast))
                _post(toast);

            // Сообщение уже на острове: системный баннер убираем, в центре уведомлений оно остаётся.
            if (kind != null && _settings.HideWindowsBanners && toast != null)
                Dismiss(banner);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ToastBannerWatcher.Tick");
        }
        finally
        {
            lock (_gate)
                _busy = false;
        }
    }

    private void LogShellWindows()
    {
        try
        {
            var cache = new CacheRequest();
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.ClassNameProperty);
            cache.Add(AutomationElement.ProcessIdProperty);
            cache.TreeScope = TreeScope.Element;

            AutomationElementCollection windows;
            using (cache.Activate())
                windows = AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition);

            foreach (AutomationElement window in windows)
            {
                var className = window.Cached.ClassName;
                if (className != CoreWindowClass && !className.Contains("Notification", StringComparison.OrdinalIgnoreCase)
                    && !className.Contains("Toast", StringComparison.OrdinalIgnoreCase))
                    continue;

                string process;
                try
                {
                    process = Process.GetProcessById(window.Cached.ProcessId).ProcessName;
                }
                catch
                {
                    process = "?";
                }

                var key = $"{className}|{window.Cached.Name}|{process}";
                if (_seenWindows.Count < 40 && _seenWindows.Add(key))
                    Log.Write($"Окно оболочки: класс \"{className}\", название \"{window.Cached.Name}\", процесс {process}");
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ToastBannerWatcher.LogShellWindows");
        }
    }

    // Название окна баннера зависит от языка системы.
    private static AutomationElement? FindBanner()
    {
        var cache = new CacheRequest();
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.TreeScope = TreeScope.Element;

        AutomationElementCollection windows;
        using (cache.Activate())
        {
            windows = AutomationElement.RootElement.FindAll(
                TreeScope.Children,
                new PropertyCondition(AutomationElement.ClassNameProperty, CoreWindowClass));
        }

        foreach (AutomationElement window in windows)
        {
            var name = window.Cached.Name;
            if (!string.IsNullOrWhiteSpace(name) && BannerName.IsMatch(name))
                return window;
        }

        return null;
    }

    private static readonly Regex DismissName = new(
        @"^(dismiss|close|закрыть|отклонить|скрыть|clear|отменить|schließen|cerrar|fermer)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private int _dismissDiagnostics;

    // Кнопка закрытия может быть не видна в дереве доступности: тогда закрываем окно или прячем его.
    private void Dismiss(AutomationElement banner)
    {
        try
        {
            var buttons = banner.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));

            foreach (AutomationElement button in buttons)
            {
                var name = button.Current.Name ?? string.Empty;
                if (DismissName.IsMatch(name.Trim()) && button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
                {
                    ((InvokePattern)pattern).Invoke();
                    Log.Write($"Баннер уведомления убран кнопкой \"{name}\"");
                    return;
                }
            }

            if (banner.TryGetCurrentPattern(WindowPattern.Pattern, out var window))
            {
                ((WindowPattern)window).Close();
                Log.Write("Баннер уведомления закрыт как окно");
                return;
            }

            var handle = new IntPtr(banner.Current.NativeWindowHandle);
            if (handle != IntPtr.Zero)
            {
                ShowWindow(handle, 0);
                Log.Write("Баннер уведомления спрятан (кнопки закрытия не нашли)");
            }

            if (_dismissDiagnostics++ < 3)
            {
                var names = buttons.Cast<AutomationElement>().Select(b => $"\"{b.Current.Name}\" id={b.Current.AutomationId}");
                Log.Write("Кнопки баннера: " + string.Join("; ", names));
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ToastBannerWatcher.Dismiss");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    private static List<string> ReadTexts(AutomationElement banner)
    {
        var result = new List<string>();

        var found = banner.FindAll(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));

        foreach (AutomationElement element in found)
        {
            string name;
            try
            {
                name = element.Current.Name?.Trim() ?? string.Empty;
            }
            catch
            {
                continue; // баннер исчез, пока читали
            }

            if (name.Length > 0 && !result.Contains(name))
                result.Add(name);
        }

        return result;
    }

    private static void Dump(AutomationElement banner)
    {
        try
        {
            var lines = new List<string>();
            foreach (AutomationElement element in banner.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                var info = element.Current;
                lines.Add($"{info.ControlType.ProgrammaticName} id={info.AutomationId}");
                if (lines.Count >= 40)
                    break;
            }

            Log.Write("Баннер уведомления найден, но текстов в нём нет. Содержимое: " + string.Join("; ", lines));
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ToastBannerWatcher.Dump");
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
