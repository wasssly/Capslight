using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Яркость экрана. Встроенный экран ноутбука: изменения (клавиши Fn, ползунок Windows) приходят как уведомление
/// об изменении параметра электропитания «текущая яркость монитора», меняется яркость записью в активную схему питания
/// (для текущего источника: сеть или батарея). Внешние мониторы (и компьютеры без встроенного экрана): DDC/CI через
/// dxva2 по команде VCP 0x10, как в Twinkle Tray. Меняется монитор, на котором сейчас курсор (остров); если он не
/// отвечает по DDC/CI, используется схема питания. Изменения кнопками самого монитора программа не видит.
/// </summary>
public sealed class BrightnessService : IDisposable
{
    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;

    // GUID_VIDEO_CURRENT_MONITOR_BRIGHTNESS: текущая яркость (0..100), присылается при каждом изменении.
    private static readonly Guid CurrentBrightness = new("8ffee2c6-2d01-46be-adb9-398addc5b4ff");

    // GUID_VIDEO_SUBGROUP и GUID_DEVICE_POWER_POLICY_VIDEO_BRIGHTNESS: где в схеме питания лежит яркость.
    private static readonly Guid VideoSubgroup = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid BrightnessSetting = new("aded5e82-b909-4619-9949-f5d71dac0bcb");

    private const byte VcpBrightness = 0x10;
    private const byte VcpLuminance = 0x13; // запасной код: часть мониторов принимает яркость только так

    private readonly HwndSource _window;
    private readonly IntPtr _registration;
    private readonly Dictionary<IntPtr, (byte Code, uint Max, int Percent)> _ddcState = new();
    private readonly object _ddcGate = new();
    private bool _disposed;
    private bool _powerSupported;
    private volatile bool _ddcSupported;
    private int _pendingDelta;
    private int _ddcBusy;

