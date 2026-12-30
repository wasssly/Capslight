using System.Windows;
using System.Windows.Controls;
using Capslight.Core;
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
                    : UpdateService.DisplayVersion(UpdateService.CurrentVersion), "updates", Loc.T("settings.hintUpdates")),
            NavRow(Loc.T("update.history"), null, "history", Loc.T("update.historyHint"))));
    }

    // Язык, копия настроек и журнал: то, что относится к программе в целом.
    private void BuildGeneral(StackPanel page)
    {
        Section(page, Loc.T("settings.grpLanguage"));
        page.Children.Add(Card(
            SegmentRow(Loc.T("settings.language"),
                new[] { Loc.T("settings.langAuto"), "English", "Русский" },
                Math.Max(0, Array.IndexOf(LanguageCodes, (_settings.Language ?? "auto").ToLowerInvariant())),
                i => _settings.Language = LanguageCodes[i]),
            ToggleRow(Loc.T("update.translate"), _settings.ChangelogAutoTranslate,
                v => _settings.ChangelogAutoTranslate = v, hint: Loc.T("update.translateHint"))));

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
}
