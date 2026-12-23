using System.IO;
using System.Windows;
using Microsoft.Win32;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Menu;

public sealed partial class IslandSettingsView
{
    private void ExportSettings(bool includeCredentials) =>
        RequestExport(includeCredentials, () => MessageBox.Show(Loc.T("settings.exportWarning"),
            Loc.T("settings.exportFull"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No), SaveBackup);

    internal static void RequestExport(bool includeCredentials, Func<MessageBoxResult> confirm, Action<bool> save)
    {
        if (!includeCredentials || confirm() == MessageBoxResult.Yes)
            save(includeCredentials);
    }

    private void SaveBackup(bool includeCredentials)
    {
        var dialog = new SaveFileDialog
        {
            Filter = Loc.T("settings.settingsFiles"),
            FileName = includeCredentials ? "Capslight-settings-full.json" : "Capslight-settings.json",
            DefaultExt = ".json"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            _settings.Export(dialog.FileName, includeCredentials);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write(ex, "IslandSettingsView.Export");
            MessageBox.Show(ex.Message, "Capslight", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // Файл проверяется и ложится на место текущих настроек; чтобы они вступили в силу, программа перезапускается.
    private void ImportSettings()
    {
        var dialog = new OpenFileDialog { Filter = Loc.T("settings.settingsFiles"), CheckFileExists = true };
        if (dialog.ShowDialog() != true)
            return;

        if (!_settings.TryImport(dialog.FileName))
        {
            MessageBox.Show(Loc.T("settings.importFailed"), "Capslight", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        AppRestart.Run();
    }
}
