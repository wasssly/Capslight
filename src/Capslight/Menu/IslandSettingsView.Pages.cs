using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Capslight.Controls;
using Capslight.Activities.Clipboard;
using Capslight.Activities.Home;
using Capslight.Core;
using Capslight.Native;
using Capslight.Services;
using Capslight.Services.Updates;

namespace Capslight.Menu;

public sealed partial class IslandSettingsView
{
    // Структура настроек: сверху поиск, ниже три раздела. «Остров»: как он выглядит и ведёт себя. «Модули»: что он умеет,
    // у каждого модуля своя страница, где переключатель и все его параметры. «Программа»: язык, данные и обновления.
    // У каждой строки есть короткое пояснение, что внутри. Одна настройка живёт ровно в одном месте.
    private void BuildRoot(StackPanel page)
    {
        var sections = new StackPanel();
        var results = new StackPanel { Visibility = Visibility.Collapsed };
        page.Children.Add(SearchBox(sections, results));
        page.Children.Add(sections);
        page.Children.Add(results);

        Section(sections, Loc.T("settings.island"));
        sections.Children.Add(Card(
            NavRow(Loc.T("settings.look"), Loc.T("settings.percent", _settings.IslandScalePercent), "look", Loc.T("settings.hintLook")),
            NavRow(Loc.T("settings.behavior"), null, "behavior", Loc.T("settings.hintBehavior")),
            NavRow(Loc.T("settings.homeGroup"), null, "home", Loc.T("settings.hintHome"))));

        Section(sections, Loc.T("settings.modules"));
        sections.Children.Add(Card(
            NavRow(Loc.T("settings.sound"), OnOff(_settings.MusicEnabled), "music", Loc.T("settings.hintMusic")),
            NavRow(Loc.T("settings.indicators"), IndicatorsLabel(), "indicators", Loc.T("settings.hintIndicators")),
            NavRow(Loc.T("settings.notifGroup"), OnOff(_settings.NotificationsEnabled), "notifications", Loc.T("settings.hintNotifications")),
            NavRow(Loc.T("settings.capture"), OnOff(_settings.RecorderEnabled), "capture", Loc.T("settings.hintCapture")),
            NavRow(Loc.T("settings.timers"), TimersLabel(), "timers", Loc.T("settings.hintTimers")),
            NavRow(Loc.T("settings.clipGroup"), _settings.ClipboardEnabled ? ClipboardLabel() : Loc.T("settings.off"), "clipboard", Loc.T("settings.hintClipboard")),
            NavRow(Loc.T("settings.shelfGroup"), ShelfLabel() ?? Loc.T("settings.off"), "shelf", Loc.T("settings.hintShelf"))));

        Section(sections, Loc.T("settings.system"));
        sections.Children.Add(Card(
            NavRow(Loc.T("settings.general"), null, "general", Loc.T("settings.hintGeneral")),
            NavRow(Loc.T("settings.updates"),
                UpdateService.Available is { } found
                    ? UpdateService.DisplayVersion(found)
                    : UpdateService.DisplayVersion(UpdateService.CurrentVersion), "updates", Loc.T("settings.hintUpdates"))));
    }

    // Язык, копия настроек и журнал: то, что относится к программе в целом.
    private void BuildGeneral(StackPanel page)
    {
        Section(page, Loc.T("settings.grpLanguage"));
        page.Children.Add(Card(
            SegmentRow(Loc.T("settings.language"),
                new[] { Loc.T("settings.langAuto"), "English", "Русский" },
                Math.Max(0, Array.IndexOf(LanguageCodes, (_settings.Language ?? "auto").ToLowerInvariant())),
                i => _settings.Language = LanguageCodes[i])));

        Section(page, Loc.T("settings.grpData"));
        page.Children.Add(Card(
            ActionRow(Loc.T("settings.exportSettings"), () => ExportSettings(includeCredentials: false)),
            ActionRow(Loc.T("settings.exportFull"), () => ExportSettings(includeCredentials: true)),
            ActionRow(Loc.T("settings.importSettings"), ImportSettings),
            ActionRow(Loc.T("settings.openLog"), Log.Open)));

        Section(page, Loc.T("settings.grpShortcuts"));
        page.Children.Add(Card(
            ActionRow(Loc.T(ShortcutService.DesktopExists ? "settings.shortcutDesktopUpdate" : "settings.shortcutDesktop"),
                () => ShortcutService.Create(ShortcutService.DesktopPath)),
            ActionRow(Loc.T(ShortcutService.StartMenuExists ? "settings.shortcutStartUpdate" : "settings.shortcutStart"),
                () => ShortcutService.Create(ShortcutService.StartMenuPath))));
    }

