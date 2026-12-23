using System.Windows;
using Capslight.Core;
using Capslight.Services;

namespace Capslight;

// Значок в трее и скрытие острова по просьбе пользователя.
public partial class MainWindow
{
    private TrayIcon? _tray;
    private bool _hiddenByUser;

    // Остров уезжает за верхний край экрана: из-за полноэкранного приложения или по команде из трея.
    private bool IsHidden => _hiddenForFullscreen || _hiddenByUser || _hiddenForCapture;

    private void SyncTray()
    {
        if (_settings.TrayIcon && _tray == null)
        {
            try
            {
                _tray = new TrayIcon(OnTrayClick, TrayMenu);
            }
            catch (Exception ex)
            {
                Log.Write(ex, "MainWindow.Tray");
            }
        }
        else if (!_settings.TrayIcon && _tray != null)
        {
            _tray.Dispose();
            _tray = null;

            // Без значка вернуть скрытый остров было бы нечем.
            SetHiddenByUser(false);
        }
    }

    // Левый клик: скрытый остров возвращается, видимый раскрывается или сворачивается.
    private void OnTrayClick()
    {
        if (_hiddenByUser)
        {
            SetHiddenByUser(false);
            return;
        }

        if (_settingsOpen || _menuOpen)
            return;

        if (_expanded)
            Collapse();
        else
            SetExpanded(true);
    }

    private IReadOnlyList<TrayMenuItem> TrayMenu()
    {
        var autostart = AutostartService.IsEnabled;
        return new[]
        {
            new TrayMenuItem(Loc.T(_hiddenByUser ? "tray.show" : "tray.hide"), () => SetHiddenByUser(!_hiddenByUser)),
            new TrayMenuItem(Loc.T("menu.settings"), () =>
            {
                SetHiddenByUser(false);
                OpenSettings();
            }),
            TrayMenuItem.Line,
            new TrayMenuItem(Loc.T("menu.autostart"), () => AutostartService.SetEnabled(!autostart), Checked: autostart),
            TrayMenuItem.Line,
            new TrayMenuItem(Loc.T("tools.shot"), TakeScreenshot),
            new TrayMenuItem(Loc.T(ScreenRecorder.Instance.IsRecording ? "tray.stopRecord" : "tray.record"), ToggleRecording),
            TrayMenuItem.Line,
            new TrayMenuItem(Loc.T("menu.restart"), AppRestart.Run),
            new TrayMenuItem(Loc.T("menu.exit"), () => Application.Current.Shutdown())
        };
    }

    private void SetHiddenByUser(bool hidden)
    {
        if (_hiddenByUser == hidden)
            return;

        _hiddenByUser = hidden;
        if (hidden)
            Collapse(); // заодно закрывает меню и настройки

        SetTargets();
        Refresh();
    }
}
