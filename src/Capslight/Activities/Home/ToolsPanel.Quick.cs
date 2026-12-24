using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Home;

internal sealed partial class ToolsPanel
{
    private FrameworkElement BuildQuick()
    {
        var tiles = new List<(string Id, FrameworkElement Tile)>
        {
            ("mute", Tile(Loc.T("tools.mute"), "VolumeUp", () =>
            {
                WindowList.PressKey(0xAD);
                _ = Task.Delay(250).ContinueWith(_ => RefreshQuickState());
            }, out _setMute)),
            ("wifi", Tile(Loc.T("tools.wifi"), "WifiOff", () => AppActivator.Launch("ms-availablenetworks:"), out _setWifi)),
            ("bluetooth", Tile(Loc.T("tools.bluetooth"), "Headphones", () => AppActivator.Launch("ms-settings:bluetooth"), out _)),
            ("screenshot", Tile(Loc.T("tools.screenshot"), "Monitor", () => AppActivator.Launch("ms-screenclip:"), out _)),
            ("shot", Tile(Loc.T("tools.shot"), "Camera", () => AppActivator.Launch(AppActivator.InternalScheme + "screenshot"), out _)),
            ("record", Tile(Loc.T("tools.record"), "Record", () => AppActivator.Launch(AppActivator.InternalScheme + "record"), out _)),
            ("nightlight", Tile(Loc.T("tools.nightlight"), "Bolt", () => AppActivator.Launch("ms-settings:nightlight"), out _)),
            ("focus", Tile(Loc.T("tools.focus"), "Bell", () => AppActivator.Launch("ms-settings:quiethours"), out _)),
            ("lock", Tile(Loc.T("tools.lock"), "Power", WindowList.Lock, out _)),
            ("settings", Tile(Loc.T("tools.settings"), "Settings", () => AppActivator.Launch("ms-settings:"), out _)),
            ("taskmgr", Tile(Loc.T("tools.taskmgr"), "Cpu", () => AppActivator.Launch("taskmgr.exe"), out _))
        };

        // Свой порядок плиток: сначала те, что в сохранённом списке, остальные (например, новые в этой версии)
        // остаются на своих местах после них.
        var saved = _settings.QuickTileOrder;
        int Rank(string id, int index)
        {
            var at = saved.IndexOf(id);
            return at >= 0 ? at : saved.Count + index;
        }

        tiles = tiles
            .Select((entry, index) => (entry, key: Rank(entry.Id, index)))
            .OrderBy(item => item.key)
            .Select(item => item.entry)
            .ToList();

        // Состояние читается раз в две секунды, пока видна вкладка (таймер панели стоит, когда она скрыта).
        _stateTicks = 0;
        _tick = () =>
        {
            if (_stateTicks++ % 2 == 0)
                RefreshQuickState();
        };

        return BuildPager(tiles, ids =>
        {
            _settings.QuickTileOrder = ids;
            _settings.Save();
        });
    }

    internal static Point QuickSlot(int index) => new(
        index / QuickPerPage * QuickWidth + index % QuickColumns * QuickCell,
        index % QuickPerPage / QuickColumns * QuickRow);

    internal static int QuickIndex(Point point, int page, int count)
    {
        var column = Math.Clamp((int)(point.X / QuickCell), 0, QuickColumns - 1);
        var row = Math.Clamp((int)(point.Y / QuickRow), 0, QuickRows - 1);
        return Math.Min(count - 1, page * QuickPerPage + row * QuickColumns + column);
    }

