using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using Capslight.Controls;
using Capslight.Activities.Home;
using Capslight.Core;
using Capslight.Native;
using Capslight.Services;

namespace Capslight.Menu;

public sealed partial class IslandSettingsView
{
    // Остров: размер и положение, оформление.
    private void BuildLook(StackPanel page)
    {
        var monitors = MonitorHelper.GetMonitors();

        var preview = new Border
        {
            Background = Theme.Body, CornerRadius = new CornerRadius(14),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Child = new IconView { Icon = "MusicNote", Width = 14, Height = 14 }
        };
        var screen = new Border
        {
            Height = 68, Background = Theme.Ink(0x20), CornerRadius = new CornerRadius(14),
            Margin = new Thickness(0, 0, 0, 10), Child = preview
        };
        void Resize(bool animate)
        {
            var width = (152 + Math.Clamp(_settings.CompactExtraWidth, 0, 60)) * 0.8;
            var top = 5 + Math.Clamp(_settings.TopMargin, 0, 60) * 0.48;
            preview.Margin = new Thickness(0, top, 0, 0);
            preview.Height = 27;
            if (animate && !Motion.Reduced)
                preview.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(width, Motion.Ms(160)));
            else
            {
                preview.BeginAnimation(WidthProperty, null);
                preview.Width = width;
            }
        }
        Resize(false);
        Section(page, Loc.T("settings.grpSizePos"));
        page.Children.Add(screen);
        page.Children.Add(Card(
            StepperRow(Loc.T("settings.size"), _settings.IslandScalePercent, 70, 120, 5,
                v => Loc.T("settings.percent", v), v => _settings.IslandScalePercent = v),
            StepperRow(Loc.T("settings.extraWidth"), _settings.CompactExtraWidth, 0, 60, 10,
                v => Loc.T("settings.px", v), v => { _settings.CompactExtraWidth = v; Resize(true); }),
            StepperRow(Loc.T("settings.topMargin"), (int)_settings.TopMargin, 0, 60, 2,
                v => Loc.T("settings.px", v), v => { _settings.TopMargin = v; Resize(false); }),
            monitors.Count > 1
                ? SegmentRow(Loc.T("settings.monitor"),
                    Enumerable.Range(1, monitors.Count).Select(i => i.ToString()).ToList(),
                    Math.Clamp(_settings.MonitorIndex, 0, monitors.Count - 1),
                    i => _settings.MonitorIndex = i)
                : null));

