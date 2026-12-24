using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Menu;

/// <summary>Меню острова (правый клик), нарисованное самим островом.</summary>
public sealed class IslandMenuView : UserControl
{
    private const double RowHeight = 40;
    private const double MenuWidth = 280;

    private static readonly Brush Dim = Theme.Ink(0x66);
    private static readonly Brush Orange = Frozen(Color.FromRgb(0xFF, 0x9F, 0x0A));
    private static readonly Brush Red = Frozen(Color.FromRgb(0xFF, 0x45, 0x3A));

    private readonly StackPanel _rows = new() { Margin = new Thickness(10, 0, 10, 0) };

    public IslandMenuView()
    {
        var root = new StackPanel();
        root.Children.Add(new TextBlock
        {
            Text = "CAPSLIGHT",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = Dim,
            Margin = new Thickness(22, 16, 0, 6)
        });
        root.Children.Add(_rows);
        Content = root;
    }

    /// <summary>Размер, который меню просит у острова.</summary>
    public Size PreferredSize { get; private set; } = new(MenuWidth, 120);

    public void Rebuild(IEnumerable<MenuRow> rows, Action settings, Action restart, Action exit, Action close)
    {
        _rows.Children.Clear();
        var count = 0;

        foreach (var row in rows)
        {
            _rows.Children.Add(MakeRow(row.Title, row.Value, () => { close(); row.Click(); }));
            count++;
        }

        _rows.Children.Add(MakeSwitchRow(Loc.T("menu.autostart")));
        _rows.Children.Add(MakeRow(Loc.T("menu.settings"), null, () => { close(); settings(); }));
        _rows.Children.Add(MakeRow(Loc.T("menu.restart"), null, restart));
        _rows.Children.Add(MakeRow(Loc.T("menu.exit"), null, exit, danger: true));

        if (!Motion.Reduced)
        {
            for (var i = 0; i < _rows.Children.Count; i++)
            {
                var move = new TranslateTransform();
                _rows.Children[i].RenderTransform = move;
                move.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(5, 0, Motion.Ms(195 + Math.Min(i, 7) * 17)) { EasingFunction = new CubicEase() });
            }
        }
        count += 4;

        PreferredSize = new Size(MenuWidth, 16 + 22 + count * RowHeight + 12);
    }

    private static Button MakeRow(string title, Func<string?>? value, Action click, bool danger = false)
    {
        var grid = new Grid();
        grid.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = danger ? Red : Theme.Ink()
        });

        var text = value?.Invoke();
        if (!string.IsNullOrEmpty(text))
        {
            var digits = new TextBlock
            {
                Text = text,
                FontSize = 14,
                Foreground = Orange,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(digits, FontNumeralAlignment.Tabular);
            grid.Children.Add(digits);
        }

        var button = new Button
        {
            Style = (Style)Application.Current.FindResource("RowButton"),
            Content = grid
        };
        button.Click += (_, _) => click();
        return button;
    }

    private static Button MakeSwitchRow(string title)
    {
        var toggle = new ToggleSwitch { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        toggle.Initialize(AutostartService.IsEnabled);
        toggle.Toggled += on =>
        {
            try
            {
                AutostartService.SetEnabled(on);
            }
            catch (Exception ex)
            {
                Log.Write(ex, "IslandMenuView.Autostart");
            }
        };

        var grid = new Grid();
        grid.Children.Add(new TextBlock { Text = title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        grid.Children.Add(toggle);

        // Клик по строке переключает так же, как клик по самому переключателю.
        var button = new Button { Style = (Style)Application.Current.FindResource("RowButton"), Content = grid };
        button.Click += (_, _) => toggle.Flip();
        return button;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
