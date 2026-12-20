using FilterPhone.Core.Policy;
using FilterPhone.Service.Infrastructure;

namespace FilterPhone.Service.Policy;

/// <summary>
/// The light mode's site filtering in Chrome: secure DNS through this PC's own filtering DNS address (no fallback
/// to the provider's DNS), no proxy, and no Incognito or Guest windows (where the picture filter cannot run).
/// Standard Chrome machine policies, each backed up first and restored exactly on uninstall.
/// </summary>
internal static class SecureDnsEnforcer
{
    /// <summary>Sets the light mode's Chrome values. Returns true when something changed (Chrome re-reads it).</summary>
    public static bool Apply(MachineState state, string template)
    {
        ArgumentNullException.ThrowIfNull(state);
        var wanted = MachinePolicies.ChromeLight(template);
        var backups = state.PolicyBackup.Count;
        var changed = false;
        foreach (var v in wanted)
        {
            changed |= ChromeOnlyEnforcer.SetWithBackup(state, v);
        }
        // The VPN mode's own Chrome values (QUIC off for the filtering proxy) go back to what they were.
        foreach (var v in MachinePolicies.Chrome.Where(c => wanted.All(w => w.Name != c.Name)))
        {
            ChromeOnlyEnforcer.RestoreValue(state, v);
        }
        if (changed || state.PolicyBackup.Count != backups)
        {
            state.Save();       // only when something changed: this runs every few seconds
        }
        return changed;
    }

    /// <summary>Chrome's policies are exactly the light mode's for this address.</summary>
    public static bool Applied(string? template) =>
        template is not null && ChromeOnlyEnforcer.AllSet(MachinePolicies.ChromeLight(template));
}
