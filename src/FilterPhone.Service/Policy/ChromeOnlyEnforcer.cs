using System.Globalization;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Xml.Linq;
using FilterPhone.Core.Policy;
using FilterPhone.Core.Status;
using FilterPhone.Service.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace FilterPhone.Service.Policy;

internal sealed record PolicyResult(CheckState State, string Code);

/// <summary>
/// Makes Google Chrome the only browser by Windows application control (AppLocker), applies the Chrome
/// machine policies, and proves enforcement with <see cref="LaunchProbe"/>. If enforcement cannot be proven on
/// this Windows edition, the result is "unsupported" (shown to the user as a limitation), never "ok".
/// When the administrator also chose to block the Microsoft Store, the same AppLocker policy denies the Store
/// app (packaged-app rules) and the Store policy is set; <see cref="VerifyStoreAsync"/> proves it separately.
/// It never removes Edge or other software and never overwrites an AppLocker policy it did not create.
/// </summary>
internal sealed class ChromeOnlyEnforcer(ILogger<ChromeOnlyEnforcer> log)
{
    private const string CspParent = "./Vendor/MSFT/AppLocker/ApplicationLaunchRestrictions/FilterPhone";
    private const string CspNamespace = "root\\cimv2\\mdm\\dmmap";
    private const string CspExeClass = "MDM_AppLocker_ApplicationLaunchRestrictions01_EXE03";
    private const string CspStoreClass = "MDM_AppLocker_ApplicationLaunchRestrictions01_StoreApps03";
    private static readonly TimeSpan PsTimeout = TimeSpan.FromMinutes(2);

    public static string? FindChrome()
    {
        using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe"))
        {
            if (key?.GetValue(null) is string p && File.Exists(p.Trim('"')))
            {
                return p.Trim('"');
            }
        }
        return new[]
        {
            Path.Combine(Paths.ProgramFiles, @"Google\Chrome\Application\chrome.exe"),
            Path.Combine(Paths.ProgramFilesX86, @"Google\Chrome\Application\chrome.exe"),
        }.FirstOrDefault(File.Exists);
    }

    public static string? FindEdge() => new[]
    {
        Path.Combine(Paths.ProgramFilesX86, @"Microsoft\Edge\Application\msedge.exe"),
        Path.Combine(Paths.ProgramFiles, @"Microsoft\Edge\Application\msedge.exe"),
    }.FirstOrDefault(File.Exists);

    /// <summary>The AppLocker policy for the current choices (installer consent and dashboard together).</summary>
    private static XDocument DesiredDocument() =>
        AppLockerPolicyBuilder.Build(chromeOnly: Choices.ChromeOnly, blockStore: Choices.BlockStore);

    private static string DesiredPolicy() => DesiredDocument().ToString();

