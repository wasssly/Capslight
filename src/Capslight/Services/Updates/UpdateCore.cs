using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Capslight.Services.Updates;

internal enum UpdateError
{
    Network,
    RateLimit,
    NoChecksum,
    Checksum,
    Access,
    NotPublished,
    Untrusted,
    Unknown
}

internal sealed class UpdateException : Exception
{
    public UpdateException(UpdateError error, string message, Exception? inner = null) : base(message, inner)
    {
        Error = error;
    }

    public UpdateError Error { get; }
}

/// <summary>Релиз GitHub с файлом Capslight.exe. DownloadUrl и Sha256 пусты, если файла или его контрольной суммы нет.</summary>
internal sealed record ReleaseInfo(
    string Version, bool IsPreRelease, string PageUrl, string Notes, string? DownloadUrl, string? Sha256, long Size,
    UpdateArchive? Archive = null);

internal sealed record UpdateArchive(Uri Url, byte[] Hash);

/// <summary>
/// Логика обновления без интерфейса: список релизов GitHub, выбор новой версии, скачивание с проверкой SHA-256
/// и подмена exe. Обновление одним файлом: Capslight.exe из релиза, без установщика, Velopack и MSI.
/// </summary>
internal static class UpdateCore
{
    public const string Owner = "wasssly";
    public const string Repo = "Capslight";
    public const string AssetName = "Capslight.exe";

    private const long MaxBytes = 400L * 1024 * 1024;
    private const int DownloadAttempts = 3;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(90);

    private static readonly Regex AssetPattern = new(
        @"^Capslight[A-Za-z0-9._-]*\.exe$", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Версия из метаданных сборки (в релизе её задаёт тег); без служебной части после «+».</summary>
    public static string CurrentVersion()
    {
        var assembly = typeof(UpdateCore).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (SemanticVersion.TryParse(informational, out var version))
            return version.ToString();

        var plain = assembly.GetName().Version;
        return plain is null ? "0.0.0" : $"{plain.Major}.{plain.Minor}.{Math.Max(plain.Build, 0)}";
    }

    public static HttpClient CreateClient(string currentVersion)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        // GitHub API требует User-Agent.
        if (!client.DefaultRequestHeaders.UserAgent.TryParseAdd($"Capslight/{currentVersion}"))
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Capslight", "1.0"));

        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static async Task<IReadOnlyList<ReleaseInfo>> FetchReleasesAsync(
        HttpClient client, CancellationToken ct, string? url = null)
    {
        url ??= $"https://api.github.com/repos/{Owner}/{Repo}/releases?per_page=30";

        try
        {
            using var response = await client.GetAsync(url, ct);

            // Без токена GitHub пускает 60 запросов в час с одного адреса и после этого отвечает 403 или 429.
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateException(UpdateError.RateLimit, $"GitHub API ответил {(int)response.StatusCode}.");

            if (!response.IsSuccessStatusCode)
                throw new UpdateException(UpdateError.Network, $"GitHub API ответил {(int)response.StatusCode}.");

            return ParseReleases(await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateException(UpdateError.Network, ex.Message, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new UpdateException(UpdateError.Network, "GitHub не ответил вовремя.", ex);
        }
        catch (JsonException ex)
        {
            throw new UpdateException(UpdateError.Unknown, "GitHub вернул неожиданный ответ.", ex);
        }
    }

    public static IReadOnlyList<ReleaseInfo> ParseReleases(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("Ожидался список релизов.");

        var list = new List<ReleaseInfo>();
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object || GetBool(release, "draft"))
                continue;

            var tag = GetString(release, "tag_name");
            if (!SemanticVersion.TryParse(tag, out var version))
                continue;

            var pageUrl = GetString(release, "html_url") ?? string.Empty;
            if (!IsTrustedReleasePage(pageUrl))
                pageUrl = string.Empty;

            string? downloadUrl = null;
            string? sha256 = null;
            long size = 0;
            UpdateArchive? archive = null;

            if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                var asset = FindAsset(assets);
                if (asset is { } found)
                {
                    downloadUrl = GetString(found, "browser_download_url");
                    if (TryParseSha256(GetString(found, "digest"), out var hash))
                        sha256 = Convert.ToHexString(hash).ToLowerInvariant();

                    if (found.TryGetProperty("size", out var sizeElement) && sizeElement.ValueKind == JsonValueKind.Number && sizeElement.TryGetInt64(out var bytes))
                        size = bytes;

                    if (sha256 != null && size is > 0 and <= MaxBytes && GetString(found, "name") == AssetName)
                        archive = FindArchive(assets, version.ToString(), size);
                }
            }

            list.Add(new ReleaseInfo(
                version.ToString(),
                GetBool(release, "prerelease") || version.PreRelease is not null,
                pageUrl,
                GetString(release, "body") ?? string.Empty,
                downloadUrl,
                sha256,
                size, archive));
        }

        return list;
    }