    private static FrameworkElement BuildPager(List<(string Id, FrameworkElement Tile)> tiles, Action<List<string>> saveOrder)
    {
        var pages = (tiles.Count + QuickPerPage - 1) / QuickPerPage;
        var page = 0;
        var move = new TranslateTransform();
        var strip = new Canvas { RenderTransform = move };
        var viewport = new Grid
        {
            Width = QuickWidth, Height = QuickRows * QuickRow,
            ClipToBounds = true, Background = Brushes.Transparent
        };
        viewport.Children.Add(strip);
        var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var layout = new StackPanel { Children = { viewport, dots } };

        void Place(FrameworkElement tile, int index)
        {
            var point = QuickSlot(index);
            Canvas.SetLeft(tile, point.X);
            Canvas.SetTop(tile, point.Y);
        }

        foreach (var (id, tile) in tiles)
        {
            tile.Width = QuickCell;
            tile.Height = QuickRow;
            tile.Tag = id;
            Place(tile, strip.Children.Count);
            strip.Children.Add(tile);
        }

        void GoTo(int target, bool animate = true)
        {
            page = Math.Clamp(target, 0, pages - 1);
            for (var i = 0; i < dots.Children.Count; i++)
            {
                var mark = (Border)((Button)dots.Children[i]).Content;
                mark.Width = page == i ? 22 : 7;
                mark.Background = Theme.Ink(page == i ? (byte)0xFF : (byte)0x55);
            }

            var from = move.X;
            move.BeginAnimation(TranslateTransform.XProperty, null);
            move.X = -page * QuickWidth;
            if (animate && !Motion.Reduced && Math.Abs(from - move.X) > 0.1)
                move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, move.X, Motion.Ms(260))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                });
        }

        for (var i = 0; i < pages; i++)
        {
            var index = i;
            var hint = Loc.T("tools.quickPage", i + 1, pages);
            var button = new Button
            {
                Style = Application.Current?.TryFindResource("ChipButton") as Style,
                Width = 32, Height = IndicatorHeight, Margin = new Thickness(0), Padding = new Thickness(0),
                Background = Brushes.Transparent, Focusable = true, ToolTip = hint,
                Content = new Border { Height = 6, CornerRadius = new CornerRadius(3) }
            };
            System.Windows.Automation.AutomationProperties.SetName(button, hint);
            button.Click += (_, _) => GoTo(index);
            dots.Children.Add(button);
        }

        // Перетаскивание: пока курсор ведёт плитки, они едут следом; отпускание дальше 50 пикселей листает страницу.
        // Простой клик по плитке остаётся кликом: захват мыши включается только после сдвига на 8 пикселей.
        // Долгое нажатие (без сдвига) поднимает плитку: её можно переставить, остальные расступаются.
        Point? down = null;
        double startOffset = 0;
        var dragging = false;

        FrameworkElement? lifted = null;
        TranslateTransform? liftMove = null;
        ScaleTransform? liftScale = null;
        var lastEdgePage = DateTime.MinValue;
        var hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };

        void FollowPointer(Point pointer)
        {
            if (lifted is null || liftMove is null)
                return;

            var target = QuickIndex(pointer, page, strip.Children.Count);
            var current = strip.Children.IndexOf(lifted);
            if (current != target)
            {
                strip.Children.RemoveAt(current);
                strip.Children.Insert(target, lifted);
                for (var i = Math.Min(current, target); i <= Math.Max(current, target); i++)
                {
                    var tile = (FrameworkElement)strip.Children[i];
                    var delta = new Point(Canvas.GetLeft(tile), Canvas.GetTop(tile)) - QuickSlot(i);
                    Place(tile, i);
                    if (tile == lifted || Motion.Reduced)
                        continue;

                    var slide = new TranslateTransform();
                    tile.RenderTransform = slide;
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(delta.X, 0, Motion.Ms(180)) { EasingFunction = ease });
                    slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(delta.Y, 0, Motion.Ms(180)) { EasingFunction = ease });
                }
            }

            var slot = QuickSlot(target);
            liftMove.X = pointer.X - move.X - slot.X - QuickCell / 2;
            liftMove.Y = pointer.Y - slot.Y - QuickRow / 2;
        }

        layout.MouseWheel += (_, e) =>
        {
            if (down == null)
                GoTo(page - Math.Sign(e.Delta));
            e.Handled = true;
        };

        hold.Tick += (_, _) =>
        {
            hold.Stop();
            if (down is not { } start || dragging)
                return;

            var index = QuickIndex(start, page, strip.Children.Count);
            var slot = QuickSlot(index);
            if (start.Y < slot.Y || start.X - move.X < slot.X || start.X - move.X >= slot.X + QuickCell ||
                Mouse.LeftButton != MouseButtonState.Pressed || !viewport.CaptureMouse())
                return;

            lifted = (FrameworkElement)strip.Children[index];
            liftMove = new TranslateTransform();
            liftScale = new ScaleTransform(1, 1);
            lifted.RenderTransformOrigin = new Point(0.5, 0.5);
            lifted.RenderTransform = new TransformGroup { Children = { liftScale, liftMove } };
            Panel.SetZIndex(lifted, 10);
            lifted.Opacity = 0.92;

            var grow = new DoubleAnimation(1, 1.05, Motion.Ms(160)) { EasingFunction = new CubicEase() };
            liftScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            liftScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            FollowPointer(start);
        };

        void Drop()
        {
            if (lifted is null || liftMove is null || liftScale is null)
                return;

            var dropped = lifted;
            var settle = new DoubleAnimation(0, Motion.Ms(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            var shrink = new DoubleAnimation(1, Motion.Ms(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            settle.Completed += (_, _) =>
            {
                dropped.RenderTransform = Transform.Identity;
                Panel.SetZIndex(dropped, 0);
            };

            // Слот плитки уже на месте: она плавно «садится» в него из-под курсора.
            liftMove.BeginAnimation(TranslateTransform.XProperty, settle);
            liftMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Motion.Ms(160)));
            liftScale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
            liftScale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
            dropped.Opacity = 1;

            lifted = null;
            liftMove = null;
            liftScale = null;
            saveOrder(strip.Children.OfType<FrameworkElement>().Select(tile => (string)tile.Tag).ToList());
        }

        viewport.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (move.HasAnimatedProperties)
                GoTo(page, animate: false);
            down = e.GetPosition(viewport);
            startOffset = move.X;
            dragging = false;
            hold.Stop();
            hold.Start();
        };

        viewport.PreviewMouseMove += (_, e) =>
        {
            if (down is not { } start || e.LeftButton != MouseButtonState.Pressed)
                return;

            var position = e.GetPosition(viewport);
            if (lifted != null)
            {
                // У края страницы перетаскиваемая плитка листает дальше (не чаще раза в 0,7 с).
                if (DateTime.UtcNow - lastEdgePage > TimeSpan.FromMilliseconds(700))
                {
                    if (position.X > viewport.Width - 18 && page < pages - 1)
                    {
                        lastEdgePage = DateTime.UtcNow;
                        GoTo(page + 1, animate: false);
                    }
                    else if (position.X < 18 && page > 0)
                    {
                        lastEdgePage = DateTime.UtcNow;
                        GoTo(page - 1, animate: false);
                    }
                }

                FollowPointer(position);
                return;
            }

            var shift = position.X - start.X;
            if (!dragging && Math.Abs(shift) > 8)
            {
                hold.Stop();
                dragging = true;
                viewport.CaptureMouse();
            }

            if (dragging)
            {
                move.BeginAnimation(TranslateTransform.XProperty, null);
                move.X = Math.Clamp(startOffset + shift, -(pages - 1) * QuickWidth - 40, 40);
            }
        };

        viewport.PreviewMouseLeftButtonUp += (_, e) =>
        {
            hold.Stop();
            if (down is null)
                return;

            if (lifted != null)
            {
                down = null;
                viewport.ReleaseMouseCapture();
                Drop();
                e.Handled = true; // отпускание после перестановки не считается нажатием на плитку
                return;
            }

            var wasDragging = dragging;
            down = null;
            dragging = false;
            if (!wasDragging)
                return;

            viewport.ReleaseMouseCapture();
            var shift = move.X - startOffset;
            GoTo(shift < -50 ? page + 1 : shift > 50 ? page - 1 : page);
            e.Handled = true; // отпускание после перетаскивания не считается нажатием на плитку
        };

        viewport.LostMouseCapture += (_, e) =>
        {
            if (e.OriginalSource != viewport)
                return;

            down = null;
            hold.Stop();
            if (dragging)
            {
                dragging = false;
                GoTo(page);
            }
            Drop();
        };
        viewport.Unloaded += (_, _) => hold.Stop();

        GoTo(0, animate: false);
        return layout;
    }

    // COM и сеть опрашиваются в пуле потоков, чтобы не задерживать интерфейс; результат применяется в UI-потоке.
    private void RefreshQuickState()
    {
        _ = Task.Run(() => (QuickState.IsMuted(), QuickState.WifiConnected())).ContinueWith(task =>
        {
            if (task.IsFaulted)
                return;

            var (muted, wifi) = task.Result;
            Dispatcher.InvokeAsync(() =>
            {
                if (_tab != 0)
                    return;

                _setMute?.Invoke(muted == true, muted == true ? "VolumeOff" : "VolumeUp");
                _setWifi?.Invoke(wifi, wifi ? "Wifi" : "WifiOff");
            });
        });
    }

    private static FrameworkElement Tile(string label, string icon, Action click, out Action<bool, string?> setState)
    {
        var glyph = new IconView { Icon = icon, Width = 20, Height = 20, Fill = Theme.Ink() };
        var button = new Button
        {
            Style = Application.Current?.TryFindResource("TileButton") as Style,
            Margin = new Thickness(3),
            ToolTip = label
        };
        button.Click += (_, _) => click();

        // При смене состояния плитка коротко «подпрыгивает», как отклик на нажатие.
        var scale = new ScaleTransform(1, 1);
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        button.RenderTransform = scale;
        bool? last = null;

        var text = new TextBlock
        {
            Text = label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0)
        };
        button.Content = new DockPanel { Children = { glyph, text } };
        System.Windows.Automation.AutomationProperties.SetName(button, label);

        setState = (active, iconOverride) =>
        {
            if (last is bool before && before != active)
            {
                var bump = new DoubleAnimation(1.05, 1, Motion.Ms(320))
                {
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 }
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, bump);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, bump);
            }

            last = active;
            button.Background = active ? TileActive : TileIdle;
            glyph.Fill = button.Foreground = active ? Theme.InkInverse : Theme.Ink();
            glyph.Icon = iconOverride ?? icon;
        };

        return new Grid { Children = { button } };
    }
}
