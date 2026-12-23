using System.Globalization;
using System.Xml.Linq;
using FilterPhone.Core.Network;

namespace FilterPhone.Core.Policy;

public enum RegistryValueKind
{
    DWord,
    Text,
}

/// <summary>A machine policy value under HKLM written (and on removal deleted) by the service.</summary>
public sealed record PolicyValue(string KeyPath, string Name, RegistryValueKind Kind, object Value);

/// <summary>
/// Supported machine policies the filtering in Chrome relies on. Chrome policies only
/// configure Chrome; they are not what blocks other browsers (that is AppLocker, see AppLockerPolicyBuilder).
/// </summary>
public static class MachinePolicies
{
    public const string ChromeKey = @"SOFTWARE\Policies\Google\Chrome";
    public const string AppxKey = @"SOFTWARE\Policies\Microsoft\Windows\Appx";
    public const string SystemKey = @"SOFTWARE\Policies\Microsoft\Windows\System";
    public const string StoreKey = @"SOFTWARE\Policies\Microsoft\WindowsStore";

    /// <summary>
    /// The Chrome settings the filtering relies on: Chrome resolves every name through this PC's own filtering DNS
    /// address (secure DNS only — never a fallback to the provider's DNS), and nothing may open a page the picture
    /// filter does not run in.
    /// </summary>
    public static IReadOnlyList<PolicyValue> Chrome(string dohTemplate) =>
    [
        new(ChromeKey, "DnsOverHttpsMode", RegistryValueKind.Text, "secure"),
        new(ChromeKey, "DnsOverHttpsTemplates", RegistryValueKind.Text, dohTemplate),
        // Secure DNS needs Chrome's own resolver.
        new(ChromeKey, "BuiltInDnsClientEnabled", RegistryValueKind.DWord, 1),
        // A proxy (set in Chrome or by an extension) would resolve names itself, outside the filtering DNS.
        new(ChromeKey, "ProxyMode", RegistryValueKind.Text, "direct"),
        // Extensions do not run in Incognito or Guest windows.
        new(ChromeKey, "IncognitoModeAvailability", RegistryValueKind.DWord, 1),
        new(ChromeKey, "BrowserGuestModeEnabled", RegistryValueKind.DWord, 0),
        // A new Chrome profile would browse for a few minutes before Chrome has downloaded the picture filter into it.
        new(ChromeKey, "BrowserAddPersonEnabled", RegistryValueKind.DWord, 0),
        // Chrome's own task manager can end an extension's process.
        new(ChromeKey, "TaskManagerEndProcessEnabled", RegistryValueKind.DWord, 0),
    ];

    /// <summary>
    /// Chrome values of the VPN versions (up to 0.9), which this version puts back as they were: QUIC off for the
    /// filtering proxy, and Chrome's own secure DNS off.
    /// </summary>
    private static readonly PolicyValue[] OldChrome =
    [
        new(ChromeKey, "QuicAllowed", RegistryValueKind.DWord, 0),
        new(ChromeKey, "DnsOverHttpsMode", RegistryValueKind.Text, "off"),
    ];

    /// <summary>Values only the VPN versions set: restored as soon as this version runs.</summary>
    public static IReadOnlyList<PolicyValue> RetiredChrome { get; } =
        [.. OldChrome.Where(o => Chrome(string.Empty).All(c => c.Name != o.Name))];

    /// <summary>Every Chrome value any version may have set (the template's value is only a placeholder here).</summary>
    public static IReadOnlyList<PolicyValue> ChromeAll { get; } = [.. Chrome(string.Empty), .. RetiredChrome];