    private static UpdateArchive? FindArchive(JsonElement assets, string version, long exeSize)
    {
        foreach (var asset in assets.EnumerateArray())
        {
            var name = GetString(asset, "name");
            if (name != $"Capslight-v{version}-win-x64.zip" && name != "Capslight-win-x64.zip")
                continue;

            if (asset.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number &&
                size.TryGetInt64(out var bytes) && bytes > 0 && bytes < exeSize &&
                TryParseSha256(GetString(asset, "digest"), out var digest) &&
                TryValidateDownloadUrl(GetString(asset, "browser_download_url"), out var url) &&
                url.AbsolutePath.EndsWith("/" + name, StringComparison.Ordinal))
                return new UpdateArchive(url, digest);
        }

        return null;
    }

    private static JsonElement? FindAsset(JsonElement assets)
    {
        JsonElement? fallback = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = GetString(asset, "name");
            if (name is null)
                continue;

            if (name.Equals(AssetName, StringComparison.OrdinalIgnoreCase))
                return asset;

            if (fallback is null && AssetPattern.IsMatch(name))
                fallback = asset;
        }

        return fallback;
    }

    /// <summary>
    /// Самый новый релиз выше текущей версии, у которого есть exe. Предварительные версии берутся, если они разрешены
    /// в настройках или если уже запущена предварительная версия: бета-тестер остаётся на ветке бета до стабильного релиза.
    /// </summary>
    public static ReleaseInfo? SelectUpdate(IEnumerable<ReleaseInfo> releases, string current, bool includePreReleases)
    {
        if (!SemanticVersion.TryParse(current, out var currentVersion))
            return null;

        var acceptPre = includePreReleases || currentVersion.PreRelease is not null;
        ReleaseInfo? best = null;
        SemanticVersion bestVersion = default;

        foreach (var release in releases)
        {
            if (release.DownloadUrl is null || !SemanticVersion.TryParse(release.Version, out var version))
                continue;

            if (release.IsPreRelease && !acceptPre)
                continue;

            if (version.CompareTo(currentVersion) <= 0)
                continue;

            if (best is null || version.CompareTo(bestVersion) > 0)
            {
                best = release;
                bestVersion = version;
            }
        }

        return best;
    }

    private static bool IsTrustedReleasePage(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.StartsWith($"/{Owner}/{Repo}/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Скачивать можно только с release-файлов этого репозитория на github.com по HTTPS.</summary>
    public static bool TryValidateDownloadUrl(string? value, out Uri uri)
    {
        uri = null!;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps
            || !parsed.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || !parsed.AbsolutePath.StartsWith($"/{Owner}/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase))
            return false;

        uri = parsed;
        return true;
    }

    public static bool TryParseSha256(string? value, out byte[] hash)
    {
        hash = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(value))
            return false;

        const string prefix = "sha256:";
        var hex = value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? value[prefix.Length..] : value;
        if (hex.Length != 64)
            return false;

        try
        {
            hash = Convert.FromHexString(hex);
            return hash.Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Скачивает exe в папку folder и возвращает путь к файлу, только если SHA-256 совпала с опубликованной в релизе.
    /// Оборванную загрузку повторяет до трёх раз; адрес уже должен быть проверен через TryValidateDownloadUrl.
    /// </summary>
    public static async Task<string> DownloadAsync(
        HttpClient client, Uri uri, byte[] expectedHash, string folder, string version,
        IProgress<int>? progress, CancellationToken ct, UpdateArchive? archive = null)
    {
        if (!TryValidateDownloadUrl(uri.AbsoluteUri, out _) ||
            (archive != null && !TryValidateDownloadUrl(archive.Url.AbsoluteUri, out _)))
            throw new UpdateException(UpdateError.Untrusted, "Недопустимый адрес обновления.");

        Exception? last = null;
        for (var attempt = 1; attempt <= DownloadAttempts; attempt++)
        {
            try
            {
                return await DownloadOnceAsync(client, uri, expectedHash, folder, version, progress, ct, archive);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (IsRetryable(ex))
            {
                last = ex;
                if (attempt == DownloadAttempts)
                    break;

                progress?.Report(0);
                await Task.Delay(TimeSpan.FromMilliseconds(750 * attempt), ct);
            }
        }

        throw new UpdateException(UpdateError.Network, "Не удалось скачать обновление.", last);
    }

    private static async Task<string> DownloadOnceAsync(
        HttpClient client, Uri uri, byte[] expectedHash, string folder, string version,
        IProgress<int>? progress, CancellationToken ct, UpdateArchive? archive)
    {
        Directory.CreateDirectory(folder);
        var safeVersion = new string(version.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-').ToArray());
        var finalPath = Path.Combine(folder, $"Capslight-{safeVersion}.exe");
        var partPath = finalPath + ".part";
        var downloadPath = archive == null ? partPath : finalPath + ".zip.part";
        var completed = false;

        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var response = await client.GetAsync(archive?.Url ?? uri, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength;
            if (total is > MaxBytes)
                throw new InvalidDataException("Файл обновления слишком большой.");

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await using (var file = new FileStream(downloadPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long received = 0;
                var lastPercent = -1;

                while (true)
                {
                    // Медленная загрузка допустима, пока идут байты; обрываем только полное молчание.
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    idle.CancelAfter(IdleTimeout);

                    int read;
                    try
                    {
                        read = await stream.ReadAsync(buffer, idle.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new IOException("Загрузка не получала данных больше 90 секунд.");
                    }

                    if (read == 0)
                        break;

                    received += read;
                    if (received > MaxBytes)
                        throw new InvalidDataException("Файл обновления слишком большой.");

                    sha.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);

                    if (total is > 0)
                    {
                        var percent = (int)Math.Min(99, received * 100 / total.Value);
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            progress?.Report(percent);
                        }
                    }
                }

                if (total is > 0 && received != total.Value)
                    throw new IOException("Загрузка оборвалась раньше времени.");
            }

            if (!CryptographicOperations.FixedTimeEquals(sha.GetHashAndReset(), archive?.Hash ?? expectedHash))
                throw new UpdateException(UpdateError.Checksum, "Контрольная сумма файла не совпала с опубликованной в релизе.");

            if (archive != null)
                await Task.Run(() => ExtractVerifiedExe(downloadPath, partPath, expectedHash, ct), ct);

            File.Move(partPath, finalPath, overwrite: true);
            completed = true;
            progress?.Report(100);
            return finalPath;
        }
        finally
        {
            if (archive != null)
                TryDelete(downloadPath);
            if (!completed)
                TryDelete(partPath);
        }
    }

    private static void ExtractVerifiedExe(string zipPath, string destination, byte[] expectedHash, CancellationToken ct)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var files = zip.Entries.Where(entry => entry.FullName == AssetName).Take(2).ToArray();
            if (files.Length != 1 || files[0].Length is <= 0 or > MaxBytes)
                throw new InvalidDataException();

            // Имя файла задаёт приложение. Скрипты и остальные записи архива не извлекаются.
            using var source = files[0].Open();
            using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = source.Read(buffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (output.Length + read > files[0].Length)
                        throw new InvalidDataException();
                    output.Write(buffer, 0, read);
                }
                if (output.Length != files[0].Length)
                    throw new InvalidDataException();
            }
            VerifyFile(destination, expectedHash);
        }
        catch (InvalidDataException ex)
        {
            throw new UpdateException(UpdateError.Checksum, "Повреждён архив обновления.", ex);
        }
    }

    private static bool IsRetryable(Exception ex) =>
        ex is IOException
        || ex is HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError };

    /// <summary>Запущен ли опубликованный Capslight.exe одним файлом (а не сборка из Visual Studio с .dll рядом).</summary>
    public static bool IsPublishedSingleFile(out string exePath)
    {
        exePath = Environment.ProcessPath ?? string.Empty;
        if (exePath.Length == 0 || !File.Exists(exePath))
            return false;

        if (!Path.GetFileName(exePath).Equals(AssetName, StringComparison.OrdinalIgnoreCase))
            return false;

        var folder = Path.GetDirectoryName(exePath);
        return folder is not null && !File.Exists(Path.Combine(folder, "Capslight.dll"));
    }

    /// <summary>
    /// Подменяет работающий exe. Windows разрешает переименовать запущенный файл, поэтому: новый файл копируется рядом
    /// и перепроверяется, старый становится .old, новый встаёт на его место; при ошибке всё возвращается обратно.
    /// </summary>
    public static void ApplyUpdate(string currentExe, string downloadedExe, byte[] expectedHash)
    {
        var staged = currentExe + ".new";
        var old = currentExe + ".old";

        try
        {
            File.Copy(downloadedExe, staged, overwrite: true);
            VerifyFile(staged, expectedHash);

            TryDelete(old);
            File.Move(currentExe, old);

            try
            {
                File.Move(staged, currentExe);
            }
            catch
            {
                try
                {
                    File.Move(old, currentExe, overwrite: true);
                }
                catch
                {
                    // вернуть не удалось: останется .old, пользователь увидит ошибку
                }

                throw;
            }
        }
        catch (UpdateException)
        {
            TryDelete(staged);
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            TryDelete(staged);
            throw new UpdateException(UpdateError.Access, "Нет доступа на запись в папку программы.", ex);
        }
    }

    public static void VerifyFile(string path, byte[] expectedHash)
    {
        using var stream = File.OpenRead(path);
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), expectedHash))
            throw new UpdateException(UpdateError.Checksum, "Файл обновления не прошёл проверку SHA-256.");
    }

    /// <summary>После обновления убирает прежний exe (.old), недокопированный (.new) и скачанные файлы.</summary>
    public static void CleanupLeftovers(string currentExe, string updatesFolder)
    {
        TryDelete(currentExe + ".old");
        TryDelete(currentExe + ".new");

        try
        {
            if (!Directory.Exists(updatesFolder))
                return;

            foreach (var file in Directory.EnumerateFiles(updatesFolder, "Capslight-*.exe*"))
                TryDelete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // уборка не критична
        }
    }

    internal static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // файл может быть занят: уберём при следующем запуске
        }
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool GetBool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
