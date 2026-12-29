using FilterPhone.Core.Api;
using FilterPhone.Core.Policy;
using Microsoft.Win32;

namespace FilterPhone.Service.Infrastructure;

/// <summary>
/// What is actually enforced: a restriction runs only if the administrator consented to it in the installer
/// AND the dashboard has it on. The dashboard can therefore turn a consented restriction off and back on, but
/// never impose one the administrator of this PC did not agree to. The dashboard's values arrive with each
/// heartbeat and are kept in HKLM (administrators only), so they also apply while the PC is offline.
/// </summary>
internal static class Choices
{
    public const string ServerKey = @"SOFTWARE\FilterPhone Desktop\Server";
    private const string ChromeFilterKey = ServerKey + @"\Chrome";

    public static bool ChromeOnly => Consent.ChromeOnly && ServerAllows("ChromeOnly");
    public static bool BlockStore => Consent.BlockStore && ServerAllows("BlockStore");

    /// <summary>An optional Windows toggle (block_copilot, …): off unless the dashboard turned it on.</summary>
    public static bool Extra(string name) => ReadBool(name, defaultValue: false);

    /// <summary>Ad blocking in Chrome (an extension): on unless the dashboard turned it off.</summary>
    public static bool BlockAds => ReadBool("BlockAds", defaultValue: true);

    /// <summary>FilterPhone's own store of programs: on unless the dashboard turned it off.</summary>
    public static bool AppStore => ReadBool("AppStore", defaultValue: true);

    /// <summary>The store's sites that are blocked on this PC anyway.</summary>
    public static IReadOnlyList<string> StoreOff
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(ServerKey);
            return key?.GetValue("StoreOff") is string[] off ? off : [];
        }
    }

    /// <summary>
    /// This PC's own filtering DNS address (from the server); null until the server sent one.
    /// Checked again on every read, so only an address on the product's API host is ever given to Chrome.
    /// </summary>
    public static string? DnsTemplate
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(ServerKey);
            return key?.GetValue("DnsTemplate") is string t && Core.Network.SecureDns.IsValidTemplate(t, Core.ProductConfig.Current.ApiBaseUrl)
                ? t
                : null;
        }
    }

    /// <summary>What FilterPhone's extension in Chrome enforces, as last sent by the server (empty until then).</summary>
    public static ChromeFilter ChromeFilter
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(ChromeFilterKey);
            var text = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in ChromeFilter.TextNames)
            {
                if (key?.GetValue(name) is string value)
                {
                    text[name] = value;
                }
            }
            return new ChromeFilter { Level = key?.GetValue("level") as int?, Text = text };
        }
    }

    /// <summary>Keeps the extension's settings for when the PC is offline. The service hands them to Chrome on its next tick.</summary>
    private static void Save(ChromeFilter filter)
    {
        using var key = Registry.LocalMachine.CreateSubKey(ChromeFilterKey, writable: true);
        if (filter.Level is { } level)
        {
            key.SetValue("level", level, Microsoft.Win32.RegistryValueKind.DWord);
        }
        foreach (var (name, value) in filter.Text)
        {
            key.SetValue(name, value, Microsoft.Win32.RegistryValueKind.String);
        }
    }

    /// <summary>Stores the dashboard's values. Returns true when something changed.</summary>
    public static bool Save(DesktopControls controls)
    {
        ArgumentNullException.ThrowIfNull(controls);
        using var key = Registry.LocalMachine.CreateSubKey(ServerKey, writable: true);
        var changed = false;
        void Put(string name, bool on)
        {
            var value = on ? 1 : 0;
            if (key.GetValue(name) is not int current || current != value)
            {
                key.SetValue(name, value, Microsoft.Win32.RegistryValueKind.DWord);
                changed = true;
            }
        }
        Put("ChromeOnly", controls.ChromeOnly);
        Put("BlockStore", controls.BlockStore);
        foreach (var name in DesktopControls.ExtraNames)
        {
            Put(name, controls.Extra(name));
        }
        Put("BlockAds", controls.BlockAds);
        Put("AppStore", controls.AppStore);
        key.SetValue("StoreOff", controls.StoreOff.ToArray(), Microsoft.Win32.RegistryValueKind.MultiString);
        // An older server sends no DNS address: keep the last one (it stays valid for this PC).
        if (controls.DnsTemplate is { } dns && key.GetValue("DnsTemplate") as string != dns)
        {
            key.SetValue("DnsTemplate", dns, Microsoft.Win32.RegistryValueKind.String);
        }
        if (controls.Chrome is { } chrome)
        {
            Save(chrome);
        }
        return changed;
    }

    /// <summary>Missing = allowed (the installer's consent alone decides until the dashboard says otherwise).</summary>
    private static bool ServerAllows(string name) => ReadBool(name, defaultValue: true);

    private static bool ReadBool(string name, bool defaultValue)
    {
        using var key = Registry.LocalMachine.OpenSubKey(ServerKey);
        return key?.GetValue(name) is int v ? v != 0 : defaultValue;
    }
}
