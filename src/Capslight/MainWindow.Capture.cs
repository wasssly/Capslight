using System.Windows;
using Capslight.Activities.Notifications;
using Capslight.Controls;
using Capslight.Core;
using Capslight.Services;

namespace Capslight;

// Снимок экрана и запись экрана по команде из плиток, меню трея или внутренних адресов «capslight:screenshot» и «capslight:record».
public partial class MainWindow
{
    private bool _hiddenForCapture;

    // Остров прячется на время снимка, чтобы не попасть на него самого.
    private async void TakeScreenshot()
    {
        if (_hiddenForCapture)
            return;

        _hiddenForCapture = true;
        Collapse();

        // Остров успевает уехать за верхний край экрана; при «Снизить движение» уходит сразу, но запас не мешает.
        await Task.Delay(Motion.Reduced ? 120 : 450);

        string? path;
        bool copied;
        try
        {
            path = ScreenCapture.Screenshot(_settings.CaptureArea, out copied);
        }
        finally
        {
            _hiddenForCapture = false;
            SetTargets();
            Refresh();
        }

        var toast = path != null
            ? new Toast(ToastKind.Good, "Camera", Loc.T("shot.saved"), Loc.T(copied ? "shot.detail" : "shot.fileOnly"), Seconds: 4, Launch: path)
            : new Toast(ToastKind.Warning, "Camera", Loc.T("shot.failed"), Seconds: 5);
        _activities.Find<NotificationActivity>()?.Post(toast);
    }

    private void ToggleRecording()
    {
        var recorder = ScreenRecorder.Instance;
        if (recorder.IsRecording)
        {
            recorder.Stop();
            return;
        }

        recorder.RecordAudio = _settings.RecordAudio;
        if (recorder.Start(_settings.CaptureArea))
            return;
        if (ScreenRecorder.FindFfmpeg() == null)
            OfferFfmpeg();
        else
            _activities.Find<NotificationActivity>()?.Post(new Toast(ToastKind.Warning, "Record",
                Loc.T("record.failed"), Loc.T("record.failedDetail"), Seconds: 8));
    }

    private bool _ffmpegDownloading;

    // ffmpeg не встроен в программу (около 100 МБ, лицензия GPL): по согласию человека скачивается официальная сборка.
    private async void OfferFfmpeg()
    {
        if (_ffmpegDownloading)
            return;

        var answer = MessageBox.Show(Loc.T("record.askDownload"), "Capslight", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        _ffmpegDownloading = true;
        var notifications = _activities.Find<NotificationActivity>();
        notifications?.Post(new Toast(ToastKind.Neutral, "Record", Loc.T("record.downloading"), Seconds: 4, Remember: false));

        var installed = await FfmpegInstaller.InstallAsync(CancellationToken.None);
        _ffmpegDownloading = false;

        notifications?.Post(installed
            ? new Toast(ToastKind.Good, "Record", Loc.T("record.ffmpegReady"), Loc.T("record.ffmpegReadyDetail"), Seconds: 6)
            : new Toast(ToastKind.Warning, "Record", Loc.T("record.ffmpegFailed"), Loc.T("record.ffmpegFailedDetail"), Seconds: 8));
    }
}
