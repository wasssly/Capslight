using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Будильники острова: времена «ЧЧ:мм» из настроек, срабатывают каждый день, пока их не удалят.
/// Сигнал: карточка на полминуты. Работают, пока запущен Capslight.
/// </summary>
internal sealed class AlarmService : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Action<Toast> _post;
    private readonly Dictionary<string, DateTime> _fired = new();
    private System.Threading.Timer? _timer;

    public AlarmService(AppSettings settings, Action<Toast> post)
    {
        _settings = settings;
        _post = post;
    }

    public void Start() => _timer = new System.Threading.Timer(_ => Tick(), null, 5000, 15000);

    private void Tick()
    {
        try
        {
            var now = DateTime.Now;
            var current = now.ToString("HH:mm");

            string[] alarms;
            lock (_settings.Alarms)
                alarms = _settings.Alarms.ToArray();

            foreach (var alarm in alarms)
            {
                if (alarm != current || (_fired.TryGetValue(alarm, out var last) && last.Date == now.Date && last.ToString("HH:mm") == current))
                    continue;

                _fired[alarm] = now;
                Log.Write($"Будильник сработал: {alarm}");
                TimerSound.Play(TimerSound.Kind.Alarm);
                _post(new Toast(ToastKind.Warning, "Alarm", Loc.T("alarm.title"), alarm, Seconds: 30));
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AlarmService.Tick");
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