    // Скриншоты и запись экрана: кнопки живут в плитках «Быстро» и в меню трея, здесь индикатор записи и папки.
    private void BuildCapture(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.recorder"), _settings.RecorderEnabled, v => _settings.RecorderEnabled = v),
            ToggleRow(Loc.T("settings.recordAudio"), _settings.RecordAudio, v => _settings.RecordAudio = v),
            ActionRow(Loc.T("settings.openShots"), () => OpenFolder(ScreenCapture.ScreenshotFolder)),
            ActionRow(Loc.T("settings.openVideos"), () => OpenFolder(ScreenRecorder.VideoFolder))));

        page.Children.Add(new TextBlock
        {
            Text = Loc.T(ScreenRecorder.FindFfmpeg() == null ? "settings.captureNoFfmpeg" : "settings.captureHelp"),
            FontSize = 12,
            Opacity = 0.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 10, 12, 0)
        });
    }

    private void OpenFolder(string folder)
    {
        System.IO.Directory.CreateDirectory(folder);
        Launch(folder);
    }

    // Громкость и яркость: индикаторы на острове, не связаны с музыкой.
    private void BuildIndicators(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.volume"), _settings.VolumeEnabled, v => _settings.VolumeEnabled = v),
            ToggleRow(Loc.T("settings.brightness"), _settings.BrightnessEnabled, v => _settings.BrightnessEnabled = v)));

        page.Children.Add(new TextBlock
        {
            Text = Loc.T("settings.indicatorsHelp"),
            FontSize = 12,
            Opacity = 0.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 10, 12, 0)
        });
    }

    private string IndicatorsLabel()
    {
        var enabled = new[] { _settings.VolumeEnabled, _settings.BrightnessEnabled }.Count(on => on);
        return $"{enabled}/2";
    }

    private void BuildUpdates(StackPanel page)
    {
        var available = UpdateService.Available;
        var busy = UpdateService.IsBusy;

        page.Children.Add(Card(
            InfoRow(Loc.T("update.version"), CurrentVersionText()),
            InfoRow(Loc.T("update.status"), UpdateService.StatusText())));

        Gap(page);
        page.Children.Add(Card(
            ActionRow(Loc.T("update.check"), () =>
            {
                if (!UpdateService.IsBusy)
                    _ = UpdateService.CheckAsync(_settings);
            }),
            available != null && UpdateService.CanInstall
                ? ActionRow(Loc.T("update.install", UpdateService.DisplayVersion(available)), () =>
                {
                    if (!UpdateService.IsBusy)
                        _ = UpdateService.InstallAsync();
                })
                : null,
            available != null && !string.IsNullOrEmpty(available.PageUrl)
                ? ActionRow(Loc.T("update.notes"), () => Launch(available.PageUrl))
                : null,
            available != null
                ? ActionRow(Loc.T("update.skip"), () =>
                {
                    UpdateService.Skip(_settings);
                    RefillTop();
                })
                : null));

        if (available != null && !UpdateService.CanInstall)
        {
            page.Children.Add(new TextBlock
            {
                Text = Loc.T("update.err.notPublished"),
                FontSize = 12,
                Opacity = 0.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 8, 10, 0)
            });
        }

        Gap(page);
        page.Children.Add(Card(
            ToggleRow(Loc.T("update.auto"), _settings.UpdateAutoCheck, v => _settings.UpdateAutoCheck = v),
            ToggleRow(Loc.T("update.beta"), _settings.UpdateIncludePreReleases, v => _settings.UpdateIncludePreReleases = v)));
    }

    // Сборка из Visual Studio или dotnet build берёт номер из csproj без беты, поэтому её стоит отличать от релиза.
    private static string CurrentVersionText()
    {
        var version = UpdateService.DisplayVersion(UpdateService.CurrentVersion);
        return UpdateService.CanInstall ? version : Loc.T("update.localBuild", version);
    }

    // Строка без перехода: название слева, значение справа.
    private static UIElement InfoRow(string title, string value)
    {
        var grid = new Grid { MinHeight = 46, Margin = new Thickness(16, 0, 14, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        grid.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        });

        var detail = new TextBlock
        {
            Text = value,
            FontSize = 13,
            Opacity = 0.5,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        Grid.SetColumn(detail, 1);
        grid.Children.Add(detail);

        return grid;
    }

    // Остров: размер и положение, оформление.
    private void BuildLook(StackPanel page)
    {
        var monitors = MonitorHelper.GetMonitors();

        Section(page, Loc.T("settings.grpSizePos"));
        page.Children.Add(Card(
            StepperRow(Loc.T("settings.size"), _settings.IslandScalePercent, 70, 120, 5,
                v => Loc.T("settings.percent", v), v => _settings.IslandScalePercent = v),
            StepperRow(Loc.T("settings.extraWidth"), _settings.CompactExtraWidth, 0, 60, 10,
                v => Loc.T("settings.px", v), v => _settings.CompactExtraWidth = v),
            StepperRow(Loc.T("settings.topMargin"), (int)_settings.TopMargin, 0, 60, 2,
                v => Loc.T("settings.px", v), v => _settings.TopMargin = v),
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

    // Музыка: переключатель модуля вверху, остальное по темам.
    private void BuildMusic(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.music"), _settings.MusicEnabled, v => _settings.MusicEnabled = v, refresh: true)));

        if (_settings.MusicEnabled)
        {
            Section(page, Loc.T("settings.grpPlayer"));
            page.Children.Add(Card(
                ToggleRow(Loc.T("settings.localPlayers"), _settings.LocalPlayersEnabled, v => _settings.LocalPlayersEnabled = v),
                ToggleRow(Loc.T("settings.remainingTime"), _settings.ShowRemainingTime, v => _settings.ShowRemainingTime = v),
                ToggleRow(Loc.T("settings.notifyTrack"), _settings.NotifyTrackChange, v => _settings.NotifyTrackChange = v),
                ToggleRow(Loc.T("settings.swipe"), _settings.SwipeGestures, v => _settings.SwipeGestures = v),
                ToggleRow(Loc.T("settings.roundCover"), _settings.RoundCover, v => _settings.RoundCover = v),
                StepperRow(Loc.T("settings.musicHide"), _settings.MusicHideAfterPauseSeconds, 2, 60, 2,
                    v => Loc.T("settings.seconds", v), v => _settings.MusicHideAfterPauseSeconds = v)));

            Section(page, Loc.T("settings.grpLyrics"));
            page.Children.Add(Card(
                ToggleRow(Loc.T("settings.lyrics"), _settings.LyricsEnabled, v => _settings.LyricsEnabled = v),
                StepperRow(Loc.T("settings.lyricsOffset"), _settings.LyricsOffsetMs, -3000, 3000, 100,
                    v => (v / 1000.0).ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + Loc.T("settings.secondsShort"),
                    v => _settings.LyricsOffsetMs = v),
                ToggleRow(Loc.T("settings.wordRoll"), _settings.LyricsWordRoll, v => _settings.LyricsWordRoll = v),
                ToggleRow(Loc.T("settings.readAlong"), _settings.LyricsReadAlong, v => _settings.LyricsReadAlong = v),
                ToggleRow(Loc.T("settings.dynamicWidth"), _settings.DynamicLyricWidth, v => _settings.DynamicLyricWidth = v),
                ToggleRow(Loc.T("settings.extraLyrics"), _settings.ExtraLyricSources, v => _settings.ExtraLyricSources = v)));

            Section(page, Loc.T("settings.grpSpectrum"));
            page.Children.Add(Card(
                ToggleRow(Loc.T("settings.spectrum"), _settings.SpectrumEnabled, v => _settings.SpectrumEnabled = v),
                ToggleRow(Loc.T("settings.musicBackdrop"), _settings.MusicBackdrop, v => _settings.MusicBackdrop = v, refresh: true),
                SegmentRow(Loc.T("settings.spectrumStyle"),
                    SpectrumBars.Looks.Select(look => Loc.T("settings.style" + look)).ToList(),
                    Math.Max(0, Array.IndexOf(SpectrumBars.Looks, _settings.SpectrumStyle)),
                    i => _settings.SpectrumStyle = SpectrumBars.Looks[i])));

            // Вид фона раскрытого плеера имеет смысл, только пока фон включён.
            if (_settings.MusicBackdrop)
            {
                Gap(page);
                page.Children.Add(Card(BackdropRow()));
            }
        }
    }

    // Уведомления: переключатель модуля вверху, события системы и приложения отдельно.
    private void BuildNotifications(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.notifGroup"), _settings.NotificationsEnabled, v => _settings.NotificationsEnabled = v, refresh: true)));

        if (!_settings.NotificationsEnabled)
            return;

        Section(page, Loc.T("settings.grpEvents"));
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.notifyPower"), _settings.NotifyPower, v => _settings.NotifyPower = v),
            ToggleRow(Loc.T("settings.notifyNetwork"), _settings.NotifyNetwork, v => _settings.NotifyNetwork = v),
            ToggleRow(Loc.T("settings.notifyVpn"), _settings.NotifyVpn, v => _settings.NotifyVpn = v),
            ToggleRow(Loc.T("settings.notifyAudio"), _settings.NotifyAudioDevice, v => _settings.NotifyAudioDevice = v),
            ToggleRow(Loc.T("settings.notifyDownloads"), _settings.NotifyDownloads, v => _settings.NotifyDownloads = v),
            ToggleRow(Loc.T("settings.notifyHotspot"), _settings.NotifyHotspot, v => _settings.NotifyHotspot = v)));

        Section(page, Loc.T("settings.grpHistory"));
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.historyRemember"), _settings.NotificationHistoryEnabled, v => _settings.NotificationHistoryEnabled = v),
            ActionRow(Loc.T("settings.historyClear"), NotificationHistory.Clear)));

        Section(page, Loc.T("settings.grpApps"));
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.notifyWindows"), _settings.NotifyWindows, v => _settings.NotifyWindows = v),
            ToggleRow(Loc.T("settings.notifyTelegram"), _settings.NotifyTelegram, v => _settings.NotifyTelegram = v),
            ToggleRow(Loc.T("settings.notifyDiscord"), _settings.NotifyDiscord, v => _settings.NotifyDiscord = v),
            ToggleRow(Loc.T("settings.hideBanners"), _settings.HideWindowsBanners, v =>
            {
                _settings.HideWindowsBanners = v;
                BannerSettings.Apply(v, _settings);
            })));
        AddWindowsNotificationHelp(page);
    }

    // Таймеры: таймер и секундомер включаются здесь, помодоро ниже со своими параметрами.
    private void BuildTimers(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.timer"), _settings.TimerEnabled, v => _settings.TimerEnabled = v),
            ToggleRow(Loc.T("settings.stopwatch"), _settings.StopwatchEnabled, v => _settings.StopwatchEnabled = v)));

        Section(page, Loc.T("settings.grpTimerSound"));
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.timerSound"), _settings.TimerSoundEnabled, v => _settings.TimerSoundEnabled = v),
            SegmentRow(Loc.T("settings.timerSoundStyle"),
                TimerSound.StyleCodes.Select(code => Loc.T("settings.sound" + code)).ToList(),
                Math.Max(0, Array.IndexOf(TimerSound.StyleCodes, _settings.TimerSoundStyle)),
                i =>
                {
                    _settings.TimerSoundStyle = TimerSound.StyleCodes[i];
                    TimerSound.Play(TimerSound.Kind.Finish, force: true);
                }),
            // Короткий образец (смена фазы), чтобы частые нажатия «+» и «−» не накладывали длинные мелодии.
            StepperRow(Loc.T("settings.timerSoundVolume"), _settings.TimerSoundVolume, 10, 100, 10,
                v => Loc.T("settings.percent", v),
                v =>
                {
                    _settings.TimerSoundVolume = v;
                    TimerSound.Play(TimerSound.Kind.Phase, force: true);
                }),
            ActionRow(Loc.T("settings.timerSoundTest"), () => TimerSound.Play(TimerSound.Kind.Finish, force: true))));

        // Как набираются цифры: справа налево (2, 5, 0, 0 дают 25:00) или слева направо (2, 5 дают 25:00).
        Section(page, Loc.T("settings.grpTimerEntry"));
        page.Children.Add(Card(
            SegmentRow(Loc.T("settings.timerEntry"),
                new[] { Loc.T("settings.entryRight"), Loc.T("settings.entryLeft") },
                _settings.TimerEntryFromLeft ? 1 : 0,
                i => _settings.TimerEntryFromLeft = i == 1)));

        Section(page, Loc.T("timer.title"));
        page.Children.Add(Card(
            ActionRow(Loc.T("settings.timerPresetsReset"), () =>
            {
                _settings.TimerPresets = TimerPreset.Defaults();
                _settings.Save();
            })));

        Section(page, Loc.T("settings.pomodoro"));
        BuildPomodoro(page);
    }

    private string OnOff(bool on) => on ? Loc.T("settings.on") : Loc.T("settings.off");

    private string TimersLabel()
    {
        var enabled = new[] { _settings.TimerEnabled, _settings.StopwatchEnabled, _settings.PomodoroEnabled }.Count(on => on);
        return $"{enabled}/3";
    }

    private void BuildClipboard(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.clipboard"), _settings.ClipboardEnabled, v => _settings.ClipboardEnabled = v, refresh: true),
            _settings.ClipboardEnabled
                ? SegmentRow(Loc.T("settings.clipRetention"),
                    new[]
                    {
                        Loc.T("settings.clipSession"), Loc.T("settings.clipHour"), Loc.T("settings.clipDay"),
                        Loc.T("settings.clipWeek"), Loc.T("settings.clipForever")
                    },
                    Math.Max(0, Array.IndexOf(ClipboardCodes, _settings.ClipboardRetention)),
                    i => _settings.ClipboardRetention = ClipboardCodes[i])
                : null,
            _settings.ClipboardEnabled
                ? ActionRow(Loc.T("settings.clipClear"), () => ClipboardActivity.Current?.Clear())
                : null));
    }

    private void BuildShelf(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.shelf"), _settings.ShelfEnabled, v => _settings.ShelfEnabled = v),
            SegmentRow(Loc.T("settings.shelfHours"),
                ShelfHours.Select(h => h >= 72 ? Loc.T("settings.days", h / 24) : Loc.T("settings.hours", h)).ToList(),
                NearestShelfIndex(),
                i => _settings.ShelfRetentionHours = ShelfHours[i])));
    }

    private void BuildPomodoro(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.pomodoro"), _settings.PomodoroEnabled, v => _settings.PomodoroEnabled = v, refresh: true),
            _settings.PomodoroEnabled
                ? StepperRow(Loc.T("settings.pomoWork"), _settings.PomodoroWorkMinutes, 5, 90, 5,
                    v => Loc.T("timer.minutes", v), v => _settings.PomodoroWorkMinutes = v)
                : null,
            _settings.PomodoroEnabled
                ? StepperRow(Loc.T("settings.pomoShort"), _settings.PomodoroShortBreakMinutes, 1, 30, 1,
                    v => Loc.T("timer.minutes", v), v => _settings.PomodoroShortBreakMinutes = v)
                : null,
            _settings.PomodoroEnabled
                ? StepperRow(Loc.T("settings.pomoLong"), _settings.PomodoroLongBreakMinutes, 5, 60, 5,
                    v => Loc.T("timer.minutes", v), v => _settings.PomodoroLongBreakMinutes = v)
                : null,
            _settings.PomodoroEnabled
                ? StepperRow(Loc.T("settings.pomoRounds"), _settings.PomodoroRounds, 2, 8, 1,
                    v => v.ToString(), v => _settings.PomodoroRounds = v)
                : null,
            _settings.PomodoroEnabled
                ? ToggleRow(Loc.T("settings.pomoAuto"), _settings.PomodoroAutoNext, v => _settings.PomodoroAutoNext = v)
                : null));
    }

    private string ClipboardLabel() => _settings.ClipboardRetention switch
    {
        "Hour" => Loc.T("settings.clipHour"),
        "Day" => Loc.T("settings.clipDay"),
        "Week" => Loc.T("settings.clipWeek"),
        "Forever" => Loc.T("settings.clipForever"),
        _ => Loc.T("settings.clipSession")
    };

    private string? ShelfLabel()
    {
        if (!_settings.ShelfEnabled)
            return null;

        var hours = ShelfHours[NearestShelfIndex()];
        return hours >= 72 ? Loc.T("settings.days", hours / 24) : Loc.T("settings.hours", hours);
    }

    private int NearestShelfIndex()
    {
        var best = 0;
        for (var i = 1; i < ShelfHours.Length; i++)
        {
            if (Math.Abs(ShelfHours[i] - _settings.ShelfRetentionHours)
                < Math.Abs(ShelfHours[best] - _settings.ShelfRetentionHours))
                best = i;
        }

        return best;
    }
}
