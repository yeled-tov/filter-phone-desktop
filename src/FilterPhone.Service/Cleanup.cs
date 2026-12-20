using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Network;
using FilterPhone.Service.Policy;
using FilterPhone.Service.Trust;
using FilterPhone.Service.Tunnel;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service;

/// <summary>
/// Restores what this product changed, and nothing else (used by the uninstaller and for recovery).
/// Order matters: the network lock is removed first so a failure later never leaves the PC offline.
/// On an activated PC this needs a removal code from the dashboard first (see RemovalGate).
/// </summary>
internal static class Cleanup
{
    public const int RemovalCodeRequired = 5;

    public static async Task<int> RunAsync(ILoggerFactory loggers, bool networkLockOnly)
    {
        var log = loggers.CreateLogger("Cleanup");

        // Restoring internet (removing the fail-closed network lock) is ALWAYS allowed. It needs local admin, and
        // while the protection service runs it re-applies the lock within seconds, so this is no escape from
        // filtering for the PC's users — but it guarantees the PC is never left permanently offline by a stuck
        // uninstall, an expired code, or an unreachable server. The removal CODE gates removing the protection as a
        // whole (below), never the recovery of connectivity.
        if (networkLockOnly)
        {
            return Step(log, "network lock", WfpKillSwitch.Remove) == 0 ? 0 : 1;
        }

        if (!RemovalGate.Allowed(MachineState.Load(), DateTimeOffset.UtcNow))
        {
            log.LogWarning("Removal refused: a removal code from the FilterPhone dashboard is required");
            Console.Error.WriteLine("A removal code from FilterPhone is required. Run: FilterPhone.Service.exe --authorize-removal CODE");
            return RemovalCodeRequired;
        }
        var failures = 0;

        // Network lock first, so a failure in a later step never leaves the PC offline.
        failures += Step(log, "network lock", WfpKillSwitch.Remove);

        var state = MachineState.Load();
        failures += await StepAsync(log, "tunnel service",
            () => new TunnelController(loggers.CreateLogger<TunnelController>()).UninstallAsync(CancellationToken.None)).ConfigureAwait(false);
        failures += Step(log, "filtering CA",
            () => new TrustStore(loggers.CreateLogger<TrustStore>()).Remove(state.TrustedCaThumbprints));
        // Ad blocking (a Chrome policy sub-key) before the browser restriction, so clearing the empty Chrome
        // policy key afterwards finds nothing of ours left under it. force: true removes it even if the state
        // file was lost.
        failures += Step(log, "ad blocking extension", () => AdBlockEnforcer.RemoveAll(state, force: true));
        failures += Step(log, "picture filter extension", () => FilterExtensionEnforcer.RemoveAll(state, force: true));
        failures += Step(log, "optional Windows blocks", () => DesktopExtrasEnforcer.RemoveAll(state));
        failures += await StepAsync(log, "browser restriction",
            () => new ChromeOnlyEnforcer(loggers.CreateLogger<ChromeOnlyEnforcer>()).RemoveAsync(state, CancellationToken.None)).ConfigureAwait(false);
        failures += Step(log, "secrets and state", () =>
        {
            SecretStore.DeleteAll();
            foreach (var f in new[] { Paths.TunnelConfig, Paths.StateFile, Paths.AppLockerPolicyFile, Paths.ProbeExecutable })
            {
                if (File.Exists(f))
                {
                    File.Delete(f);
                }
            }
        });
        log.LogInformation("Cleanup finished with {Failures} failed step(s)", failures);
        return failures == 0 ? 0 : 1;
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
