using FilterPhone.Core;
using FilterPhone.Service.Infrastructure;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service.Policy;

internal enum ChromeInstallResult
{
    AlreadyInstalled,
    Installed,
    NotConsented,
    DownloadFailed,
    NotTrusted,
    InstallFailed,
}

/// <summary>
/// Installs Google Chrome when the PC has none: FilterPhone allows only Chrome, so without it the user would have
/// no browser at all. Google's own offline installer (for all users) is downloaded from Google over HTTPS and runs
/// only if Windows confirms that Google signed it. The administrator agreed to this in the installer.
/// </summary>
internal static class ChromeInstaller
{
    public const string Publisher = "Google LLC";
    public static readonly Uri Source = new("https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise64.msi");

    private const int SuccessRebootInitiated = 1641;
    private const int SuccessRebootRequired = 3010;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(10);

    public static bool Ok(ChromeInstallResult r) => r is ChromeInstallResult.AlreadyInstalled or ChromeInstallResult.Installed;

    public static async Task<ChromeInstallResult> EnsureAsync(ILogger log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (ChromeOnlyEnforcer.FindChrome() is not null)
        {
            return ChromeInstallResult.AlreadyInstalled;
        }
        if (!Consent.ChromeOnly)
        {
            return ChromeInstallResult.NotConsented;
        }
        // Administrators only, so nobody can swap the file between the signature check and the installation.
        var msi = Path.Combine(Paths.Updates, "chrome-" + Guid.NewGuid().ToString("N") + ".msi");
        try
        {
            SecureDirectory.EnsureAll();
            log.LogInformation("Google Chrome is not installed: downloading it from {Host}", Source.Host);
            await DownloadAsync(msi, ct).ConfigureAwait(false);
            if (!SignatureVerifier.IsTrusted(msi, Publisher, out var reason))
            {
                log.LogWarning("The downloaded Chrome installer is not signed by Google ({Reason}); it was not run", reason);
                return ChromeInstallResult.NotTrusted;
            }
            var r = await ProcessRunner.RunAsync(Path.Combine(Paths.System32, "msiexec.exe"),
                ["/i", msi, "/qn", "/norestart"], InstallTimeout, ct).ConfigureAwait(false);
            if (r.ExitCode is not (0 or SuccessRebootInitiated or SuccessRebootRequired) || ChromeOnlyEnforcer.FindChrome() is null)
            {
                log.LogWarning("Google Chrome could not be installed (msiexec {Code})", r.ExitCode);
                return ChromeInstallResult.InstallFailed;
            }
            log.LogInformation("Google Chrome was installed");
            return ChromeInstallResult.Installed;
        }
        catch (Exception e) when (!ct.IsCancellationRequested
                                  && e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Google Chrome could not be downloaded ({Type})", e.GetType().Name);
            return ChromeInstallResult.DownloadFailed;
        }
        catch (Exception e) when (e is TimeoutException or System.ComponentModel.Win32Exception)
        {
            log.LogWarning("Google Chrome could not be installed ({Message})", e.Message);
            return ChromeInstallResult.InstallFailed;
        }
        finally
        {
            Delete(msi);
        }
    }

    /// <summary>Downloads Google's installer to <paramref name="file"/> (HTTPS only, also across redirects).</summary>
    internal static async Task DownloadAsync(string file, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = DownloadTimeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FilterPhone-Desktop/" + ProductConfig.Version);
        // Headers first, then the 100+ MB body straight to the disk; the timeout covers the body through the token.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(DownloadTimeout);
        using var response = await http.GetAsync(Source, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using var fs = File.Create(file);
        await body.CopyToAsync(fs, limit.Token).ConfigureAwait(false);
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
