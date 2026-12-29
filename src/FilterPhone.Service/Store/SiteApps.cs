using System.Text.Json;
using System.Text.Json.Nodes;
using FilterPhone.Core.Policy;
using FilterPhone.Core.Store;
using Microsoft.Win32;
using RegistryValueKind = Microsoft.Win32.RegistryValueKind;

namespace FilterPhone.Service.Store;

/// <summary>
/// Sites that Chrome installs as programs (ChatGPT, Gmail…): a window and a desktop icon of their own, through Chrome's
/// policy for that (WebAppInstallForceList). They run inside Chrome, so everything in them is filtered as on any site.
/// Only entries of our own list are ever added or removed; Chrome takes the program off by itself once its entry is gone.
/// </summary>
internal static class SiteApps
{
    public const string ValueName = "WebAppInstallForceList";

    public static bool Contains(StoreApp app) => Read().Any(e => IsOf(e, app));

    public static void Add(StoreApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var list = Read();
        if (app.Address is null || list.Any(e => IsOf(e, app)))
        {
            return;
        }
        list.Add(new JsonObject
        {
            ["url"] = app.Address.AbsoluteUri,
            ["default_launch_container"] = "window",
            ["create_desktop_shortcut"] = true,
            ["fallback_app_name"] = app.Title,
        });
        Write(list);
    }

    public static void Remove(StoreApp app) => RemoveWhere(e => IsOf(e, app));

    public static void RemoveAll() => RemoveWhere(e => StoreCatalog.All.Any(a => IsOf(e, a)));

    private static void RemoveWhere(Predicate<JsonNode?> match)
    {
        var list = Read();
        if (list.RemoveAll(match) > 0)
        {
            Write(list);
        }
    }

    private static bool IsOf(JsonNode? entry, StoreApp app) => app.Address is { } address && entry is JsonObject o
        && o["url"]?.GetValueKind() == JsonValueKind.String && o["url"]!.GetValue<string>() == address.AbsoluteUri;

    private static List<JsonNode?> Read()
    {
        using var key = Registry.LocalMachine.OpenSubKey(MachinePolicies.ChromeKey);
        try
        {
            return key?.GetValue(ValueName) is string json && JsonNode.Parse(json) is JsonArray a ? [.. a.Select(e => e?.DeepClone())] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void Write(List<JsonNode?> list)
    {
        if (list.Count == 0)
        {
            using var key = Registry.LocalMachine.OpenSubKey(MachinePolicies.ChromeKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }
        using var chrome = Registry.LocalMachine.CreateSubKey(MachinePolicies.ChromeKey, writable: true);
        chrome.SetValue(ValueName, new JsonArray([.. list]).ToJsonString(), RegistryValueKind.String);
    }
}
