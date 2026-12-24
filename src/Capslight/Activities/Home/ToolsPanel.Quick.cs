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
    // Быстро: круглые плитки как в Control Center. Звук и Wi-Fi показывают настоящее состояние (белая плитка = включено),
    // остальные запускают нужное окно Windows и выглядят нейтрально.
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

    // Плитки листаются: стрелки по бокам, колесо мыши и перетаскивание курсором. На странице QuickPerPage плиток,
    // ячейка QuickCell пикселей, чтобы подпись помещалась целиком. Последняя страница упирается в конец списка, пустых мест нет.
    private static FrameworkElement BuildPager(List<(string Id, FrameworkElement Tile)> tiles, Action<List<string>> saveOrder)
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (id, tile) in tiles)
        {
            tile.Width = QuickCell;
            tile.Tag = id;
            strip.Children.Add(tile);
        }

        var move = new TranslateTransform();
        strip.RenderTransform = move;

        var viewport = new Grid
        {
            Width = QuickCell * QuickPerPage,
            ClipToBounds = true,
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Top
        };

        // Полоса плиток шире окна. Если сдвигать её прямо внутри окна, WPF обрезает её по рамке окна в её же координатах,
        // и после сдвига справа остаётся пустота. Поэтому полоса лежит в «коробке» во всю свою ширину: обрезается
        // коробка (она стоит на месте), а сдвигается полоса внутри неё.
        var track = new Grid { Width = QuickCell * tiles.Count, HorizontalAlignment = HorizontalAlignment.Left };
        track.Children.Add(strip);
        viewport.Children.Add(track);

        var total = QuickCell * tiles.Count;
        var span = viewport.Width;
        var maxOffset = Math.Max(0, total - span);
        var pages = (int)Math.Ceiling(tiles.Count / (double)QuickPerPage);
        var page = 0;

        var back = PagerArrow("Back", Loc.T("tools.prev"));
        var forward = PagerArrow("Forward", Loc.T("tools.next"));

        double OffsetOf(int p) => -Math.Min(p * span, maxOffset);

        void GoTo(int target, bool animate = true)
        {
            page = Math.Clamp(target, 0, pages - 1);
            back.Opacity = page == 0 ? 0.3 : 1;
            forward.Opacity = page == pages - 1 ? 0.3 : 1;

            var to = OffsetOf(page);
            if (animate)
            {
                move.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(to, Motion.Ms(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else
            {
                move.BeginAnimation(TranslateTransform.XProperty, null);
                move.X = to;
            }
        }

        back.Click += (_, _) => GoTo(page - 1);
        forward.Click += (_, _) => GoTo(page + 1);

        viewport.MouseWheel += (_, e) =>
        {
            GoTo(page + (e.Delta < 0 ? 1 : -1));
            e.Handled = true;
        };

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

        void Slide(FrameworkElement element, double from)
        {
            var slide = new TranslateTransform(from, 0);
            element.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(from, 0, Motion.Ms(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        void FollowPointer(double pointerX)
        {
            if (lifted is null || liftMove is null)
                return;

            var pointerInStrip = pointerX - move.X;
            var target = Math.Clamp((int)Math.Floor(pointerInStrip / QuickCell), 0, strip.Children.Count - 1);
            var current = strip.Children.IndexOf(lifted);

            while (current != target)
            {
                var next = current + Math.Sign(target - current);
                var neighbor = (FrameworkElement)strip.Children[next];
                strip.Children.RemoveAt(current);
                strip.Children.Insert(next, lifted);
                Slide(neighbor, (next - current) * QuickCell);
                current = next;
            }

            liftMove.X = pointerInStrip - (current * QuickCell + QuickCell / 2);
        }

        hold.Tick += (_, _) =>
        {
            hold.Stop();
            if (down is not { } start || dragging)
                return;

            var index = (int)Math.Floor((start.X - move.X) / QuickCell);
            if (index < 0 || index >= strip.Children.Count)
                return;

            lifted = (FrameworkElement)strip.Children[index];
            liftMove = new TranslateTransform();
            liftScale = new ScaleTransform(1, 1);
            lifted.RenderTransformOrigin = new Point(0.5, 0.5);
            lifted.RenderTransform = new TransformGroup { Children = { liftScale, liftMove } };
            Panel.SetZIndex(lifted, 10);
            lifted.Opacity = 0.92;
            viewport.CaptureMouse();

            var grow = new DoubleAnimation(1, 1.14, Motion.Ms(160)) { EasingFunction = new CubicEase() };
            liftScale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            liftScale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            FollowPointer(start.X);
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
            down = e.GetPosition(viewport);
            startOffset = OffsetOf(page);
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
                FollowPointer(position.X);

                // У края страницы перетаскиваемая плитка листает дальше (не чаще раза в 0,7 с).
                if (DateTime.UtcNow - lastEdgePage > TimeSpan.FromMilliseconds(700))
                {
                    if (position.X > viewport.Width - 18 && page < pages - 1)
                    {
                        lastEdgePage = DateTime.UtcNow;
                        GoTo(page + 1);
                    }
                    else if (position.X < 18 && page > 0)
                    {
                        lastEdgePage = DateTime.UtcNow;
                        GoTo(page - 1);
                    }
                }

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
                move.X = Math.Clamp(startOffset + shift, -maxOffset - 40, 40);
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

        // Захват мыши отняли (например, окно потеряло фокус): плитку надо опустить, а не оставить «в воздухе».
        viewport.LostMouseCapture += (_, _) =>
        {
            if (lifted != null && !viewport.IsMouseCaptured)
            {
                down = null;
                Drop();
            }
        };

        GoTo(0, animate: false);

        var layout = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.Children.Add(back);
        Grid.SetColumn(viewport, 1);
        layout.Children.Add(viewport);
        Grid.SetColumn(forward, 2);
        layout.Children.Add(forward);
        return layout;
    }

    // Круглая стрелка листания рядом с плитками: стоит на уровне кружков (52 px), а не подписей.
    private static Button PagerArrow(string icon, string tip, double size = 28)
    {
        var disc = new Grid { Width = size, Height = size };
        disc.Children.Add(new System.Windows.Shapes.Ellipse { Fill = Theme.Ink(0x1F) });
        disc.Children.Add(new IconView { Icon = icon, Width = size / 2, Height = size / 2, Fill = Theme.Ink() });

        return new Button
        {
            Style = Application.Current?.TryFindResource("RoundButton") as Style,
            Content = disc,
            Width = size,
            Height = size,
            ToolTip = tip,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 0, 0)
        };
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

    // Плитка: круглая кнопка с иконкой и короткая подпись под ней. setState заливает плитку и меняет иконку.
    private static FrameworkElement Tile(string label, string icon, Action click, out Action<bool, string?> setState)
    {
        var glyph = new IconView { Icon = icon, Width = 22, Height = 22, Fill = Theme.Ink() };
        var button = new Button
        {
            Style = Application.Current?.TryFindResource("TileButton") as Style,
            Content = glyph,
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
            Text = label,
            FontSize = 10.5,
            Foreground = TabIdle,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = QuickCell - 2,
            Margin = new Thickness(0, 5, 0, 0)
        };

        setState = (active, iconOverride) =>
        {
            if (last is bool before && before != active)
            {
                var bump = new DoubleAnimation(1.14, 1, Motion.Ms(420))
                {
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 }
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, bump);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, bump);
            }

            last = active;
            button.Background = active ? TileActive : TileIdle;
            glyph.Fill = active ? Theme.InkInverse : Theme.Ink();
            glyph.Icon = iconOverride ?? icon;
        };

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(button);
        stack.Children.Add(text);
        return stack;
    }
}
