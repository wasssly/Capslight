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
    private DateTime _previous = DateTime.Now;
    private int _checking;
    private System.Threading.Timer? _timer;

    public AlarmService(AppSettings settings, Action<Toast> post)
    {
        _settings = settings;
        _post = post;
    }

    public void Start() => _timer = new System.Threading.Timer(_ => Tick(), null, 5000, 15000);

    private void Tick()
    {
        if (Interlocked.Exchange(ref _checking, 1) != 0)
            return;
        try
        {
            var now = DateTime.Now;
            var previous = _previous;
            _previous = now;

            string[] alarms;
            lock (_settings.Alarms)
                alarms = _settings.Alarms.ToArray();

            foreach (var alarm in alarms)
            {
                if (!Due(alarm, previous, now, _fired.GetValueOrDefault(alarm)))
                    continue;

                _fired[alarm] = Occurrence(alarm, now)!.Value;
                Log.Write("Будильник сработал");
                TimerSound.Play(TimerSound.Kind.Alarm);
                _post(new Toast(ToastKind.Warning, "Alarm", Loc.T("alarm.title"), alarm, Seconds: 30));
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "AlarmService.Tick");
        }
        finally
        {
            Volatile.Write(ref _checking, 0);
        }
    }

    private static DateTime? Occurrence(string alarm, DateTime now)
    {
        if (!TimeOnly.TryParseExact(alarm, "HH:mm", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var time))
            return null;
        var due = now.Date.Add(time.ToTimeSpan());
        return due > now ? due.AddDays(-1) : due;
    }

    internal static bool Due(string alarm, DateTime previous, DateTime now, DateTime fired)
    {
        // После долгого сна не запускаем устаревшие сигналы.
        return Occurrence(alarm, now) is { } due && due > fired &&
               (now - due < TimeSpan.FromMinutes(1) || (due > previous && now - due <= TimeSpan.FromMinutes(15)));
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;
    }
}
