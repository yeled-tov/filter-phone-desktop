using System.Globalization;
using Microsoft.Win32;
using RegistryValueKind = Microsoft.Win32.RegistryValueKind;

namespace FilterPhone.Service.Policy;

/// <summary>
/// A Chrome machine policy that is a list. Chrome reads it as numbered values (1, 2, 3, …) up to the first gap, so an
/// entry is added at the end, and on removal the entries before it are re-packed. Only the entries asked for are ever
/// touched; anyone else's stay as they are.
/// </summary>
internal static class ChromeListPolicy
{
    /// <summary>The entries as Chrome reads them: "1", "2", … up to the first missing number.</summary>
    public static List<string> Read(string path)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        var list = new List<string>();
        for (var i = 1; key?.GetValue(Name(i)) is string entry; i++)
        {
            list.Add(entry);
        }
        return list;
    }

    public static void Append(string path, string entry)
    {
        var count = Read(path).Count;
        using var key = Registry.LocalMachine.CreateSubKey(path, writable: true);
        key.SetValue(Name(count + 1), entry, RegistryValueKind.String);
    }

    /// <summary>Removes the matching entries and re-packs the list; an empty list key is deleted. True when it changed.</summary>
    public static bool Remove(string path, Predicate<string> match)
    {
        var entries = Read(path);
        var remaining = entries.Where(e => !match(e)).ToList();
        var changed = remaining.Count != entries.Count;
        using (var key = Registry.LocalMachine.OpenSubKey(path, writable: true))
        {
            if (key is not null && changed)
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
        using (var list = Registry.LocalMachine.OpenSubKey(path))
        {
            if (list is null || list.ValueCount > 0 || list.SubKeyCount > 0)
            {
                return changed;
            }
        }
        Registry.LocalMachine.DeleteSubKey(path, throwOnMissingSubKey: false);
        return changed;
    }

    private static string Name(int i) => i.ToString(CultureInfo.InvariantCulture);
}
