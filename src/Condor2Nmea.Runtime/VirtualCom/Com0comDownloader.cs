using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Condor2Nmea.Runtime.VirtualCom;

/// <summary>
/// Downloads the signed com0com 2.2.2.0 package for 64-bit Windows from SourceForge and extracts setup.exe.
/// The package is from 2011 and never changes, so archive and installer are checked against fixed SHA-256 values:
/// a broken download or a modified file is never started.
/// </summary>
public static class Com0comDownloader
{
    /// <summary>SHA-256 of com0com-2.2.2.0-x64-fre-signed.zip.</summary>
    public const string ZipSha256 = "3bc7313e8577774ce78cff4d1c816faf96cfa48c485bbcc5527d4569f7d5e373";

    /// <summary>SHA-256 of setup.exe inside the package.</summary>
    public const string SetupSha256 = "64cf92e5b56f94c1ca14bbbbdcf0cb38b866241c6400e67b5e41c58daec39c12";

    /// <summary>The automatic installation exists only for the x64 package; on 32-bit Windows the user downloads by hand.</summary>
    public static bool IsSupported => Environment.Is64BitOperatingSystem;

    public static string WorkDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Condor2NMEA", "com0com");

    /// <summary>Downloads (or reuses an earlier download), checks and extracts; returns the path of setup.exe.</summary>
    /// <param name="progress">0…1 while downloading.</param>
    public static async Task<string> DownloadSetupAsync(IProgress<double>? progress = null, CancellationToken token = default)
    {
        Directory.CreateDirectory(WorkDirectory);
        var zip = Path.Combine(WorkDirectory, "com0com-2.2.2.0-x64-fre-signed.zip");
        if (!File.Exists(zip) || !HashMatches(await File.ReadAllBytesAsync(zip, token).ConfigureAwait(false), ZipSha256))
        {
            byte[] data;
            try
            {
                data = await DownloadAsync(Com0comManager.DirectDownloadUrlX64, progress, token).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                throw new Com0comException($"Download von SourceForge fehlgeschlagen: {ex.Message}. Ist der PC online?");
            }
            if (!HashMatches(data, ZipSha256))
                throw new Com0comException(
                    "Die heruntergeladene Datei ist nicht das erwartete com0com-Paket (Prüfsumme stimmt nicht). " +
                    "SourceForge liefert manchmal eine Zwischenseite aus. Bitte später erneut versuchen oder das Paket von Hand herunterladen.");
            await File.WriteAllBytesAsync(zip, data, token).ConfigureAwait(false);
        }
        progress?.Report(1);
        return await ExtractSetupAsync(zip, WorkDirectory, token).ConfigureAwait(false);
    }

    /// <summary>Extracts setup.exe from the package and checks it.</summary>
    public static async Task<string> ExtractSetupAsync(string zipPath, string targetDirectory, CancellationToken token = default)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals("setup.exe", StringComparison.OrdinalIgnoreCase))
                    ?? throw new Com0comException("Im com0com-Paket fehlt setup.exe.");
        using var ms = new MemoryStream();
        await using (var s = entry.Open())
            await s.CopyToAsync(ms, token).ConfigureAwait(false);
        var bytes = ms.ToArray();
        if (!HashMatches(bytes, SetupSha256))
            throw new Com0comException("setup.exe im com0com-Paket hat nicht die erwartete Prüfsumme und wird nicht gestartet.");
        var target = Path.Combine(targetDirectory, "com0com-2.2.2.0-setup.exe");
        await File.WriteAllBytesAsync(target, bytes, token).ConfigureAwait(false);
        return target;
    }

    public static bool HashMatches(byte[] data, string sha256Hex) =>
        Convert.ToHexString(SHA256.HashData(data)).Equals(sha256Hex, StringComparison.OrdinalIgnoreCase);

    private static async Task<byte[]> DownloadAsync(string url, IProgress<double>? progress, CancellationToken token)
    {
        // SourceForge redirects to a mirror; a browser user agent would get the HTML download page instead
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Condor2NMEA");
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (total is > 0)
                progress?.Report(Math.Min(0.99, (double)ms.Length / total.Value));
            if (ms.Length > 10 * 1024 * 1024)
                throw new Com0comException("Der Download ist unerwartet groß und wurde abgebrochen.");
        }
        return ms.ToArray();
    }
}
