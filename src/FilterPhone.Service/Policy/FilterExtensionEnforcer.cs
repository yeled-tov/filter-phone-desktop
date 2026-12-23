using FilterPhone.Core;
using FilterPhone.Core.Api;
using FilterPhone.Core.Policy;
using FilterPhone.Service.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using RegistryValueKind = Microsoft.Win32.RegistryValueKind;

namespace FilterPhone.Service.Policy;

/// <summary>
/// The picture filter: FilterPhone's own Chrome extension (extension/ in this repository), installed by
/// Chrome policy from the Chrome Web Store, which filters pictures, videos and sites. Chrome shows it as
/// installed by the organization, and a force-installed extension cannot be turned off or removed by the user.
/// While the dashboard pauses protection the extension stays installed (no 150 MB re-download) and is told to
/// stand down through its managed settings ("paused").
/// </summary>
internal static class FilterExtensionEnforcer
{
    public static string ExtensionId => ProductConfig.FilterExtensionId;

    private static string PolicyKey => MachinePolicies.ChromeKey + @"\3rdparty\extensions\" + ExtensionId + @"\policy";

    private static string ExtensionKey => MachinePolicies.ChromeKey + @"\3rdparty\extensions\" + ExtensionId;

    /// <summary>The extension ID is configured in this build (it is published).</summary>
    public static bool Available => ExtensionId.Length > 0;

    /// <summary>Installs (or keeps) the extension and sets its managed settings. Returns true when something changed.</summary>
    public static bool Apply(MachineState state, bool paused, ChromeFilter filter, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(log);
        if (!Available)
        {
            return false;
        }
        var changed = ChromeForcelist.Add(ExtensionId);
        if (changed)
        {
            log.LogInformation("FilterPhone's picture filter for Chrome is installed by policy ({Id})", ExtensionId);
        }
        if (!state.FilterExtensionOwned)
        {
            state.FilterExtensionOwned = true;
            state.Save();
        }
        using var policy = Registry.LocalMachine.CreateSubKey(PolicyKey, writable: true);
        var want = paused ? 1 : 0;
        if (policy.GetValue("paused") is not int current || current != want)
        {
            policy.SetValue("paused", want, RegistryValueKind.DWord);
            log.LogInformation("Picture filter in Chrome: {State}", paused ? "paused" : "on");
            changed = true;
        }
        if (SetFilter(policy, filter))
        {
            log.LogInformation("Picture filter in Chrome: {Filter}", filter);
            changed = true;
        }
        return changed;
    }

    /// <summary>The dashboard's settings, in the extension's own names (extension/schema.json).</summary>
    private static bool SetFilter(RegistryKey policy, ChromeFilter filter)
    {
        var changed = false;
        if (filter.Level is { } level && policy.GetValue("level") as int? != level)
        {
            policy.SetValue("level", level, RegistryValueKind.DWord);
            changed = true;
        }
        foreach (var (name, value) in filter.Text)
        {
            if (policy.GetValue(name) as string != value)
            {
                policy.SetValue(name, value, RegistryValueKind.String);
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Removes the extension and its settings (uninstall). With <paramref name="force"/>
    /// it also removes the entry when the state file was lost.
    /// </summary>
    public static void RemoveAll(MachineState state, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!Available || (!state.FilterExtensionOwned && !force))
        {
            return;
        }
        ChromeForcelist.Remove(ExtensionId);
        Registry.LocalMachine.DeleteSubKeyTree(ExtensionKey, throwOnMissingSubKey: false);
        DeleteIfEmpty(MachinePolicies.ChromeKey + @"\3rdparty\extensions");
        DeleteIfEmpty(MachinePolicies.ChromeKey + @"\3rdparty");
        state.FilterExtensionOwned = false;
        state.Save();
    }

    /// <summary>
    /// Where Chrome actually installed it: for each Chrome profile on this computer (every Windows user, every
    /// Chrome profile), whether the extension's folder is there. Chrome installs a force-installed extension when
    /// that profile next runs, so a profile that has not been opened since is simply not there yet.
    /// </summary>
    public static (int Profiles, int WithExtension) InstalledIn()
    {
        if (!Available)
        {
            return (0, 0);
        }
        int profiles = 0, with = 0;
        foreach (var userData in ChromeUserDataFolders())
        {
            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(userData);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var dir in dirs)
            {
                if (!File.Exists(Path.Combine(dir, "Preferences")))
                {
                    continue;       // not a profile (caches, crash reports, …)
                }
                profiles++;
                var ext = Path.Combine(dir, "Extensions", ExtensionId);
                try
                {
                    if (Directory.Exists(ext) && Directory.EnumerateFiles(ext, "manifest.json", SearchOption.AllDirectories).Any())
                    {
                        with++;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        return (profiles, with);
    }

    /// <summary>Chrome's "User Data" folder of every local Windows user profile (from the registry, not guessed).</summary>
    private static IEnumerable<string> ChromeUserDataFolders()
    {
        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (list is null)
        {
            yield break;
        }
        foreach (var sid in list.GetSubKeyNames())
        {
            if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal))
            {
                continue;       // system accounts
            }
            using var user = list.OpenSubKey(sid);
            if (user?.GetValue("ProfileImagePath") is not string home)
            {
                continue;
            }
            var path = Path.Combine(Environment.ExpandEnvironmentVariables(home), "AppData", "Local", "Google", "Chrome", "User Data");
            if (Directory.Exists(path))
            {
                yield return path;
            }
        }
    }

    private static void DeleteIfEmpty(string path)
    {
        using (var key = Registry.LocalMachine.OpenSubKey(path))
        {
            if (key is null || key.ValueCount > 0 || key.SubKeyCount > 0)
            {
                return;
            }
        }
        Registry.LocalMachine.DeleteSubKey(path, throwOnMissingSubKey: false);
    }
}