    private static string Hash(string xml) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(xml)));

    /// <summary>True when our policy was applied but for different choices (e.g. the Store option changed).</summary>
    public static bool PolicyOutdated(MachineState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.AppLockerMode is not null && Consent.ChromeOnly && WindowsInfo.AppControl != AppControlSupport.Unsupported
            && state.AppLockerPolicySha256 != Hash(DesiredPolicy());
    }

    /// <summary>Applies (idempotently) the Chrome policies and, where possible, the AppLocker policy.</summary>
    public async Task<PolicyResult> ApplyAsync(MachineState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!Consent.ChromeOnly)
        {
            return new PolicyResult(CheckState.Failed, "consent_missing");
        }
        ApplyMachinePolicies(state);
        if (WindowsInfo.AppControl == AppControlSupport.Unsupported)
        {
            return Choices.ChromeOnly ? new PolicyResult(CheckState.Unsupported, "edition_unsupported")
                : new PolicyResult(CheckState.Ok, "disabled_by_admin");
        }
        if (Choices.ChromeOnly && FindChrome() is null)
        {
            // Without Chrome the policy would leave the user without any browser.
            return new PolicyResult(CheckState.Failed, "chrome_missing");
        }
        var desired = DesiredPolicy();
        var desiredHash = Hash(desired);
        if (state.AppLockerMode is "local" or "csp" && state.AppLockerPolicySha256 == desiredHash)
        {
            return new PolicyResult(CheckState.Pending, "applied");
        }

        File.WriteAllText(Paths.AppLockerPolicyFile, desired);
        if (state.AppLockerMode == "csp")
        {
            // This Pro installation enforces only the CSP policy: update it there.
            if (!await ApplyCspAsync(ct).ConfigureAwait(false))
            {
                return new PolicyResult(CheckState.Failed, "applocker_apply_failed");
            }
            state.AppLockerPolicySha256 = desiredHash;
            state.Save();
            return new PolicyResult(CheckState.Pending, "applied_csp");
        }

        var current = await GetLocalPolicyAsync(ct).ConfigureAwait(false);
        if (AppLockerPolicyBuilder.HasAnyRules(current) && !AppLockerPolicyBuilder.IsOurs(current))
        {
            return new PolicyResult(CheckState.Failed, "foreign_applocker_policy");
        }

        EnsureAppIdService(state);
        var r = await PowerShellAsync($"Import-Module AppLocker; Set-AppLockerPolicy -XmlPolicy '{Paths.AppLockerPolicyFile}'", ct)
            .ConfigureAwait(false);
        if (r.ExitCode != 0)
        {
            log.LogWarning("Set-AppLockerPolicy failed: {Err}", r.StdErr);
            return new PolicyResult(CheckState.Failed, "applocker_apply_failed");
        }
        await GpUpdateAsync(ct).ConfigureAwait(false);
        state.AppLockerMode = "local";
        state.AppLockerPolicySha256 = desiredHash;
        state.Save();
        log.LogInformation("AppLocker policy applied (local policy, edition {Edition}, Chrome only: {Chrome}, Store blocked: {Store})",
            WindowsInfo.EditionId, Choices.ChromeOnly, Choices.BlockStore);
        return new PolicyResult(CheckState.Pending, "applied");
    }

    /// <summary>Real enforcement check for the signed-in user. Escalates Pro editions to the CSP if needed.</summary>
    public async Task<PolicyResult> VerifyAsync(MachineState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (Consent.ChromeOnly && !Choices.ChromeOnly)
        {
            return new PolicyResult(CheckState.Ok, "disabled_by_admin");
        }
        if (WindowsInfo.AppControl == AppControlSupport.Unsupported)
        {
            return new PolicyResult(CheckState.Unsupported, "edition_unsupported");
        }
        if (state.AppLockerMode is null)
        {
            return new PolicyResult(CheckState.Pending, "not_applied");
        }
        var chrome = FindChrome();
        if (chrome is null)
        {
            return new PolicyResult(CheckState.Failed, "chrome_missing");
        }
        EnsureProbeExecutable();
        var chromeResult = LaunchProbe.Try(chrome);
        var portable = LaunchProbe.Try(Paths.ProbeExecutable);
        var edge = FindEdge() is string e ? LaunchProbe.Try(e) : LaunchResult.NotFound;
        log.LogInformation("Launch probe: chrome={Chrome} edge={Edge} portable={Portable}", chromeResult, edge, portable);

        if (chromeResult == LaunchResult.NoUserSession)
        {
            return new PolicyResult(CheckState.Pending, "no_user_session");
        }
        if (chromeResult != LaunchResult.Allowed)
        {
            return new PolicyResult(CheckState.Failed, "chrome_blocked");
        }
        var enforced = portable == LaunchResult.BlockedByPolicy && (edge is LaunchResult.BlockedByPolicy or LaunchResult.NotFound);
        if (enforced)
        {
            return new PolicyResult(CheckState.Ok, "enforced");
        }
        if (WindowsInfo.AppControl == AppControlSupport.ProWithVerification && state.AppLockerMode == "local")
        {
            // Local AppLocker policy is not enforced on this Pro installation: use the AppLocker CSP instead.
            if (await ApplyCspAsync(ct).ConfigureAwait(false))
            {
                state.AppLockerMode = "csp";
                state.AppLockerPolicySha256 = Hash(DesiredPolicy());
                state.Save();
                return new PolicyResult(CheckState.Pending, "applied_csp");
            }
        }
        return new PolicyResult(CheckState.Unsupported, "not_enforced_on_this_windows");
    }

    /// <summary>
    /// Proves the Microsoft Store block. "ok" needs all of: the Store rule is in the applied policy, Windows'
    /// AppLocker engine says that rule denies the installed Store package, and AppLocker enforcement on this PC
    /// was proven by the launch probe (<paramref name="chrome"/>). Where Windows cannot block the Store in
    /// advance, the watchdog closes it whenever it opens, and that is reported as a limitation, not as "ok".
    /// </summary>
    public async Task<PolicyResult> VerifyStoreAsync(MachineState state, PolicyResult chrome, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(chrome);
        if (!Choices.BlockStore)
        {
            return new PolicyResult(CheckState.Ok, Consent.BlockStore ? "disabled_by_admin" : "not_requested");
        }
        // Enforcement of packaged-app rules is proven through the executable probe of the Chrome-only rules.
        if (!Choices.ChromeOnly || WindowsInfo.AppControl == AppControlSupport.Unsupported
            || chrome.Code == "not_enforced_on_this_windows")
        {
            return new PolicyResult(CheckState.Unsupported, "store_closed_on_open");
        }
        if (chrome.State != CheckState.Ok || state.AppLockerMode is null || PolicyOutdated(state))
        {
            return new PolicyResult(CheckState.Pending, "not_applied");
        }
        var decision = await AppxPolicyCheck.DecideAsync(Paths.AppLockerPolicyFile, AppLockerPolicyBuilder.StorePackageName, null, ct)
            .ConfigureAwait(false);
        log.LogInformation("Store policy check: {Decision}", decision ?? "error");
        return decision switch
        {
            AppxPolicyCheck.NotInstalled => new PolicyResult(CheckState.Ok, "store_not_installed"),
            "Denied" => new PolicyResult(CheckState.Ok, "enforced"),
            null => new PolicyResult(CheckState.Pending, "store_check_failed"),
            _ => new PolicyResult(CheckState.Failed, "store_not_blocked"),
        };
    }

    /// <summary>Removes only what this product applied (uninstall).</summary>
    public async Task RemoveAsync(MachineState state, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        var current = await GetLocalPolicyAsync(ct).ConfigureAwait(false);
        if (AppLockerPolicyBuilder.IsOurs(current))
        {
            var empty = Path.Combine(Paths.DataRoot, "applocker-empty.xml");
            File.WriteAllText(empty, AppLockerPolicyBuilder.Empty().ToString());
            await PowerShellAsync($"Import-Module AppLocker; Set-AppLockerPolicy -XmlPolicy '{empty}'", ct).ConfigureAwait(false);
            await GpUpdateAsync(ct).ConfigureAwait(false);
        }
        // Always remove the AppLocker CSP policy, even when the state says "local" or the state was lost. A stale
        // CSP policy is exactly what keeps the PC showing as "managed by your organization"; Remove-CimInstance of
        // an instance that is not there is a no-op, so this is safe to run unconditionally.
        await PowerShellAsync(CspRemove(CspExeClass, "EXE") + CspRemove(CspStoreClass, "StoreApps"), ct).ConfigureAwait(false);
        state.AppLockerMode = null;
        state.AppLockerPolicySha256 = null;
        RestoreMachinePolicies(state);
        if (state.AppIdSvcOriginalStart is int start)
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\AppIDSvc", writable: true);
            key?.SetValue("Start", start, Microsoft.Win32.RegistryValueKind.DWord);
            state.AppIdSvcOriginalStart = null;
        }
        state.Save();
        log.LogInformation("Browser restriction and Chrome policies removed");
    }

    private static string CspRemove(string cimClass, string instance) =>
        $"Get-CimInstance -Namespace '{CspNamespace}' -ClassName '{cimClass}' " +
        $"-Filter \"ParentID='{CspParent}' and InstanceID='{instance}'\" -ErrorAction SilentlyContinue | Remove-CimInstance; ";

    private static string CspSet(string cimClass, string instance, string fragmentPath) =>
        CspRemove(cimClass, instance) +
        $"$x=[System.Net.WebUtility]::HtmlEncode([IO.File]::ReadAllText('{fragmentPath}')); " +
        $"New-CimInstance -Namespace '{CspNamespace}' -ClassName '{cimClass}' " +
        $"-Property @{{ParentID='{CspParent}';InstanceID='{instance}';Policy=$x}} | Out-Null; ";

    private async Task<bool> ApplyCspAsync(CancellationToken ct)
    {
        var desired = DesiredDocument();
        var script = "$ErrorActionPreference='Stop'; ";
        foreach (var (type, cimClass, instance) in new[] { ("Exe", CspExeClass, "EXE"), ("Appx", CspStoreClass, "StoreApps") })
        {
            if (AppLockerPolicyBuilder.IsEnforced(desired, type))
            {
                var fragment = Path.Combine(Paths.DataRoot, $"applocker-{instance.ToLowerInvariant()}.xml");
                File.WriteAllText(fragment, AppLockerPolicyBuilder.CollectionXml(desired, type));
                script += CspSet(cimClass, instance, fragment);
            }
            else
            {
                script += CspRemove(cimClass, instance);
            }
        }
        var r = await PowerShellAsync(script, ct).ConfigureAwait(false);
        if (r.ExitCode != 0)
        {
            log.LogWarning("AppLocker CSP apply failed: {Err}", r.StdErr);
            return false;
        }
        log.LogInformation("AppLocker policy applied through the AppLocker CSP (Chrome only: {Chrome}, Store blocked: {Store})",
            Choices.ChromeOnly, Choices.BlockStore);
        return true;
    }

    private static async Task<string?> GetLocalPolicyAsync(CancellationToken ct)
    {
        var r = await PowerShellAsync("Import-Module AppLocker; Get-AppLockerPolicy -Local -Xml", ct).ConfigureAwait(false);
        return r.ExitCode == 0 ? r.StdOut.Trim() : null;
    }

    private static Task<ProcessResult> PowerShellAsync(string command, CancellationToken ct) =>
        ProcessRunner.RunAsync(ProcessRunner.PowerShell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", command], PsTimeout, ct);

    private static Task<ProcessResult> GpUpdateAsync(CancellationToken ct) =>
        ProcessRunner.RunAsync(Path.Combine(Paths.System32, "gpupdate.exe"), ["/target:computer", "/force"], PsTimeout, ct);

    private void EnsureAppIdService(MachineState state)
    {
        // AppLocker executable rules are enforced only while the Application Identity service runs.
        using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\AppIDSvc", writable: true))
        {
            if (key is null)
            {
                throw new InvalidOperationException("Application Identity service is not present.");
            }
            var start = key.GetValue("Start") as int? ?? 3;
            if (start != 2)
            {
                state.AppIdSvcOriginalStart ??= start;
                key.SetValue("Start", 2, Microsoft.Win32.RegistryValueKind.DWord);
                state.Save();
            }
        }
        using var sc = new ServiceController("AppIDSvc");
        if (sc.Status != ServiceControllerStatus.Running)
        {
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            log.LogInformation("Application Identity service started");
        }
    }

    private static void EnsureProbeExecutable()
    {
        // A harmless signed Windows binary copied to a non-allowed folder stands in for a portable browser.
        var source = Path.Combine(Paths.System32, "whoami.exe");
        if (!File.Exists(Paths.ProbeExecutable) || new FileInfo(Paths.ProbeExecutable).Length != new FileInfo(source).Length)
        {
            File.Copy(source, Paths.ProbeExecutable, overwrite: true);
        }
    }

    private static IEnumerable<PolicyValue> AllMachinePolicies() =>
        MachinePolicies.ChromeAll.Concat(MachinePolicies.Windows(Paths.DefaultAssociationsFile)).Concat(MachinePolicies.Store);

    /// <summary>
    /// The Chrome values this class owns: the VPN mode's (QUIC, DNS, proxy). In the light mode Chrome's DNS and
    /// proxy settings belong to <see cref="SecureDnsEnforcer"/>, so nothing here may write them.
    /// </summary>
    private static IReadOnlyList<PolicyValue> ChromeFor(MachineState state) => state.LightMode ? [] : MachinePolicies.Chrome;

    private static void ApplyMachinePolicies(MachineState state)
    {
        File.WriteAllText(Paths.DefaultAssociationsFile, MachinePolicies.DefaultAssociations().ToString());
        var wanted = ChromeFor(state).Concat(MachinePolicies.Windows(Paths.DefaultAssociationsFile));
        if (Choices.BlockStore)
        {
            wanted = wanted.Concat(MachinePolicies.Store);
        }
        else
        {
            // The Store option was turned off: put back what was there before we set it.
            foreach (var v in MachinePolicies.Store)
            {
                RestoreValue(state, v);
            }
        }
        foreach (var v in wanted)
        {
            SetWithBackup(state, v);
        }
        state.Save();
    }

    /// <summary>
    /// Sets one machine policy value, first keeping what was there (once) so it can be restored exactly.
    /// Returns true when the value changed. The caller saves the state.
    /// </summary>
    internal static bool SetWithBackup(MachineState state, PolicyValue v)
    {
        using var key = Registry.LocalMachine.CreateSubKey(v.KeyPath, writable: true);
        var id = v.KeyPath + "|" + v.Name;
        var current = key.GetValue(v.Name);
        if (!state.PolicyBackup.ContainsKey(id))
        {
            // A value we write ourselves, already there, is a leftover of an earlier install: the original is "absent".
            var old = current is null ? null : Convert.ToString(current, CultureInfo.InvariantCulture);
            state.PolicyBackup[id] = IsOurs(v, old) ? null : old;
        }
        if (current is not null && Convert.ToString(current, CultureInfo.InvariantCulture) == Convert.ToString(v.Value, CultureInfo.InvariantCulture)
            && key.GetValueKind(v.Name) == (v.Kind == Core.Policy.RegistryValueKind.DWord ? Microsoft.Win32.RegistryValueKind.DWord : Microsoft.Win32.RegistryValueKind.String))
        {
            return false;
        }
        if (v.Kind == Core.Policy.RegistryValueKind.DWord)
        {
            key.SetValue(v.Name, Convert.ToInt32(v.Value, CultureInfo.InvariantCulture), Microsoft.Win32.RegistryValueKind.DWord);
        }
        else
        {
            key.SetValue(v.Name, (string)v.Value, Microsoft.Win32.RegistryValueKind.String);
        }
        return true;
    }

    /// <summary>Every value in <paramref name="values"/> is set exactly so (what Chrome reads).</summary>
    internal static bool AllSet(IEnumerable<PolicyValue> values)
    {
        foreach (var v in values)
        {
            using var key = Registry.LocalMachine.OpenSubKey(v.KeyPath);
            var current = key?.GetValue(v.Name);
            if (current is null || Convert.ToString(current, CultureInfo.InvariantCulture) != Convert.ToString(v.Value, CultureInfo.InvariantCulture))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The VPN mode's Chrome values are in place.</summary>
    public static bool MachinePoliciesApplied() => AllSet(MachinePolicies.Chrome);

    /// <summary>
    /// Restores a policy from backup; and when there is no backup (the state file was lost, which must never
    /// leave "managed by your organization" behind), deletes the value only if it still holds exactly what we
    /// set, so the uninstall always clears our policies without touching anyone else's.
    /// </summary>
    private static void RestoreOrForceRemove(MachineState state, PolicyValue v)
    {
        var id = v.KeyPath + "|" + v.Name;
        if (state.PolicyBackup.ContainsKey(id))
        {
            RestoreValue(state, v);
            return;
        }
        using var key = Registry.LocalMachine.OpenSubKey(v.KeyPath, writable: true);
        var cur = key?.GetValue(v.Name);
        if (cur is not null && IsOurs(v, Convert.ToString(cur, CultureInfo.InvariantCulture)))
        {
            key!.DeleteValue(v.Name, throwOnMissingValue: false);
        }
    }

    private static bool IsOurs(PolicyValue v, string? value) =>
        MachinePolicies.IsOurValue(v, value, Core.ProductConfig.Current.ApiBaseUrl);

    /// <summary>Removes a policy key once it holds nothing of ours (and nothing else), so no empty shell is left.</summary>
    private static void DeleteKeyIfEmpty(string path)
    {
        using (var key = Registry.LocalMachine.OpenSubKey(path))
        {
            if (key is null || key.ValueCount > 0 || key.SubKeyCount > 0)
            {
                return;
            }
        }
        try
        {
            Registry.LocalMachine.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
        }
    }

    /// <summary>Restores one value we set to what it was before (or removes it if it did not exist).</summary>
    internal static void RestoreValue(MachineState state, PolicyValue v)
    {
        var id = v.KeyPath + "|" + v.Name;
        if (!state.PolicyBackup.Remove(id, out var old))
        {
            return;   // never set by us: leave whatever is there untouched
        }
        using var key = Registry.LocalMachine.OpenSubKey(v.KeyPath, writable: true);
        if (key is null)
        {
            return;
        }
        if (old is null || IsOurs(v, old))      // (a backup holding our own value, from an older version: never restored)
        {
            key.DeleteValue(v.Name, throwOnMissingValue: false);
        }
        else if (v.Kind == Core.Policy.RegistryValueKind.DWord && int.TryParse(old, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
        {
            key.SetValue(v.Name, n, Microsoft.Win32.RegistryValueKind.DWord);
        }
        else
        {
            key.SetValue(v.Name, old, Microsoft.Win32.RegistryValueKind.String);
        }
    }

    private static void RestoreMachinePolicies(MachineState state)
    {
        foreach (var v in AllMachinePolicies())
        {
            RestoreOrForceRemove(state, v);
        }
        state.PolicyBackup.Clear();
        // Leave no empty policy shell behind: Chrome shows "managed by your organization" only while a value is
        // present, but an empty key is still residue the uninstall should not leave.
        foreach (var sub in MachinePolicies.ChromeSubKeys)
        {
            DeleteKeyIfEmpty(sub);
        }
        DeleteKeyIfEmpty(MachinePolicies.ChromeKey);
        DeleteKeyIfEmpty(@"SOFTWARE\Policies\Google");
        DeleteKeyIfEmpty(MachinePolicies.StoreKey);
        try
        {
            File.Delete(Paths.DefaultAssociationsFile);
        }
        catch (IOException)
        {
        }
    }
}
