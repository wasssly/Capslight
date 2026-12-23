using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Скачивает ffmpeg для записи экрана. В программу он не встроен: он слишком большой (около 100 МБ) и распространяется
/// под GPL (кодек x264). Берётся официальная сборка gyan.dev, её контрольная сумма сверяется с опубликованной рядом,
/// в папку настроек кладётся только ffmpeg.exe. Скачивание только по просьбе человека.
/// </summary>
internal static class FfmpegInstaller
{
    public const string ArchiveUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    public static string InstallPath => Path.Combine(AppSettings.SettingsDirectory, "ffmpeg", "ffmpeg.exe");

    /// <summary>Скачать, проверить и распаковать ffmpeg.exe. true: он лежит по <see cref="InstallPath"/>.</summary>
    public static async Task<bool> InstallAsync(CancellationToken cancellation)
    {
        var temp = Path.Combine(Path.GetTempPath(), "capslight-ffmpeg-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Capslight/0.3");

            // Контрольная сумма лежит рядом с архивом: «<sha256 в hex>» (иногда с именем файла после пробела).
            var published = (await http.GetStringAsync(ArchiveUrl + ".sha256", cancellation)).Trim();
            var expected = published.Split(' ', '\t', '\r', '\n')[0].ToLowerInvariant();

            using (var response = await http.GetAsync(ArchiveUrl, HttpCompletionOption.ResponseHeadersRead, cancellation))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(cancellation);
                await using var target = File.Create(temp);
                await source.CopyToAsync(target, cancellation);
            }

            string actual;
            await using (var check = File.OpenRead(temp))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(check, cancellation)).ToLowerInvariant();

            if (expected.Length != 64 || actual != expected)
            {
                Log.Write($"ffmpeg: контрольная сумма не совпала (ждали {expected}, получили {actual}).");
                return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(InstallPath)!);
            using var archive = ZipFile.OpenRead(temp);
            var entry = archive.Entries.FirstOrDefault(item =>
                item.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                Log.Write("ffmpeg: в архиве нет bin/ffmpeg.exe.");
                return false;
            }

            var partial = InstallPath + ".part";
            entry.ExtractToFile(partial, overwrite: true);
            File.Move(partial, InstallPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
                                       or InvalidDataException or TaskCanceledException)
        {
            Log.Write(ex, "FfmpegInstaller.InstallAsync");
            return false;
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
                // временный файл удалит система
            }
        }
    }
}
