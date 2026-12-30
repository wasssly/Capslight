using System.Windows;
using System.Windows.Controls;
using Capslight.Core;
using Capslight.Services;
using Capslight.Services.Updates;

namespace Capslight.Menu;

public sealed partial class IslandSettingsView
{
    // Скриншоты и запись экрана: кнопки живут в плитках «Быстро» и в меню трея, здесь индикатор записи и папки.
    private void BuildCapture(StackPanel page)
    {
        page.Children.Add(Card(
            ToggleRow(Loc.T("settings.recorder"), _settings.RecorderEnabled, v => _settings.RecorderEnabled = v),
            SegmentRow(Loc.T("settings.captureArea"),
                new[] { Loc.T("settings.captureDefault"), Loc.T("settings.captureCursor"), Loc.T("settings.captureAll") },
                _settings.CaptureArea switch { "Cursor" => 1, "All" => 2, _ => 0 },
                i => _settings.CaptureArea = i switch { 1 => "Cursor", 2 => "All", _ => "Default" }),
            ToggleRow(Loc.T("settings.recordAudio"), _settings.RecordAudio, v => _settings.RecordAudio = v),
            ActionRow(Loc.T("settings.openShots"), () => OpenFolder(ScreenCapture.ScreenshotFolder)),
            ActionRow(Loc.T("record.recover"), RecoverAudio),
            ActionRow(Loc.T("record.clean"), CleanRecordingSources),
            ActionRow(Loc.T("settings.openVideos"), () => OpenFolder(ScreenRecorder.VideoFolder))));

        page.Children.Add(new TextBlock
        {
            Text = Loc.T("settings.captureHint") + " " + Loc.T(ScreenRecorder.FindFfmpeg() == null ? "settings.captureNoFfmpeg" : "settings.captureHelp"),
            FontSize = 12,
            Opacity = 0.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 10, 12, 0)
        });
    }

    private static async void RecoverAudio()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            InitialDirectory = ScreenRecorder.VideoFolder,
            Filter = Loc.T("record.files"),
            Title = Loc.T("record.recover")
        };
        if (dialog.ShowDialog() != true)
            return;

        var video = dialog.FileName;
        var success = await Task.Run(() => ScreenRecorder.RecoverAudio(video));
        MessageBox.Show(Loc.T(success ? "record.recovered" : "record.retryFailed"), Loc.T("record.recover"),
            MessageBoxButton.OK, success ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private static async void CleanRecordingSources()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            InitialDirectory = ScreenRecorder.VideoFolder,
            Filter = Loc.T("record.copies"),
            Title = Loc.T("record.clean")
        };
        if (dialog.ShowDialog() != true)
            return;

        var copy = dialog.FileName;
        var answer = MessageBox.Show(Loc.T("record.confirmClean", copy), Loc.T("record.clean"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
            return;

        var result = await Task.Run(() => ScreenRecorder.CleanSources(copy, confirmed: true));
        var complete = result?.Complete == true;
        var message = Loc.T(complete ? "record.cleaned" : "record.cleanFailed");
        if (result != null)
        {
            message += Environment.NewLine + Environment.NewLine + Loc.T("record.cleanDetails",
                Loc.T("record.status" + result.Video), Loc.T("record.status" + result.Audio),
                Loc.T("record.status" + result.Metadata));
        }
        MessageBox.Show(message, Loc.T("record.clean"), MessageBoxButton.OK,
            complete ? MessageBoxImage.Information : MessageBoxImage.Warning);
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

    private void BuildHistory(StackPanel page)
    {
        var entries = ReleaseHistory.Entries;
        if (entries.Count == 0)
        {
            page.Children.Add(new TextBlock { Text = Loc.T("update.emptyNotes"), TextWrapping = TextWrapping.Wrap });
            return;
        }

        page.Children.Add(Card(entries.Select((entry, index) =>
            NavRow("Capslight " + entry.Version, entry.Date, $"release/{index}",
                Loc.T("update.historyCount", entry.Count))).ToArray()));
    }

    private StackPage ReleasePage(string id, ReleaseHistory entry) =>
        new(id, () => Loc.T("update.history"), page => BuildNotes(page, entry.Version, entry.Notes));

    private void BuildNotes(StackPanel page, string version, string notes)
    {
        var lines = notes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("## Что нового в Capslight ", StringComparison.Ordinal))
            .DefaultIfEmpty(Loc.T("update.emptyNotes"));

        var entries = new List<(TextBlock Label, string Source, string Prefix)>();
        foreach (var line in lines.Prepend("## Capslight " + version))
        {
            var heading = line.StartsWith('#');
            var bullet = line.StartsWith("- ", StringComparison.Ordinal);
            var source = heading ? line.TrimStart('#', ' ') : bullet ? line[2..] : line;
            if (heading && source is "added" or "changed" or "improved" or "performance" or "fixed" or "removed" or "security")
                source = Loc.T("change." + source);
            var prefix = bullet ? "• " : "";
            var label = new TextBlock
            {
                Text = prefix + source,
                FontSize = heading ? 15 : 13,
                FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, heading ? 12 : 4, 12, 4)
            };
            page.Children.Add(label);
            if (Loc.IsEnglish && ChangelogMachineTranslator.IsTranslatable(source))
                entries.Add((label, source, prefix));
        }

        if (entries.Count == 0)
            return;

        // При смене языка содержимое страницы заменяется, даже если сама панель остаётся на экране.
        var anchor = entries[0].Label;
        CancellationTokenSource? active = null;
        anchor.Unloaded += (_, _) => active?.Cancel();
        anchor.Loaded += async (_, _) =>
        {
            using var run = new CancellationTokenSource();
            active = run;
            var token = run.Token;
            var translator = ChangelogMachineTranslator.Shared;
            var translate = _settings.ChangelogAutoTranslate;

            void RefreshTranslations()
            {
                if (token.IsCancellationRequested || !Loc.IsEnglish)
                    return;

                foreach (var (label, source, prefix) in entries)
                {
                    if (!translator.TryGetCached(source, out var text))
                        continue;

                    label.Text = prefix + text;
                    label.ToolTip = Loc.T("update.translated") + "\n" + source;
                }
            }

            try
            {
                await Task.Run(() =>
                {
                    translator.TryGetCached(entries[0].Source, out _);
                    Dispatcher.InvokeAsync(RefreshTranslations);
                    return translate
                        ? translator.TranslateAsync(entries.Select(item => item.Source),
                            () => Dispatcher.InvokeAsync(RefreshTranslations), token)
                        : Task.FromResult(0);
                }, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Страница закрыта.
            }
            finally
            {
                if (active == run)
                    active = null;
            }
        };
    }

    private void BuildUpdates(StackPanel page)
    {
        var available = UpdateService.Available;

        page.Children.Add(Card(
            InfoRow(Loc.T("update.version"), CurrentVersionText()),
            !string.IsNullOrWhiteSpace(UpdateService.CurrentNotes)
                ? NavRow(Loc.T("update.currentNotes"), null, "currentNotes")
                : null,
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
            available != null
                ? NavRow(Loc.T("update.notes"), UpdateService.DisplayVersion(available), "availableNotes")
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
}