    /// <summary>
    /// Whether <paramref name="value"/> is what this product itself writes for that policy (in any version; for the
    /// DNS address, any address of our own API host). Such a value found before we set anything is a
    /// leftover of an earlier install, not the PC's own setting: it is never kept as the "original" to restore,
    /// because restoring it would leave our policy — and "managed by your organization" — behind for good.
    /// </summary>
    public static bool IsOurValue(PolicyValue policy, string? value, Uri apiBase)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (value is null)
        {
            return false;
        }
        if (value == Convert.ToString(policy.Value, CultureInfo.InvariantCulture))
        {
            return true;
        }
        if (policy.KeyPath != ChromeKey)
        {
            return false;
        }
        if (policy.Name == "DnsOverHttpsTemplates")
        {
            return SecureDns.IsValidTemplate(value, apiBase);
        }
        return Chrome(string.Empty).Concat(OldChrome)
            .Any(c => c.Name == policy.Name && Convert.ToString(c.Value, CultureInfo.InvariantCulture) == value);
    }

    /// <summary>
    /// The keys under Chrome's policy key that our settings live in, deepest first, so an uninstall can remove each
    /// one that is left empty and then Chrome's policy key itself.
    /// </summary>
    public static IReadOnlyList<string> ChromeSubKeys { get; } =
    [
        ChromeKey + @"\3rdparty\extensions",
        ChromeKey + @"\3rdparty",
        ChromeKey + @"\ExtensionInstallForcelist",
        ChromeKey + @"\URLBlocklist",
    ];

    public static IReadOnlyList<PolicyValue> Windows(string defaultAssociationsPath) =>
    [
        // "Prevent non-admin users from installing packaged Windows apps" (Windows 10 1809+): stops a standard
        // user from installing another browser from the Microsoft Store.
        new(AppxKey, "BlockNonAdminUserInstall", RegistryValueKind.DWord, 1),
        // Opens web links in Chrome instead of the blocked default browser (applied at the next sign-in).
        new(SystemKey, "DefaultAssociationsConfiguration", RegistryValueKind.Text, defaultAssociationsPath),
    ];

    /// <summary>
    /// "Turn off the Store application". Windows honours it on Enterprise and Education only; on other editions
    /// the Store is blocked by the packaged-app AppLocker rule and closed by the watchdog.
    /// </summary>
    public static IReadOnlyList<PolicyValue> Store { get; } =
    [
        new(StoreKey, "RemoveWindowsStore", RegistryValueKind.DWord, 1),
    ];

    public const string CopilotKey = @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot";
    public const string DshKey = @"SOFTWARE\Policies\Microsoft\Dsh";
    public const string CloudContentKey = @"SOFTWARE\Policies\Microsoft\Windows\CloudContent";
    public const string ExplorerKey = @"SOFTWARE\Policies\Microsoft\Windows\Explorer";
    public const string SearchKey = @"SOFTWARE\Policies\Microsoft\Windows\Windows Search";
    // The "All Removable Storage classes: Deny all access" policy (a well-known device-class GUID).
    public const string RemovableKey = @"SOFTWARE\Policies\Microsoft\Windows\RemovableStorageDevices\{53f5630d-b6bf-11d0-94f2-00a0c91efb8b}";

    /// <summary>
    /// Optional Windows-only blocks the administrator turns on per computer in the dashboard (keys match
    /// catalog.DESKTOP_DEFAULTS). Each is a standard Group Policy registry value and fully reversible; the
    /// service applies a group only while its toggle is on and restores the original on uninstall.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<PolicyValue>> DesktopExtras { get; } =
        new Dictionary<string, IReadOnlyList<PolicyValue>>(StringComparer.Ordinal)
        {
            ["block_copilot"] = [new(CopilotKey, "TurnOffWindowsCopilot", RegistryValueKind.DWord, 1)],
            ["block_widgets"] = [new(DshKey, "AllowNewsAndInterests", RegistryValueKind.DWord, 0)],
            ["block_spotlight"] =
            [
                new(CloudContentKey, "DisableWindowsSpotlightFeatures", RegistryValueKind.DWord, 1),
                new(CloudContentKey, "DisableSpotlightCollectionOnDesktop", RegistryValueKind.DWord, 1),
            ],
            ["block_web_search"] =
            [
                new(ExplorerKey, "DisableSearchBoxSuggestions", RegistryValueKind.DWord, 1),
                new(SearchKey, "ConnectedSearchUseWeb", RegistryValueKind.DWord, 0),
            ],
            ["block_removable"] = [new(RemovableKey, "Deny_All", RegistryValueKind.DWord, 1)],
            ["block_downloads"] = [new(ChromeKey, "DownloadRestrictions", RegistryValueKind.DWord, 3)],     // 3 = no downloads
        };

    /// <summary>DISM default-associations file mapping web links and pages to Google Chrome.</summary>
    public static XDocument DefaultAssociations() => new(new XDeclaration("1.0", "UTF-8", null),
        new XElement("DefaultAssociations",
            Assoc(".htm"), Assoc(".html"), Assoc("http"), Assoc("https")));

    private static XElement Assoc(string id) => new("Association",
        new XAttribute("Identifier", id), new XAttribute("ProgId", "ChromeHTML"), new XAttribute("ApplicationName", "Google Chrome"));
}
