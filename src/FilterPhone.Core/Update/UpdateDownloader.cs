using System.Security.Cryptography;

namespace FilterPhone.Core.Update;

/// <summary>
/// "Update now" in the program: reads the update feed, downloads the installer and checks it. Runs as the signed-in
/// user, never elevated; only the finished, checked file is started, and Windows asks for an administrator then.
/// </summary>
public sealed class UpdateDownloader(HttpMessageHandler? handler = null, Uri? feed = null) : IDisposable
{
    public const string FileName = "FilterPhone-Desktop-Setup.exe";
    private const long MaxBytes = 600L * 1024 * 1024;

    /// <summary>
    /// What the installer is started with: progress only, no questions, and at the end the program opens again in this
    /// Windows session.
    /// </summary>
    public static string InstallerArguments(int session) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"/SILENT /SUPPRESSMSGBOXES /NORESTART /REOPEN={session}");

    private readonly Uri _feed = feed ?? new Uri(ProductConfig.UpdateManifestUrl);
    private readonly HttpClient _http = NewClient(handler);

    /// <summary>The newest version, or null when the feed is missing, malformed or points somewhere else.</summary>
    public async Task<UpdateManifest?> FindAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.GetAsync(_feed, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, timeout.Token).ConfigureAwait(false);
        var manifest = UpdateManifest.Parse(System.Text.Encoding.UTF8.GetString(buffer, 0, length));
        return manifest is not null && manifest.IsFrom(_feed) ? manifest : null;
    }

    /// <summary>
    /// Downloads the installer into <paramref name="folder"/> and returns it open for reading, so nothing can replace the
    /// checked file until it was started: keep it open until then. Throws InvalidDataException when the file is not the
    /// one the feed describes.
    /// </summary>
    public async Task<FileStream> DownloadAsync(UpdateManifest manifest, string folder, IProgress<double>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName);
        using (var response = await _http.GetAsync(manifest.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var from = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var to = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[128 * 1024];
            long done = 0;
            while (await from.ReadAsync(buffer, ct).ConfigureAwait(false) is var n and > 0)
            {
                done += n;
                if (done > MaxBytes)
                {
                    throw new InvalidDataException("The update is too large.");
                }
                await to.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                if (total > 0)
                {
                    progress?.Report(Math.Min(1, (double)done / total));
                }
            }
        }
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
            return string.Equals(sha, manifest.Sha256, StringComparison.OrdinalIgnoreCase) ? file
                : throw new InvalidDataException("The downloaded update is not the published one.");
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            File.Delete(path);
            throw;
        }
    }

    public void Dispose() => _http.Dispose();

    private static HttpClient NewClient(HttpMessageHandler? handler)
    {
        var client = new HttpClient(handler ?? new SocketsHttpHandler { MaxAutomaticRedirections = 5, ConnectTimeout = TimeSpan.FromSeconds(20) })
        {
            Timeout = TimeSpan.FromMinutes(30),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FilterPhone-Desktop/" + ProductConfig.Version);
        return client;
    }
}
