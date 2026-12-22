using FilterPhone.Core.Policy;
using FilterPhone.Service.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace FilterPhone.Service.Policy;

/// <summary>
/// Ad blocking in Chrome: while the dashboard has it on (the default), Chrome policy installs AdBlocker Ultimate from
/// the Chrome Web Store. The user cannot remove it, but manages it from its own button in Chrome — for example turning
/// it off for one site. It blocks inside the page (DNS blocking could not exempt a single site); FilterPhone's picture
/// filter works the same whether ads are blocked or not.
///
/// We only ever remove what we added: an extension force-installed by someone else is left alone.
/// </summary>
internal static class AdBlockEnforcer
{
    public const string ExtensionId = "ohahllgiabjaoigichmmfljhkcfikeof";       // AdBlocker Ultimate (Chrome Web Store)

    /// <summary>uBlock Origin Lite, which versions up to 0.9 installed; replaced by <see cref="ExtensionId"/>.</summary>
    public const string OldExtensionId = "ddkjiahejlhfcafbddmgiahcphecmpfh";
    public const string OldExtensionKey = MachinePolicies.ChromeKey + @"\3rdparty\extensions\" + OldExtensionId;

    /// <summary>Makes Chrome match the dashboard. Returns true when Chrome's policy changed; run each tick.</summary>
    public static bool Apply(MachineState state, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(log);
        if (!Choices.BlockAds)
        {
            var removed = RemoveAll(state);
            if (removed)
            {
                log.LogInformation("Ad blocking in Chrome is off");
            }
            return removed;
        }
        var changed = state.AdBlockForcelistOwned && RemoveOld();
        if (!ChromeForcelist.Add(ExtensionId))
        {
            return changed;
        }
        state.AdBlockForcelistOwned = true;
        state.Save();
        log.LogInformation("Ad blocking in Chrome is on");
        return true;
    }

    /// <summary>
    /// Removes the extension, if we added it (pause, or turned off in the dashboard). With <paramref name="force"/>
    /// (uninstall) also when the state file was lost, so the uninstall never leaves it behind.
    /// </summary>
    public static bool RemoveAll(MachineState state, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.AdBlockForcelistOwned && !force)
        {
            return false;
        }
        var changed = RemoveOld() | ChromeForcelist.Remove(ExtensionId);
        state.AdBlockForcelistOwned = false;
        state.Save();
        return changed;
    }

    private static bool RemoveOld()
    {
        Registry.LocalMachine.DeleteSubKeyTree(OldExtensionKey, throwOnMissingSubKey: false);
        return ChromeForcelist.Remove(OldExtensionId);
    }
}
