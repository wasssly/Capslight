using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Lumisense не публикует время в системе: позиция читается из его окна через UI Automation.
/// Для «Волны» и Material доступны подписи времени, но ползунок скрыт от UI Automation.
/// </summary>
internal sealed class LumisenseRemote : PlayerRemote
{
    private const string SliderId = "ProgressSlider";
    private const string CurrentTimeId = "CurrentTimeText";
    private const string TotalTimeId = "TotalTimeText";
    private const uint MouseLeftDown = 0x0002, MouseLeftUp = 0x0004;
    private const uint GaRoot = 2;
    private const uint WmHotkey = 0x0312;
    private const int SeekForward = 0xA01B, SeekBackward = 0xA01C;
    private const int StepSeconds = 5;
    private readonly object _seekGate = new();

    private AutomationElement? _slider;
    private AutomationElement? _currentText;
    private AutomationElement? _totalText;
    private IntPtr _textWindow;
    private string _mode = string.Empty;

    private long _nextSliderSearch;
    private IntPtr _mainWindow;
    private uint _mainPid;

    public override bool Handles(string processName) => NameIs(processName, "Lumisense");

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
        lock (_seekGate)
            return ReadWindow(processId);
    }

    private RemoteState? ReadWindow(int processId)
    {
        if (!IsWindowVisible(MainWindow(processId)))
        {
            _currentText = _totalText = _slider = null;
            _textWindow = IntPtr.Zero;
            Mode("окно скрыто или не найдено, позиция по часам острова");
            return null;
        }

        if (TryRange(out var range))
        {
            var current = range.Current;

            // Пока трека нет, Maximum равен 1 (запас по умолчанию): это не длительность.
            if (current.Maximum > 1.5)
            {
                Mode("ползунок (позиция точная, перемотка записью значения)");
                return new RemoteState(TimeSpan.FromSeconds(current.Value), TimeSpan.FromSeconds(current.Maximum));
            }
        }

        // Вид полосы «Волна» или Material: ползунок скрыт. Позиция и длительность читаются из подписей времени
        // (целые секунды), а перематывать можно щелчком по полосе, которую рисует сам плеер.
        var position = ReadClock(ref _currentText, CurrentTimeId);
        var total = ReadClock(ref _totalText, TotalTimeId);
        if (position is { } p && total is { } t && t > TimeSpan.FromSeconds(1))
        {
            Mode("подписи времени (перемотка по полосе или командами плеера)");
            return new RemoteState(p, t, CanSeek: true, Coarse: true);
        }

        Mode("окно или элементы плеера не найдены");
        return null;
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings)
    {
        lock (_seekGate)
        {
            if (!IsWindowVisible(MainWindow(processId)))
                return false;

            if (TryRange(out var range))
            {
                var current = range.Current;
                range.SetValue(Math.Clamp(position.TotalSeconds, current.Minimum, current.Maximum));
                return true;
            }

            return ClickBar(position) || SeekInBackground(position);
        }
    }

    internal static int SeekSteps(TimeSpan current, TimeSpan target) =>
        (int)Math.Round((target - current).TotalSeconds / StepSeconds, MidpointRounding.AwayFromZero);

    private bool SeekInBackground(TimeSpan target)
    {
        var current = ReadClock(ref _currentText, CurrentTimeId);
        var window = _textWindow;
        if (current == null || window == IntPtr.Zero)
            return false;

        return SupportsSteps(window) && SeekBySteps(window, current.Value, target);
    }

    private bool SupportsSteps(IntPtr window)
    {
        // Идентификаторы команд относятся к GlobalMediaHotKeys конкретной версии Lumisense.
        GetWindowThreadProcessId(window, out var pid);
        if (pid == 0)
            return false;
        using var player = Process.GetProcessById((int)pid);
        return Handles(player.ProcessName) && player.MainModule?.FileVersionInfo is
            { FileMajorPart: 1, FileMinorPart: 25 or 26 };
    }

    protected override TimeSpan? SeekFromClock(int processId, TimeSpan current, TimeSpan target)
    {
        lock (_seekGate)
        {
            var window = MainWindow(processId);
            if (window == IntPtr.Zero || IsWindowVisible(window) || !SupportsSteps(window))
                return null;

            // В трее нет подписей времени. Без обратной связи пробный шаг исказил бы позицию.
            var steps = SeekSteps(current, target);
            if (steps == 0 || Math.Abs(steps) > 120)
                return null;

            var sent = SendSteps(window, steps);
            Log.Write($"Lumisense: скрытое окно, отправлено шагов {sent} из {Math.Abs(steps)}");
            if (sent == 0)
                return null;
            return TimeSpan.FromSeconds(Math.Max(0, current.TotalSeconds + Math.Sign(steps) * sent * StepSeconds));
        }
    }

    private static int SendSteps(IntPtr window, int steps)
    {
        var command = steps > 0 ? SeekForward : SeekBackward;
        var sent = 0;
        while (sent < Math.Abs(steps) && PostMessage(window, WmHotkey, command, 0))
            sent++;
        return sent;
    }

    private bool SeekBySteps(IntPtr window, TimeSpan current, TimeSpan target)
    {
        // В трее подпись может отставать. Первая команда обновляет её даже в скрытом окне.
        var initial = SeekSteps(current, target);
        if (initial == 0 || Math.Abs(initial) > 120 ||
            !PostMessage(window, WmHotkey, initial > 0 ? SeekForward : SeekBackward, 0))
            return false;

        var first = WaitForPosition(current, null);
        if (first == null || _textWindow != window)
            return false;
        var steps = SeekSteps(first.Value, target);
        if (Math.Abs(steps) > 120)
            return false;
        if (steps == 0)
            return true;

        if (SendSteps(window, steps) != Math.Abs(steps))
            return false;
        var confirmed = WaitForPosition(first.Value, target);
        Log.Write($"Lumisense: команды перемотки, позиция подтверждена={confirmed.HasValue}");
        return confirmed.HasValue;
    }

    private TimeSpan? WaitForPosition(TimeSpan? previous, TimeSpan? target)
    {
        for (var attempt = 0; attempt < 12; attempt++)
        {
            Thread.Sleep(40);
            if (ReadClock(ref _currentText, CurrentTimeId) is { } actual && actual != previous &&
                (target == null || Math.Abs((actual - target.Value).TotalSeconds) <= StepSeconds / 2.0 + 1))
                return actual;
        }
        return null;
    }

    // В журнал пишется только смена способа: так видно, чем остров читает плеер.
    private void Mode(string mode)
    {
        if (mode == _mode)
            return;

        _mode = mode;
        Log.Write("Lumisense: " + mode);
    }

    /// <summary>
    /// Щелчок по полосе: WPF берёт место щелчка с настоящего курсора, поэтому сообщения окну не работают.
    /// Курсор на мгновение ставится на полосу и возвращается; если окно плеера перекрыто, щелчка нет.
    /// </summary>
    private bool ClickBar(TimeSpan position)
    {
        if (!TryTextRects(out var window, out var left, out var right, out var textTop)
            || right - left < 50)
        {
            Log.Write("Lumisense: перемотка щелчком невозможна: не нашли подписи времени в окне плеера");
            return false;
        }

        var total = ReadClock(ref _totalText, TotalTimeId);
        if (total is not { } length || length <= TimeSpan.Zero)
            return false;

        var ratio = Math.Clamp(position.TotalSeconds / length.TotalSeconds, 0, 1);
        var scale = GetDpiForWindow(window) / 96.0;
        var x = (int)(left + ratio * (right - left));
        var y = (int)(textTop - 14 * scale);

        var root = GetAncestor(window, GaRoot);
        var hit = WindowFromPoint(new NativePoint { X = x, Y = y });
        if (root == IntPtr.Zero || hit == IntPtr.Zero || GetAncestor(hit, GaRoot) != root)
            return false;

        if (!GetCursorPos(out var saved))
            return false;
        var front = GetForegroundWindow();

        if (!SetCursorPos(x, y))
            return false;
        Thread.Sleep(25);
        if (!GetCursorPos(out var point) || point.X != x || point.Y != y)
            return false;
        if (GetAncestor(WindowFromPoint(point), GaRoot) != root)
        {
            SetCursorPos(saved.X, saved.Y);
            return false;
        }
        mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(45);
        mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(45);

        SetCursorPos(saved.X, saved.Y);
        if (front != IntPtr.Zero && front != root)
            SetForegroundWindow(front);

        var actual = WaitForPosition(null, position);
        Log.Write($"Lumisense: щелчок, цель {position:mm\\:ss}, подтверждено {actual.HasValue}");
        return actual.HasValue;
    }

    private bool TryTextRects(out IntPtr window, out double left, out double right, out double top)
    {
        window = _textWindow;
        left = right = top = 0;

        try
        {
            ReadClock(ref _currentText, CurrentTimeId);
            ReadClock(ref _totalText, TotalTimeId);
            if (_currentText == null || _totalText == null || _textWindow == IntPtr.Zero)
                return false;

            window = _textWindow;
            var current = _currentText.Current.BoundingRectangle;
            var total = _totalText.Current.BoundingRectangle;
            left = current.Left;
            right = total.Right;
            top = current.Top;
            return !current.IsEmpty && !total.IsEmpty;
        }
        catch
        {
            _currentText = _totalText = null;
            return false;
        }
    }

    private bool TryRange(out RangeValuePattern range)
    {
        range = null!;

        try
        {
            if (_slider != null)
            {
                try
                {
                    range = (RangeValuePattern)_slider.GetCurrentPattern(RangeValuePattern.Pattern);
                    return true;
                }
                catch
                {
                    _slider = null; // вид полосы сменили или окно закрыли: ищем заново
                }
            }

            if (Environment.TickCount64 < _nextSliderSearch && _currentText != null)
                return false;
            _nextSliderSearch = Environment.TickCount64 + 5000;
            _slider = Find(SliderId, out _);
            if (_slider == null)
                return false;

            range = (RangeValuePattern)_slider.GetCurrentPattern(RangeValuePattern.Pattern);
            return true;
        }
        catch
        {
            _slider = null;
            return false;
        }
    }

    private TimeSpan? ReadClock(ref AutomationElement? cache, string automationId)
    {
        try
        {
            if (cache == null)
            {
                cache = Find(automationId, out var window);
                _textWindow = window;
            }

            var text = cache?.Current.Name;
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var parts = text.Split(':');
            return parts.Length switch
            {
                2 when int.TryParse(parts[0], out var m) && int.TryParse(parts[1], out var s) => new TimeSpan(0, m, s),
                3 when int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m2) && int.TryParse(parts[2], out var s2)
                    => new TimeSpan(h, m2, s2),
                _ => null
            };
        }
        catch
        {
            cache = null;
            return null;
        }
    }

    private AutomationElement? Find(string automationId, out IntPtr window)
    {
        window = _mainWindow;
        if (!IsWindowVisible(window))
            return null;
        try
        {
            var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, automationId);
            return AutomationElement.FromHandle(window).FindFirst(TreeScope.Descendants, condition);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            Log.Write(ex, "Lumisense.Find");
            return null;
        }
    }

    // У мини-плеера тот же заголовок, но есть окно-владелец. Главное окно остаётся доступным в трее.
    private IntPtr MainWindow(int processId)
    {
        if (_mainWindow != IntPtr.Zero && GetWindowThreadProcessId(_mainWindow, out var known) != 0 &&
            (processId == 0 || known == processId) && known == _mainPid)
            return _mainWindow;

        var ids = new HashSet<uint>();
        foreach (var process in Process.GetProcessesByName("Lumisense"))
        {
            using (process)
                if (processId == 0 || processId == process.Id)
                    ids.Add((uint)process.Id);
        }

        var title = new StringBuilder(64);
        var match = IntPtr.Zero;
        const uint gwOwner = 4;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var pid);
            if (!ids.Contains(pid) || GetWindow(window, gwOwner) != IntPtr.Zero ||
                GetWindowText(window, title, title.Capacity) == 0 || !Handles(title.ToString()))
                return true;

            if (match != IntPtr.Zero)
            {
                match = IntPtr.Zero;
                return false;
            }
            match = window;
            return true;
        }, IntPtr.Zero);

        _currentText = _totalText = _slider = null;
        _textWindow = IntPtr.Zero;
        GetWindowThreadProcessId(match, out _mainPid);
        return _mainWindow = match;
    }

    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PostMessage(IntPtr window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
