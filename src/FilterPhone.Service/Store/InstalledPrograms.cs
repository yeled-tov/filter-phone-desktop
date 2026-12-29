using FilterPhone.Core.Store;
using Microsoft.Win32;

namespace FilterPhone.Service.Store;

/// <summary>What is in Windows' own list of installed programs (the one in Settings → Apps), for all users of the PC.</summary>
internal static class InstalledPrograms
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>The installed version ("" when Windows does not know it), or null when the program is not installed.</summary>
    public static string? VersionOf(ProgramSource program)
    {
        ArgumentNullException.ThrowIfNull(program);
        string? found = null;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var list = machine.OpenSubKey(Uninstall);
            foreach (var id in list?.GetSubKeyNames() ?? [])
            {
                using var entry = list!.OpenSubKey(id);
                if (entry?.GetValue("DisplayName") is string name && entry.GetValue("SystemComponent") is not 1
                    && program.InstalledAs.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
                {
                    var version = entry.GetValue("DisplayVersion") as string ?? string.Empty;
                    if (found is null || StoreReleases.IsNewer(version, found))
                    {
                        found = version;
                    }
                }
            }
        }
        return found;
    }
}
