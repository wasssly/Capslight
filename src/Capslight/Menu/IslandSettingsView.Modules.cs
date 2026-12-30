using System.Windows.Controls;
using Capslight.Activities.Clipboard;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Menu;

public sealed partial class IslandSettingsView
{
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
            ToggleRow(Loc.T("settings.notifyTelegram"), _settings.NotifyTelegram, v =>
            {
                _settings.NotifyTelegram = v;
                BannerSettings.Apply(_settings.HideWindowsBanners, _settings);
            }),
            ToggleRow(Loc.T("settings.notifyDiscord"), _settings.NotifyDiscord, v =>
            {
                _settings.NotifyDiscord = v;
                BannerSettings.Apply(_settings.HideWindowsBanners, _settings);
            }),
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
