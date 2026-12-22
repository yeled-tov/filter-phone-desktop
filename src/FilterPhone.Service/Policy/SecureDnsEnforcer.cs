using FilterPhone.Core.Policy;
using FilterPhone.Service.Infrastructure;

namespace FilterPhone.Service.Policy;

/// <summary>
/// Site filtering in Chrome: secure DNS through this PC's own filtering DNS address (no fallback
/// to the provider's DNS), no proxy, and no Incognito or Guest windows (where the picture filter cannot run).
/// Standard Chrome machine policies, each backed up first and restored exactly on uninstall.
/// </summary>
internal static class SecureDnsEnforcer
{
    /// <summary>Sets Chrome's values. Returns true when something changed (Chrome re-reads it).</summary>
    public static bool Apply(MachineState state, string template)
    {
        ArgumentNullException.ThrowIfNull(state);
        var wanted = MachinePolicies.Chrome(template);
        var backups = state.PolicyBackup.Count;
        var changed = false;
        foreach (var v in wanted)
        {
            changed |= ChromeOnlyEnforcer.SetWithBackup(state, v);
        }
        // What only the VPN versions set goes back to what it was.
        foreach (var v in MachinePolicies.RetiredChrome)
        {
            changed |= ChromeOnlyEnforcer.RestoreValue(state, v);
        }
        if (changed || state.PolicyBackup.Count != backups)
        {
            state.Save();       // only when something changed: this runs every few seconds
        }
        return changed;
    }

    /// <summary>Chrome's policies are exactly ours for this address.</summary>
    public static bool Applied(string? template) =>
        template is not null && ChromeOnlyEnforcer.AllSet(MachinePolicies.Chrome(template));
}
