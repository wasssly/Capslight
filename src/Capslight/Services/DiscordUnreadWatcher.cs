using System.Text.RegularExpressions;
using System.Windows.Automation;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// В режиме «Не беспокоить» Discord не создаёт уведомлений, но значок на панели задач показывает непрочитанное.
/// Подпись такой кнопки зависит от версии Windows, поэтому все подписи пишутся в журнал.
/// </summary>
internal sealed class DiscordUnreadWatcher : IDisposable
{
    private static readonly Regex Number = new(
        @"(\d+)\s*\+?\s*(unread|new|notification|непрочит|нов|уведомл|сообщ)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Word = new(@"unread|непрочит", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly Action<Toast> _post;
    private readonly AppSettings _settings;
    private readonly HashSet<string> _logged = new();
    private System.Threading.Timer? _timer;
    private bool _busy;
    private bool _primed;
    private int _count;
    private long _pendingAt;
    private int _pendingCount;

    public DiscordUnreadWatcher(Action<Toast> post, AppSettings settings)
    {
        _post = post;
        _settings = settings;
    }

    public void Start() => _timer = new System.Threading.Timer(_ => Tick(), null, 4000, 2000);

    private void Tick()
    {
        if (_busy || !_settings.NotifyDiscord)
            return;

        _busy = true;
        try
        {
            var names = ReadButtonNames();
            foreach (var name in names)
            {
                if (_logged.Count < 30 && _logged.Add(name))
                    Log.Write($"Кнопка Discord на панели задач: \"{name}\"");
            }

            var count = names.Select(Unread).DefaultIfEmpty(0).Max();
            if (!_primed)
            {
                _primed = true;
                _count = count;
                return;
            }

            if (count > _count)
            {
                _pendingAt = Environment.TickCount64;
                _pendingCount = count;
            }

            _count = count;

            // Если Discord сам прислал уведомление (статус «В сети»), отдельная карточка не нужна: ждём пару секунд.
            if (_pendingAt != 0 && Environment.TickCount64 - _pendingAt > 2500)
            {
                var pending = _pendingCount;
                _pendingAt = 0;

                if (Environment.TickCount64 - MessengerToasts.LastDiscordAt > 10000)
                {
                    var text = pending > 1 ? Loc.T("discord.unreadMany", pending) : Loc.T("discord.unread");
                    _post(new Toast(ToastKind.Neutral, "Bell", "Discord", text, MessengerToasts.AppIcon("Discord"), "Discord", 5, "discord://"));
                    Log.Write($"Discord: непрочитанное по значку на панели задач ({pending})");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "DiscordUnreadWatcher.Tick");
        }
        finally
        {
            _busy = false;
        }
    }

    private static int Unread(string name)
    {
        var match = Number.Match(name);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var number))
            return number;

        return Word.IsMatch(name) ? 1 : 0;
    }

    private static List<string> ReadButtonNames()
    {
        var result = new List<string>();
        var taskbar = AutomationElement.RootElement.FindFirst(
            TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "Shell_TrayWnd"));

        if (taskbar == null)
            return result;

        var buttons = taskbar.FindAll(
            TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));

        foreach (AutomationElement button in buttons)
        {
            var name = button.Current.Name ?? string.Empty;
            if (name.Contains("discord", StringComparison.OrdinalIgnoreCase))
                result.Add(name);
        }

        return result;
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
