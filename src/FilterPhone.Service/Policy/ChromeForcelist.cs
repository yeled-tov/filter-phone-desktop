using System.Globalization;
using FilterPhone.Core.Policy;
using Microsoft.Win32;
using RegistryValueKind = Microsoft.Win32.RegistryValueKind;

namespace FilterPhone.Service.Policy;

/// <summary>
/// Chrome's machine force-install list (ExtensionInstallForcelist). Chrome reads it as numbered values
/// (1, 2, 3, …) up to the first gap, so an entry is added at the end, and on removal the entries before it are
/// re-packed. Only the given extension's entry is ever touched; anyone else's stay as they are.
/// </summary>
internal static class ChromeForcelist
{
    public const string Key = MachinePolicies.ChromeKey + @"\ExtensionInstallForcelist";
    public const string StoreUpdateUrl = "https://clients2.google.com/service/update2/crx";

    public static string EntryFor(string extensionId) => extensionId + ";" + StoreUpdateUrl;

    /// <summary>The entries as Chrome reads them: "1", "2", … up to the first missing number.</summary>
    public static List<string> Read()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Key);
        var list = new List<string>();
        for (var i = 1; key?.GetValue(Name(i)) is string entry; i++)
        {
            list.Add(entry);
        }
        return list;
    }

    public static bool Contains(string extensionId) => Read().Any(e => IsEntryOf(e, extensionId));

    /// <summary>Adds the extension (from the Chrome Web Store) at the end. Returns true when it was added now.</summary>
    public static bool Add(string extensionId)
    {
        var list = Read();
        if (list.Any(e => IsEntryOf(e, extensionId)))
        {
            return false;
        }
        using var key = Registry.LocalMachine.CreateSubKey(Key, writable: true);
        key.SetValue(Name(list.Count + 1), EntryFor(extensionId), RegistryValueKind.String);
        return true;
    }

    /// <summary>Removes the extension's entry and re-packs the list; an empty list key is deleted.</summary>
    public static void Remove(string extensionId)
    {
        var entries = Read();
        var remaining = entries.Where(e => !IsEntryOf(e, extensionId)).ToList();
        using (var key = Registry.LocalMachine.OpenSubKey(Key, writable: true))
        {
            if (key is not null && remaining.Count != entries.Count)
            {
                // Re-pack only the run Chrome reads (1..n); anything after a pre-existing gap is left as it was.
                for (var i = 1; i <= entries.Count; i++)
                {
                    key.DeleteValue(Name(i), throwOnMissingValue: false);
                }
                for (var i = 0; i < remaining.Count; i++)
                {
                    key.SetValue(Name(i + 1), remaining[i], RegistryValueKind.String);
                }
            }
        }
        // Don't leave an empty force-install list behind (so the Chrome policy key itself can be cleared on uninstall).
        using (var list = Registry.LocalMachine.OpenSubKey(Key))
        {
            if (list is not null && list.ValueCount == 0 && list.SubKeyCount == 0)
            {
                Registry.LocalMachine.DeleteSubKey(Key, throwOnMissingSubKey: false);
            }
        }
    }

    public static bool IsEntryOf(string entry, string extensionId) =>
        entry.Equals(extensionId, StringComparison.OrdinalIgnoreCase)
        || entry.StartsWith(extensionId + ";", StringComparison.OrdinalIgnoreCase);

    private static string Name(int i) => i.ToString(CultureInfo.InvariantCulture);
}
