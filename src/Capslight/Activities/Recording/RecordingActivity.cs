using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Recording;

/// <summary>
/// Индикатор записи экрана: красная точка и время записи. Пока запись идёт, остров показывает его рядом с музыкой,
/// клик по индикатору останавливает запись. Саму запись ведёт <see cref="ScreenRecorder"/>.
/// </summary>
public sealed class RecordingActivity : IslandActivity
{
    private readonly ScreenRecorder _recorder = ScreenRecorder.Instance;
    private readonly Action<Toast> _post;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly TextBlock _time = TimeText(14);
    private readonly TextBlock _bubbleTime = TimeText(12);

    public RecordingActivity(Action<Toast> post)
    {
        _post = post;
        CompactView = BuildView(_time, withLabel: true);
        BubbleView = BuildView(_bubbleTime, withLabel: false);
        _clock.Tick += (_, _) => UpdateTime();
    }

    public override string Id => "recording";

    public override int Priority => 35;

    public override Size CompactSize => new(150, 34);

    public override FrameworkElement CompactView { get; }

    public override FrameworkElement? BubbleView { get; }

    public override Size BubbleSize => new(76, 34);

    public override Task StartAsync()
    {
        _recorder.StateChanged += OnState;
        _recorder.Finished += OnFinished;

        // Запись могла начаться до создания модуля (его включили в настройках, пока шла запись).
        if (_recorder.IsRecording)
            OnState(true);

        return Task.CompletedTask;
    }

    public override bool HandleClick()
    {
        if (!_recorder.IsRecording)
            return false;

        _recorder.Stop();
        return true;
    }

    public override void Stop()
    {
        base.Stop();
        _recorder.StateChanged -= OnState;
        _recorder.Finished -= OnFinished;
        _clock.Stop();

        // Выход из программы или выключение модуля: запись закрывается, а не остаётся висеть в фоне.
        _recorder.Stop();
    }

    private void OnState(bool recording) => Dispatcher.BeginInvoke(() =>
    {
        if (recording)
        {
            UpdateTime();
            _clock.Start();
        }
        else
        {
            _clock.Stop();
        }

        IsActive = recording;
    });

    private void OnFinished(string? path, bool sound, bool recoverable) => Dispatcher.BeginInvoke(() =>
    {
        _post(path != null
            ? new Toast(sound ? ToastKind.Good : ToastKind.Warning, "Record", Loc.T(sound ? "record.saved" : recoverable ? "record.separate" : "record.noAudio"),
                recoverable ? Loc.T("record.retryHint") : System.IO.Path.GetFileName(path),
                Seconds: 6, Launch: path)
            : new Toast(ToastKind.Warning, "Record", Loc.T("record.failed"), Loc.T("record.failedDetail"), Seconds: 8));
    });

    private static Dispatcher Dispatcher => Application.Current.Dispatcher;

    private void UpdateTime()
    {
        var elapsed = _recorder.Elapsed;
        var text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"mm\:ss");
        _time.Text = text;
        _bubbleTime.Text = text;
    }

    private static TextBlock TimeText(double size)
    {
        var text = new TextBlock
        {
            Text = "00:00",
            FontSize = size,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink(),
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        return text;
    }

    private static FrameworkElement BuildView(TextBlock time, bool withLabel)
    {
        var dot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };

        void UpdateDot()
        {
            dot.BeginAnimation(UIElement.OpacityProperty, !dot.IsVisible || Motion.Reduced ? null :
                new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(750))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                });
        }

        dot.Loaded += (_, _) => Motion.Changed += UpdateDot;
        dot.Unloaded += (_, _) => Motion.Changed -= UpdateDot;
        dot.IsVisibleChanged += (_, _) => UpdateDot();

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(dot);

        if (withLabel)
        {
            panel.Children.Add(new TextBlock
            {
                Text = Loc.T("record.rec"),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = Theme.Ink(0xA0),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
        }

        panel.Children.Add(time);
        return new Grid { Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand, Children = { panel } };
    }
}
