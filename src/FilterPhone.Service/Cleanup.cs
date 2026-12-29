using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Legacy;
using FilterPhone.Service.Policy;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service;

/// <summary>
/// Restores what this product changed, and nothing else (used by the uninstaller and for recovery).
/// Order matters: whatever can stop browsing goes first, so a failure later never leaves the PC without internet.
/// On an activated PC this needs a removal code from the dashboard first (see RemovalGate).
/// </summary>
internal static class Cleanup
{
    public const int RemovalCodeRequired = 5;

    public static async Task<int> RunAsync(ILoggerFactory loggers, bool restoreInternetOnly)
    {
        var log = loggers.CreateLogger("Cleanup");

        // Restoring internet is ALWAYS allowed: the network lock of the old VPN versions, and the hold on browsing until
        // Chrome has the picture filter. It needs local admin, and while the protection service runs it holds browsing
        // again within seconds if the filter is still missing, so this is no escape from filtering for the PC's users —
        // but it guarantees the PC is never left without internet by a stuck uninstall, an expired code, or an
        // unreachable server. The removal CODE gates removing the protection as a whole (below), never this.
        if (restoreInternetOnly)
        {
            return RestoreInternet(log) == 0 ? 0 : 1;
        }

        if (!RemovalGate.Allowed(MachineState.Load(), DateTimeOffset.UtcNow))
        {
            log.LogWarning("Removal refused: a removal code from the FilterPhone dashboard is required");
            Console.Error.WriteLine("A removal code from FilterPhone is required. Run: FilterPhone.Service.exe --authorize-removal CODE");
            return RemovalCodeRequired;
        }
        var failures = RestoreInternet(log);
        failures += Step(log, "old VPN", () => OldVpn.Remove(log));

        var state = MachineState.Load();
        // Ad blocking (a Chrome policy sub-key) before the browser restriction, so clearing the empty Chrome
        // policy key afterwards finds nothing of ours left under it. force: true removes it even if the state
        // file was lost.
        failures += Step(log, "ad blocking extension", () => AdBlockEnforcer.RemoveAll(state, force: true));
        failures += Step(log, "picture filter extension", () => FilterExtensionEnforcer.RemoveAll(state, force: true));
        failures += Step(log, "sites installed as programs", () => FilterPhone.Service.Store.SiteApps.RemoveAll());
        failures += Step(log, "optional Windows blocks", () => DesktopExtrasEnforcer.RemoveAll(state));
        failures += await StepAsync(log, "browser restriction",
            () => new ChromeOnlyEnforcer(loggers.CreateLogger<ChromeOnlyEnforcer>()).RemoveAsync(state, CancellationToken.None)).ConfigureAwait(false);
        failures += Step(log, "secrets and state", () =>
        {
            SecretStore.DeleteAll();
            foreach (var f in new[] { Paths.StateFile, Paths.AppLockerPolicyFile, Paths.ProbeExecutable, Paths.ArticlesFile })
            {
                if (File.Exists(f))
                {
                    File.Delete(f);
                }
            }
        });
        ChromePolicyRefresh.Notify(log);        // where Windows passes it on, an open Chrome lets go of its settings now
        log.LogInformation("Cleanup finished with {Failures} failed step(s)", failures);
        return failures == 0 ? 0 : 1;
    }

    private static int RestoreInternet(ILogger log)
    {
        var failures = Step(log, "old network lock", OldVpn.RemoveLock)
            + Step(log, "hold on browsing", () => BrowsingHold.Set(hold: false, log));
        ChromePolicyRefresh.Notify(log);
        return failures;
    }

    private static int Step(ILogger log, string name, Action action)
    {
        try
        {
            action();
            log.LogInformation("Removed: {Step}", name);
            return 0;
        }
        catch (Exception e)
        {
            log.LogError(e, "Could not remove: {Step}", name);
            return 1;
        }
    }

    private static async Task<int> StepAsync(ILogger log, string name, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            log.LogInformation("Removed: {Step}", name);
            return 0;
        }
        catch (Exception e)
        {
            log.LogError(e, "Could not remove: {Step}", name);
            return 1;
        }
    }
}