        Section(page, Loc.T("settings.grpStyle"));
        page.Children.Add(Card(
            SegmentRow(Loc.T("settings.mascot"),
                MascotEars.Kinds.Select(kind => Loc.T("settings.mascot" + kind)).ToList(),
                Math.Max(0, Array.IndexOf(MascotEars.Kinds, _settings.Mascot)),
                i => _settings.Mascot = MascotEars.Kinds[i]),
            SegmentRow(Loc.T("settings.lookBackground"),
                new[] { Loc.T("settings.lookBlack"), Loc.T("settings.lookWhite"), Loc.T("settings.lookWallpaper"), Loc.T("settings.lookCover") },
                Math.Max(0, Array.IndexOf(LookCodes, _settings.IslandLook)),
                i =>
                {
                    _settings.IslandLook = LookCodes[i];
                    Theme.Configure(_settings);
                    WallpaperTint.Refresh(immediate: true);
                    _settings.Save();
                }),
            SegmentRow(Loc.T("settings.icons"), IconPacks.All,
                Math.Max(0, Array.IndexOf(IconPacks.All, IconPacks.Current)),
                i =>
                {
                    _settings.IconPack = IconPacks.All[i];
                    IconPacks.SetCurrent(IconPacks.All[i]);
                })));
    }

    // Остров: поведение.
    private void BuildBehavior(StackPanel page)
    {
        var player = new PlayerMotionPreview(_getMusic);
        var sample = new Button
        {
            Style = (Style)Application.Current.FindResource("ChipButton"),
            Content = player, Height = 128, Focusable = true, HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(12, 8, 12, 10), ToolTip = Loc.T("settings.motionPreview")
        };
        System.Windows.Automation.AutomationProperties.SetName(sample, Loc.T("settings.motionPreview"));

        void SyncPreview()
        {
            sample.IsEnabled = !Motion.Reduced;
            sample.Height = Motion.Reduced ? 48 : 128;
            sample.Content = Motion.Reduced ? Loc.T("settings.motionOff") : player;
            if (Motion.Reduced)
                player.Stop();
        }

        sample.Loaded += (_, _) => { Motion.Changed += SyncPreview; SyncPreview(); };
        sample.Unloaded += (_, _) => Motion.Changed -= SyncPreview;
        sample.Click += (_, _) => player.Play();
        SyncPreview();
        var preset = Array.IndexOf(Motion.Presets, _settings.IslandMotion);
        page.Children.Add(Card(
            SegmentRow(Loc.T("settings.islandMotion"),
                Motion.Presets.Select(value => Loc.T("settings.motion" + value)).ToArray(), preset < 0 ? 1 : preset,
                i => { _settings.IslandMotion = Motion.Presets[i]; player.Play(); }),
            sample));
        Gap(page);
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.hover"), _settings.ExpandOnHover, v => _settings.ExpandOnHover = v),
            ToggleRow(Loc.T("settings.hideFullscreen"), _settings.HideWhenFullscreen, v => _settings.HideWhenFullscreen = v),
            ToggleRow(Loc.T("settings.gameMode"), _settings.GameMode, v => _settings.GameMode = v),
            ToggleRow(Loc.T("settings.trayIcon"), _settings.TrayIcon, v => _settings.TrayIcon = v),
            ToggleRow(Loc.T("settings.reduceMotion"), _settings.ReduceMotion, v => _settings.ReduceMotion = v),
            ToggleRow(Loc.T("settings.powerSaving"), _settings.PowerSaving, v => _settings.PowerSaving = v)));
    }

    // Остров: что показывает свёрнутый остров и главный экран.
    private void BuildHome(StackPanel page)
    {
        Section(page, Loc.T("settings.grpIdle"));
        page.Children.Add(Card(
            SegmentRow(Loc.T("settings.idleDisplay"),
                new[] { Loc.T("settings.idleTime"), Loc.T("settings.idleDate"), Loc.T("settings.idleBattery"), Loc.T("settings.idleNone") },
                Math.Max(0, Array.IndexOf(IdleCodes, _settings.IdleDisplay)),
                i => _settings.IdleDisplay = IdleCodes[i]),
            SegmentRow(Loc.T("settings.clockFormat"),
                new[] { Loc.T("settings.langAuto"), Loc.T("settings.clock24"), Loc.T("settings.clock12") },
                Math.Max(0, Array.IndexOf(ClockCodes, _settings.ClockFormat)),
                i => _settings.ClockFormat = ClockCodes[i])));

        Section(page, Loc.T("settings.homeGroup"));
        page.Children.Add(Card(
            SegmentRow(Loc.T("settings.homeStyle"),
                new[] { Loc.T("settings.homeRibbon"), Loc.T("settings.homeCentered"), Loc.T("settings.homeMinimal") },
                Math.Max(0, Array.IndexOf(HomeActivity.HeaderStyles, _settings.HomeStyle)),
                i => _settings.HomeStyle = HomeActivity.HeaderStyles[i]),
            ToggleRow(Loc.T("settings.homeDate"), _settings.HomeShowDate, v => _settings.HomeShowDate = v),
            ToggleRow(Loc.T("settings.homeTools"), _settings.HomeShowTools, v => _settings.HomeShowTools = v),
            ToggleRow(Loc.T("settings.homeBattery"), _settings.HomeShowBattery, v => _settings.HomeShowBattery = v),
            ToggleRow(Loc.T("settings.homeTimer"), _settings.HomeShowTimer, v => _settings.HomeShowTimer = v)));
    }
}
