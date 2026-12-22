using FilterPhone.Core.Policy;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using RegistryValueKind = Microsoft.Win32.RegistryValueKind;

namespace FilterPhone.Service.Policy;

/// <summary>
/// Until Chrome has the picture filter, Chrome opens no site (its URLBlocklist policy, "*"), so there is no moment of
/// browsing without filtering. Chrome still downloads the filter meanwhile: that is not browsing. A marker in the
/// product's own registry key records that the entry is ours, so it is always taken away again — also when the state
/// file was lost — and an organization's own "*" entry never is.
/// </summary>
internal static class BrowsingHold
{
    public const string Key = MachinePolicies.ChromeKey + @"\URLBlocklist";
    public const string AllSites = "*";
    private const string ProductKey = @"SOFTWARE\FilterPhone Desktop";
    private const string Marker = "BrowsingHeld";

    /// <summary>We are holding browsing now.</summary>
    public static bool Active
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(ProductKey);
            return key?.GetValue(Marker) is 1;
        }
    }

    /// <summary>Holds or releases browsing. Returns true when Chrome's policy changed.</summary>
    public static bool Set(bool hold, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(log);
        return hold ? Hold(log) : Release(log);
    }

    private static bool Hold(ILogger log)
    {
        if (ChromeListPolicy.Read(Key).Contains(AllSites))
        {
            return false;       // already held, by us or by someone else
        }
        using (var product = Registry.LocalMachine.CreateSubKey(ProductKey, writable: true))
        {
            product.SetValue(Marker, 1, RegistryValueKind.DWord);       // first, so a crash in between leaves nothing behind
        }
        ChromeListPolicy.Append(Key, AllSites);
        log.LogInformation("Browsing is held until Chrome has the picture filter");
        return true;
    }

    private static bool Release(ILogger log)
    {
        if (!Active)
        {
            return false;
        }
        var changed = ChromeListPolicy.Remove(Key, e => e == AllSites);
        using (var product = Registry.LocalMachine.OpenSubKey(ProductKey, writable: true))
        {
            product?.DeleteValue(Marker, throwOnMissingValue: false);
        }
        log.LogInformation("Browsing is open");
        return changed;
    }
}
