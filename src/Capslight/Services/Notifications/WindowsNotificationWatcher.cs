using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Capslight.Core;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace Capslight.Services;

public enum WindowsNotificationStatus
{
    /// <summary>Ещё не запускали.</summary>
    Unknown,

    /// <summary>Нет удостоверения пакета: нужен Install-NotificationAccess.ps1.</summary>
    NoIdentity,

    /// <summary>Удостоверение есть, но пользователь не разрешил доступ к уведомлениям.</summary>
    NeedsAccess,

    Active,
    Error
}

/// <summary>
/// Центр уведомлений Windows отдаёт чужие уведомления только программам с удостоверением пакета.
/// Событий для обычных приложений нет, поэтому список забирается раз в пару секунд.
/// </summary>
public sealed class WindowsNotificationWatcher : IDisposable
{
    private readonly Action<Toast> _post;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly HashSet<uint> _seen = new();
    private readonly Dictionary<string, ImageSource?> _logos = new();

    private UserNotificationListener? _listener;
    private bool _primed;
    private bool _busy;
    private bool _disposed;

    public WindowsNotificationWatcher(Action<Toast> post, AppSettings settings)
    {
        _post = post;
        _settings = settings;
        _timer.Tick += (_, _) => _ = PollAsync();
    }

    /// <summary>Нужно настройкам, чтобы подсказать, что делать дальше.</summary>
    public static WindowsNotificationStatus Status { get; private set; } = WindowsNotificationStatus.Unknown;

    public Task StartAsync()
    {
        if (!PackageIdentity.Has)
        {
            Status = WindowsNotificationStatus.NoIdentity;
            Log.Write("Уведомления Windows: у программы нет удостоверения пакета, центр уведомлений недоступен");
            return Task.CompletedTask;
        }

        return RequestAccessAsync();
    }

    private async Task RequestAccessAsync()
    {
        try
        {
            // Получение слушателя и проверка прав могут задержать поток окна при первом обращении к WinRT.
            var (listener, access) = await Task.Run(() =>
            {
                var current = UserNotificationListener.Current;
                return (current, current.GetAccessStatus());
            });
            if (_disposed)
                return;

            // Только системный запрос разрешения требует потока интерфейса.
            if (access == UserNotificationListenerAccessStatus.Unspecified)
                access = await listener.RequestAccessAsync();
            if (_disposed)
                return;

            _listener = listener;
            Status = access == UserNotificationListenerAccessStatus.Allowed
                ? WindowsNotificationStatus.Active
                : WindowsNotificationStatus.NeedsAccess;
        }
        catch (Exception ex)
        {
            if (_disposed)
                return;
            Status = WindowsNotificationStatus.Error;
            Log.Write(ex, "WindowsNotificationWatcher.Start");
            return;
        }

        // Опрос идёт и без доступа: стоит разрешить его в параметрах Windows, и уведомления сразу пойдут.
        _timer.Start();
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        if (_disposed || _busy || _listener == null)
            return;

        _busy = true;
        try
        {
            if (_listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed)
            {
                Status = WindowsNotificationStatus.NeedsAccess;
                _primed = false; // после выдачи доступа не заливаем остров накопившимся
                return;
            }

            if (Status != WindowsNotificationStatus.Active)
                Log.Write("Уведомления Windows: доступ к центру уведомлений есть, читаем его");

            Status = WindowsNotificationStatus.Active;

            var current = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            if (_disposed)
                return;
            var ids = new HashSet<uint>();

            foreach (var notification in current)
            {
                ids.Add(notification.Id);

                if (!_seen.Add(notification.Id) || !_primed)
                    continue;

                await ShowAsync(notification);
            }

            _seen.IntersectWith(ids); // убранные из центра уведомлений забываем
            _primed = true;
        }
        catch (Exception ex)
        {
            Log.Write(ex, "WindowsNotificationWatcher.Poll");
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task ShowAsync(UserNotification notification)
    {
        try
        {
            var app = notification.AppInfo?.DisplayInfo?.DisplayName ?? string.Empty;

            var binding = notification.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
            var texts = binding?.GetTextElements()
                .Select(t => t.Text)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList() ?? new List<string>();

            Log.Write($"Уведомление Windows (центр уведомлений): приложение \"{app}\", {MessengerToasts.Describe(texts)}");

            var kind = MessengerToasts.Detect(app, texts);
            if (!MessengerToasts.Wanted(kind, _settings))
                return;

            var logo = await LogoAsync(notification);
            if (_disposed)
                return;
            var toast = MessengerToasts.Create(app, texts, logo, _settings);
            if (toast != null && !MessengerToasts.IsDuplicate(toast))
                _post(toast);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "WindowsNotificationWatcher.Show");
        }
    }

    // Значок запоминается: декодировать его на каждое уведомление дорого.
    private async Task<ImageSource?> LogoAsync(UserNotification notification)
    {
        var id = notification.AppInfo?.AppUserModelId ?? string.Empty;
        if (_logos.TryGetValue(id, out var cached))
            return cached;

        ImageSource? image = null;
        try
        {
            var reference = notification.AppInfo?.DisplayInfo?.GetLogo(new Windows.Foundation.Size(48, 48));
            if (reference != null)
            {
                using var raStream = await reference.OpenReadAsync();
                using var source = raStream.AsStreamForRead();
                var memory = new MemoryStream();
                await source.CopyToAsync(memory);
                memory.Position = 0;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = memory;
                bitmap.EndInit();
                bitmap.Freeze();
                image = bitmap;
            }
        }
        catch
        {
            // без значка карточка покажет колокольчик
        }

        _logos[id] = image;
        return image;
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }
}
