using FilterPhone.Core.Policy;

namespace FilterPhone.Service.Policy;

/// <summary>
/// Chrome's machine force-install list (ExtensionInstallForcelist): Chrome installs these extensions from the Chrome
/// Web Store by itself, and the user can neither turn them off nor remove them.
/// </summary>
internal static class ChromeForcelist
{
    public const string Key = MachinePolicies.ChromeKey + @"\ExtensionInstallForcelist";
    public const string StoreUpdateUrl = "https://clients2.google.com/service/update2/crx";

    public static string EntryFor(string extensionId) => extensionId + ";" + StoreUpdateUrl;

    public static List<string> Read() => ChromeListPolicy.Read(Key);

    public static bool Contains(string extensionId) => Read().Any(e => IsEntryOf(e, extensionId));

    /// <summary>Adds the extension (from the Chrome Web Store) at the end. Returns true when it was added now.</summary>
    public static bool Add(string extensionId)
    {
        if (Contains(extensionId))
        {
            return false;
        }
        ChromeListPolicy.Append(Key, EntryFor(extensionId));
        return true;
    }

    public static bool Remove(string extensionId) => ChromeListPolicy.Remove(Key, e => IsEntryOf(e, extensionId));

    public static bool IsEntryOf(string entry, string extensionId) =>
        entry.Equals(extensionId, StringComparison.OrdinalIgnoreCase)
        || entry.StartsWith(extensionId + ";", StringComparison.OrdinalIgnoreCase);
}
