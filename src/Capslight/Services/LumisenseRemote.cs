using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Lumisense не публикует время в системе: позиция читается из его окна через UI Automation.
/// С видом полосы «Волна» или Material ползунок скрыт: читаем подписи времени и перематываем щелчком.
/// </summary>
internal sealed class LumisenseRemote : PlayerRemote
{
    private const string SliderId = "ProgressSlider";
    private const string CurrentTimeId = "CurrentTimeText";
    private const string TotalTimeId = "TotalTimeText";
    private const uint MouseLeftDown = 0x0002, MouseLeftUp = 0x0004;
    private const uint GaRoot = 2;

    private AutomationElement? _slider;
    private AutomationElement? _currentText;
    private AutomationElement? _totalText;
    private IntPtr _textWindow;
    private string _mode = string.Empty;

    protected override bool BacksOffAfterFailure => true;

    public override bool Handles(string processName) => NameIs(processName, "Lumisense");

    protected override RemoteState? ReadCore(int processId, AppSettings settings)
    {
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
            Mode("подписи времени (позиция по секундам, перемотка щелчком по полосе)");
            return new RemoteState(p, t, CanSeek: true, Coarse: true);
        }

        Mode("окно или элементы плеера не найдены");
        return null;
    }

    protected override bool SeekCore(int processId, TimeSpan position, AppSettings settings)
    {
        if (TryRange(out var range))
        {
            var current = range.Current;
            range.SetValue(Math.Clamp(position.TotalSeconds, current.Minimum, current.Maximum));
            return true;
        }

        return ClickBar(position);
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
        if (hit == IntPtr.Zero || GetAncestor(hit, GaRoot) != root)
        {
            Log.Write("Lumisense: перемотка щелчком невозможна: окно плеера скрыто, свёрнуто или закрыто другим окном");
            return false;
        }

        GetCursorPos(out var saved);
        var front = GetForegroundWindow();

        SetCursorPos(x, y);
        Thread.Sleep(25);
        mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(45);
        mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
        Thread.Sleep(45);

        SetCursorPos(saved.X, saved.Y);
        if (front != IntPtr.Zero && front != root)
            SetForegroundWindow(front);

        Log.Write($"Lumisense: щелчок по полосе ({x}, {y}) для позиции {position:mm\\:ss} из {length:mm\\:ss}");
        return true;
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

    private static AutomationElement? Find(string automationId, out IntPtr window)
    {
        window = IntPtr.Zero;
        var condition = new PropertyCondition(AutomationElement.AutomationIdProperty, automationId);

        foreach (var candidate in WindowsOfLumisense())
        {
            try
            {
                var found = AutomationElement.FromHandle(candidate).FindFirst(TreeScope.Descendants, condition);
                if (found != null)
                {
                    window = candidate;
                    return found;
                }
            }
            catch
            {
                // окно закрылось, пока перебирали
            }
        }

        return null;
    }

    // Включая скрытые: плеер может сидеть в трее.
    private static List<IntPtr> WindowsOfLumisense()
    {
        var ids = Process.GetProcessesByName("Lumisense").Select(p => (uint)p.Id).ToHashSet();
        var windows = new List<IntPtr>();
        if (ids.Count == 0)
            return windows;

        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var processId);
            if (ids.Contains(processId))
                windows.Add(window);

            return true;
        }, IntPtr.Zero);

        return windows;
    }

    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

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
