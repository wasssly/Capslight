using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Capslight.Controls;
using Capslight.Core;

namespace Capslight.Activities.Home;

public partial class HomeCompactView : UserControl, IFaceRoom
{
    private bool _room;

    // Первый расчёт цифр загружает шрифт и форматировщик WPF. Визуальные элементы между потоками не передаём.
    internal static Task PrepareFontAsync(FontFamily font)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var sample = new TextBlock { FontFamily = font, FontSize = 14, FontWeight = FontWeights.SemiBold, Text = "0" };
                Typography.SetNumeralAlignment(sample, FontNumeralAlignment.Tabular);
                sample.Measure(new Size(118, 34));
            }
            catch (Exception ex)
            {
                Log.Write(ex, "HomeCompactView.PrepareFont");
            }
            finally
            {
                ready.TrySetResult();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    public HomeCompactView() => InitializeComponent();

    /// <summary>Лицо талисмана стоит справа: время плавно уезжает влево.</summary>
    public void SetFaceRoom(bool on)
    {
        if (on == _room)
            return;

        _room = on;
        var slide = new DoubleAnimation(on ? -22 : 0, Motion.Ms(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Shift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, slide);
    }
}
