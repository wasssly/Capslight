using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using Capslight.Core;

namespace Capslight.Services.Updates;

internal enum UpdatePhase
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Installing,
    Failed
}

/// <summary>
/// Обновление Capslight одним exe: проверка релизов GitHub в фоне и по кнопке, скачивание с проверкой SHA-256,
/// подмена Capslight.exe и перезапуск. Состояние читает страница «Обновления» в настройках.
/// </summary>
internal static class UpdateService
{
    public const string AfterUpdateArgument = "--after-update";

    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);

    private static readonly string UpdatesFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Capslight", "Updates");

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Lazy<HttpClient> Http = new(() => UpdateCore.CreateClient(UpdateCore.CurrentVersion()));

    private static string? _toastedVersion;

    public static string CurrentVersion { get; } = UpdateCore.CurrentVersion();

    public static UpdatePhase Phase { get; private set; } = UpdatePhase.Idle;
    public static ReleaseInfo? Available { get; private set; }
    public static string CurrentNotes { get; private set; } = ReadBundledNotes();

    private static string ReadBundledNotes()
    {
        using var stream = typeof(UpdateService).Assembly.GetManifestResourceStream("Capslight.ReleaseNotes");
        if (stream == null)
            return string.Empty;

        using var reader = new StreamReader(stream);
        var notes = reader.ReadToEnd();
        // Локально после сборки другого тега мог остаться файл чужого релиза.
        return notes.Split('\n', 2)[0].TrimEnd() == $"## Что нового в Capslight {CurrentVersion}" ? notes : string.Empty;
    }

    public static int Percent { get; private set; }
    public static UpdateError? Error { get; private set; }

    /// <summary>Устанавливать можно только из опубликованного Capslight.exe, а не из сборки Visual Studio.</summary>
    public static bool CanInstall => UpdateCore.IsPublishedSingleFile(out _);

    public static bool IsBusy => Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Installing;

    /// <summary>Вызывается из любого потока при каждой смене состояния.</summary>
    public static event Action? Changed;

    /// <summary>Убирает файлы прошлого обновления (прежний exe и скачанные файлы).</summary>
    public static void CleanupLeftovers()
    {
        try
        {
            if (UpdateCore.IsPublishedSingleFile(out var exe))
                UpdateCore.CleanupLeftovers(exe, UpdatesFolder);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "UpdateService.CleanupLeftovers");
        }
    }

    /// <summary>Через полминуты после запуска и дальше раз в 12 часов, если включена автоматическая проверка.</summary>
    public static void StartBackground(AppSettings settings, Action<Toast> post)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(StartupDelay);

                while (true)
                {
                    if (settings.UpdateAutoCheck)
                    {
                        await CheckAsync(settings);

                        var release = Available;
                        if (release != null
                            && release.Version != settings.SkippedUpdateVersion
                            && release.Version != _toastedVersion)
                        {
                            _toastedVersion = release.Version;
                            post(new Toast(
                                ToastKind.Good, "Download", Loc.T("update.toast"), $"Capslight {DisplayVersion(release)}",
                                Launch: AppActivator.InternalScheme + "settings/updates", Seconds: 6));
                        }
                    }

                    await Task.Delay(CheckInterval);
                }
            }
            catch (Exception ex)
            {
                Log.Write(ex, "UpdateService.Background");
            }
        });
    }

    public static async Task CheckAsync(AppSettings settings)
    {
        if (!await Gate.WaitAsync(0))
            return;

        try
        {
            Set(UpdatePhase.Checking);

            var releases = await UpdateCore.FetchReleasesAsync(Http.Value, CancellationToken.None);
            if (releases.FirstOrDefault(r => r.Version == CurrentVersion)?.Notes is { Length: > 0 } notes)
                CurrentNotes = notes;
            Available = UpdateCore.SelectUpdate(releases, CurrentVersion, settings.UpdateIncludePreReleases);
            Error = null;
            Set(Available != null ? UpdatePhase.Available : UpdatePhase.UpToDate);
        }
        catch (UpdateException ex)
        {
            Log.Write(ex, "UpdateService.Check");
            Fail(ex.Error);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "UpdateService.Check");
            Fail(UpdateError.Unknown);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task InstallAsync()
    {
        var release = Available;
        if (release == null || !await Gate.WaitAsync(0))
            return;

        try
        {
            if (!UpdateCore.IsPublishedSingleFile(out var exe))
                throw new UpdateException(UpdateError.NotPublished, "Установка работает только из опубликованного Capslight.exe.");

            if (!UpdateCore.TryValidateDownloadUrl(release.DownloadUrl, out var uri))
                throw new UpdateException(UpdateError.Untrusted, "Адрес обновления не входит в список доверенных.");

            if (!UpdateCore.TryParseSha256(release.Sha256, out var hash))
                throw new UpdateException(UpdateError.NoChecksum, "У релиза нет контрольной суммы SHA-256.");

            Percent = 0;
            Set(UpdatePhase.Downloading);

            var progress = new Progress<int>(percent =>
            {
                Percent = percent;
                Changed?.Invoke();
            });

            var downloaded = await Task.Run(() => UpdateCore.DownloadAsync(
                Http.Value, uri, hash, UpdatesFolder, release.Version, progress, CancellationToken.None, release.Archive));

            Set(UpdatePhase.Installing);
            await Task.Run(() => UpdateCore.ApplyUpdate(exe, downloaded, hash));

            Log.Write($"Обновление {CurrentVersion} -> {release.Version} установлено, перезапуск.");

            // Новый экземпляр ждёт, пока этот отпустит мьютекс (см. App.OnStartup).
            Process.Start(new ProcessStartInfo(exe, AfterUpdateArgument) { UseShellExecute = true });
            await Application.Current.Dispatcher.InvokeAsync(() => Application.Current.Shutdown());
        }
        catch (UpdateException ex)
        {
            Log.Write(ex, "UpdateService.Install");
            Fail(ex.Error);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "UpdateService.Install");
            Fail(UpdateError.Unknown);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Не напоминать об этой версии (ручная проверка всё равно её покажет).</summary>
    public static void Skip(AppSettings settings)
    {
        var release = Available;
        if (release == null)
            return;

        settings.SkippedUpdateVersion = release.Version;
        settings.Save();
        Available = null;
        Set(UpdatePhase.Idle);
    }

    /// <summary>Версия для интерфейса: у предварительной сборки вместо «-beta.2» пишется «beta 2».</summary>
    public static string DisplayVersion(string version, bool preRelease = false)
    {
        if (!SemanticVersion.TryParse(version, out var parsed))
            return preRelease ? Loc.T("update.betaVersion", version) : version;

        var core = $"{parsed.Major}.{parsed.Minor}.{parsed.Patch}";
        if (parsed.PreRelease is null)
            return preRelease ? Loc.T("update.betaVersion", core) : core;

        // Номер беты берётся из последней числовой части тега: v1.2.0-beta.3 даёт «1.2.0 beta 3».
        var number = parsed.PreRelease.Split('.').LastOrDefault(part => part.All(char.IsAsciiDigit));
        return number is null ? Loc.T("update.betaVersion", core) : Loc.T("update.betaVersionN", core, number);
    }

    public static string DisplayVersion(ReleaseInfo release) => DisplayVersion(release.Version, release.IsPreRelease);

    public static string StatusText() => Phase switch
    {
        UpdatePhase.Checking => Loc.T("update.checking"),
        UpdatePhase.UpToDate => Loc.T("update.upToDate"),
        UpdatePhase.Available when Available != null => Loc.T("update.available", DisplayVersion(Available)),
        UpdatePhase.Downloading => Loc.T("update.downloading", Percent),
        UpdatePhase.Installing => Loc.T("update.installing"),
        UpdatePhase.Failed => ErrorText(Error),
        _ => Loc.T("update.idle")
    };

    private static string ErrorText(UpdateError? error) => error switch
    {
        UpdateError.Network => Loc.T("update.err.network"),
        UpdateError.RateLimit => Loc.T("update.err.rate"),
        UpdateError.NoChecksum => Loc.T("update.err.noChecksum"),
        UpdateError.Checksum => Loc.T("update.err.checksum"),
        UpdateError.Access => Loc.T("update.err.access"),
        UpdateError.NotPublished => Loc.T("update.err.notPublished"),
        UpdateError.Untrusted => Loc.T("update.err.untrusted"),
        _ => Loc.T("update.err.unknown")
    };

    private static void Fail(UpdateError error)
    {
        Error = error;
        Set(UpdatePhase.Failed);
    }

    private static void Set(UpdatePhase phase)
    {
        Phase = phase;
        Changed?.Invoke();
    }
}