    public BrightnessService()
    {
        _window = new HwndSource(new HwndSourceParameters("CapslightBrightness") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(WndProc);

        var guid = CurrentBrightness;
        _registration = RegisterPowerSettingNotification(_window.Handle, ref guid, 0);
        if (_registration == IntPtr.Zero)
            Log.Write("BrightnessService: уведомления об яркости не включились.");

        // Какие мониторы умеют DDC/CI, выясняется в фоне: опрос шины занимает десятки миллисекунд на монитор.
        _ = Task.Run(ProbeDdc);
    }

    /// <summary>Яркость 0..100 изменилась (не при подписке). Событие в потоке интерфейса.</summary>
    public event Action<int>? Changed;

    /// <summary>Есть яркость, которой можно управлять: встроенный экран или монитор с DDC/CI.</summary>
    public bool IsSupported => _powerSupported || _ddcSupported;

    public int Level { get; private set; }

    /// <summary>Сдвинуть яркость на delta процентов (с упором в 0 и 100) у монитора под курсором.</summary>
    public void Adjust(int delta)
    {
        if (!IsSupported)
            return;

        GetCursorPos(out var cursor);
        var monitor = MonitorFromPoint(cursor, 2 /* MONITOR_DEFAULTTONEAREST */);

        // Монитор с DDC/CI важнее схемы питания: на ноутбуке с внешним экраном яркость внутреннего меняется через неё.
        if (_ddcSupported && SupportsDdc(monitor))
        {
            QueueDdc(monitor, delta);
            return;
        }

        if (_powerSupported)
            Set(Math.Clamp(Level + delta, 0, 100));
    }

    private void Set(int percent)
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var schemePointer) != 0 || schemePointer == IntPtr.Zero)
                return;

            try
            {
                var scheme = Marshal.PtrToStructure<Guid>(schemePointer);
                var subgroup = VideoSubgroup;
                var setting = BrightnessSetting;

                var onAc = SystemParameters.PowerLineStatus == PowerLineStatus.Online;
                var result = onAc
                    ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, (uint)percent)
                    : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, (uint)percent);

                // Без повторной активации схемы новое значение записано, но экран его не применяет.
                if (result == 0)
                    PowerSetActiveScheme(IntPtr.Zero, ref scheme);
            }
            finally
            {
                LocalFree(schemePointer);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            Log.Write(ex, "BrightnessService.Set");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_POWERBROADCAST || (int)wParam != PBT_POWERSETTINGCHANGE)
            return IntPtr.Zero;

        // POWERBROADCAST_SETTING: GUID параметра (16 байт), длина данных (4 байта), данные.
        var guid = Marshal.PtrToStructure<Guid>(lParam);
        if (guid != CurrentBrightness || Marshal.ReadInt32(lParam, 16) < sizeof(int))
            return IntPtr.Zero;

        var initial = !_powerSupported;
        Level = Math.Clamp(Marshal.ReadInt32(lParam, 20), 0, 100);
        _powerSupported = true;

        // Windows присылает текущее значение сразу при подписке: это не изменение, индикатор не показываем.
        if (!initial)
            Changed?.Invoke(Level);

        handled = true;
        return IntPtr.Zero;
    }

    // ---- DDC/CI внешних мониторов ----

    private bool SupportsDdc(IntPtr monitor)
    {
        lock (_ddcGate)
            return _ddcState.ContainsKey(monitor);
    }

    private void ProbeDdc()
    {
        try
        {
            var monitors = new List<IntPtr>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr handle, IntPtr dc, ref NativeRect rect, IntPtr data) =>
            {
                monitors.Add(handle);
                return true;
            }, IntPtr.Zero);

            foreach (var monitor in monitors)
            {
                var physical = PhysicalMonitors(monitor);
                try
                {
                    foreach (var item in physical)
                    {
                        if (ReadVcp(item.Handle, out var code, out var current, out var max))
                        {
                            lock (_ddcGate)
                                _ddcState[monitor] = (code, max, (int)Math.Round(current * 100.0 / max));

                            break;
                        }
                    }
                }
                finally
                {
                    DestroyPhysicalMonitors((uint)physical.Length, physical);
                }
            }

            _ddcSupported = _ddcState.Count > 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            Log.Write(ex, "BrightnessService.ProbeDdc");
        }
    }

    // Яркость сдвигается в фоне: обмен по DDC/CI медленный, колесо не должно подвешивать остров.
    // Быстрые щелчки складываются в одну запись.
    private void QueueDdc(IntPtr monitor, int delta)
    {
        Interlocked.Add(ref _pendingDelta, delta);
        if (Interlocked.Exchange(ref _ddcBusy, 1) == 1)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                int pending;
                while ((pending = Interlocked.Exchange(ref _pendingDelta, 0)) != 0)
                    ApplyDdc(monitor, pending);
            }
            finally
            {
                Interlocked.Exchange(ref _ddcBusy, 0);
            }

            if (Volatile.Read(ref _pendingDelta) != 0)
                QueueDdc(monitor, 0);
        });
    }

    private void ApplyDdc(IntPtr monitor, int delta)
    {
        int percent;
        lock (_ddcGate)
        {
            if (!_ddcState.TryGetValue(monitor, out var state))
                return;

            percent = Math.Clamp(state.Percent + delta, 0, 100);
            var physical = PhysicalMonitors(monitor);
            try
            {
                var value = (uint)Math.Round(percent * state.Max / 100.0);
                var written = false;
                foreach (var item in physical)
                    written |= SetVCPFeature(item.Handle, state.Code, value);

                if (!written)
                    return;
            }
            finally
            {
                DestroyPhysicalMonitors((uint)physical.Length, physical);
            }

            _ddcState[monitor] = (state.Code, state.Max, percent);
        }

        Level = percent;
        Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke(percent));
    }

    private static PhysicalMonitor[] PhysicalMonitors(IntPtr monitor)
    {
        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out var count) || count == 0)
            return Array.Empty<PhysicalMonitor>();

        var result = new PhysicalMonitor[count];
        return GetPhysicalMonitorsFromHMONITOR(monitor, count, result) ? result : Array.Empty<PhysicalMonitor>();
    }

    private static bool ReadVcp(IntPtr handle, out byte code, out uint current, out uint max)
    {
        foreach (var candidate in new[] { VcpBrightness, VcpLuminance })
        {
            if (GetVCPFeatureAndVCPFeatureReply(handle, candidate, IntPtr.Zero, out current, out max) && max > 0)
            {
                code = candidate;
                return true;
            }
        }

        code = 0;
        current = 0;
        max = 0;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_registration != IntPtr.Zero)
            UnregisterPowerSettingNotification(_registration);

        _window.RemoveHook(WndProc);
        _window.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid powerSetting, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(
        IntPtr rootPowerKey, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint acValueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(
        IntPtr rootPowerKey, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint dcValueIndex);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    // PHYSICAL_MONITOR объявлен с упаковкой в один байт.
    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public IntPtr Handle;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref NativeRect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("dxva2.dll")]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);

    [DllImport("dxva2.dll")]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(
        IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll")]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(
        IntPtr monitor, byte code, IntPtr type, out uint current, out uint max);

    [DllImport("dxva2.dll")]
    private static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);
}
