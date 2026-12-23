using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Capslight.Controls;
using Capslight.Core;

namespace Capslight.Activities.Music;

public partial class MusicCompactView : UserControl, IFaceRoom
{
    private bool _room;

    /// <summary>Лицо талисмана стоит справа и живёт под музыку: маленький эквалайзер уступает ему место.</summary>
    public void SetFaceRoom(bool on)
    {
        if (on == _room)
            return;

        _room = on;
        Bars.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 0 : 1, Motion.Ms(220)));
    }

    private MusicActivity? _activity;

    public MusicCompactView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnActivityChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MusicActivity.FaceRoom))
            UpdateFaceMargin();

        if (e.PropertyName == nameof(MusicActivity.LyricsWordRoll) && _activity != null)
            Ticker.WordRoll = _activity.LyricsWordRoll;
    }

    // Справа от текста стоит лицо талисмана, оно шире маленького эквалайзера.
    private void UpdateFaceMargin() => Ticker.Margin = new Thickness(36, 0, _activity?.FaceRoom == true ? 55 : 41, 0);

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_activity != null)
        {
            _activity.LineChanged -= OnLineChanged;
            _activity.PropertyChanged -= OnActivityChanged;
        }

        _activity = e.NewValue as MusicActivity;

        if (_activity != null)
        {
            _activity.LineChanged += OnLineChanged;
            _activity.PropertyChanged += OnActivityChanged;
            UpdateFaceMargin();
            Ticker.WordRoll = _activity.LyricsWordRoll;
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
