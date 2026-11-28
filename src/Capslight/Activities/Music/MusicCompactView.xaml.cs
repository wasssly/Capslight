using System.Windows;
using System.Windows.Controls;

namespace Capslight.Activities.Music;

public partial class MusicCompactView : UserControl
{
    private MusicActivity? _activity;

    public MusicCompactView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_activity != null)
            _activity.LineChanged -= OnLineChanged;

        _activity = e.NewValue as MusicActivity;

        if (_activity != null)
        {
            _activity.LineChanged += OnLineChanged;
            Show(snap: true);
        }
    }

    // Показываем актуальную строку сразу, не проигрывая накопившиеся смены.
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
            Show(snap: true);
    }

    private void OnLineChanged(LineInfo line) => Show(snap: !IsVisible);

    private void Show(bool snap)
    {
        if (_activity == null)
            return;

        var line = _activity.Line;
        Ticker.Show(line.Text, line.IsTitle, line.Seconds, line.BoxWidth, snap);
    }
}
