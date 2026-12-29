using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using FilterPhone.Core;
using FilterPhone.Core.Api;
using FilterPhone.Core.Policy;
using FilterPhone.Core.Store;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Policy;
using FilterPhone.Service.Store;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilterPhone.Windows.Tests;

/// <summary>
/// The whole promise in the real Google Chrome of this PC, through the code the service runs: no site opens before the
/// picture filter is installed; Chrome installs both extensions from the store by itself; browsing then opens after the
/// orderly restart the service gives an open Chrome; the extensions cannot be turned off or removed; and names of sites
/// are asked only through our DNS address. A new, empty Chrome profile is used and everything is put back afterwards.
/// </summary>
[Collection("wfp")]
public sealed class ChromeLiveTests : IDisposable
{
    private const string Opened = "";
    private const string Held = "net::ERR_BLOCKED_BY_ADMINISTRATOR";
    private const string NoSuchName = "net::ERR_NAME_NOT_RESOLVED";
    private static readonly NullLogger Log = NullLogger.Instance;
    private readonly string _profile = Directory.CreateTempSubdirectory("fp-chrome-").FullName;
    private readonly RegistryBackup _forcelist = new(ChromeForcelist.Key);
    private readonly RegistryBackup _blocklist = new(BrowsingHold.Key);
    private readonly RegistryBackup _server = new(Choices.ServerKey);
    private readonly MachineState _state = new();
    private readonly byte[]? _stateBackup;
    private readonly HttpClient _http = new(new HttpClientHandler { UseProxy = false });
    private Process? _chrome;

    public ChromeLiveTests()
    {
        Directory.CreateDirectory(Paths.DataRoot);
        _stateBackup = File.Exists(Paths.StateFile) ? File.ReadAllBytes(Paths.StateFile) : null;
    }

    public void Dispose()
    {
        if (_chrome is { HasExited: false })
        {
            _chrome.Kill(entireProcessTree: true);
            _chrome.WaitForExit(10000);
        }
        _chrome?.Dispose();
        _http.Dispose();
        BrowsingHold.Set(hold: false, Log);
        FilterExtensionEnforcer.RemoveAll(_state, force: true);
        foreach (var v in MachinePolicies.ChromeAll)
        {
            ChromeOnlyEnforcer.RestoreValue(_state, v);
        }
        _forcelist.Dispose();
        _blocklist.Dispose();
        _server.Dispose();
        ChromePolicyRefresh.Notify(Log);
        if (_stateBackup is null)
        {
            File.Delete(Paths.StateFile);
        }
        else
        {
            File.WriteAllBytes(Paths.StateFile, _stateBackup);
        }
        try
        {
            Directory.Delete(_profile, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Chrome may still hold a file for a moment; the folder is a temporary one.
        }
    }

    [Fact]
    public async Task Sites_open_only_with_the_filter_and_only_through_our_dns()
    {
        BrowsingHold.Set(hold: true, Log);
        FilterExtensionEnforcer.Apply(_state, paused: false, new ChromeFilter(), Log);
        AdBlockEnforcer.Apply(_state, Log);
        var port = await StartChromeAsync();

        await Until("sites are held", 40, () => OpenAsync(port, "https://example.com/"), Held);
        await Until("Chrome installed the picture filter", 180, () => Installed(ProductConfig.FilterExtensionId), "installed");
        await Until("Chrome installed the ad blocker", 60, () => Installed(AdBlockEnforcer.ExtensionId), "installed");
        Assert.Equal(Held, await OpenAsync(port, "https://example.com/"));

        // An open Chrome alone would notice only at its next policy check, up to 15 minutes later.
        BrowsingHold.Set(hold: false, Log);
        port = await FollowAsync(port);
        await Until("browsing opened", 40, () => OpenAsync(port, "https://example.com/"), Opened);

        foreach (var id in new[] { ProductConfig.FilterExtensionId, AdBlockEnforcer.ExtensionId })
        {
            await Until("the extension runs and cannot be turned off or removed: " + id, 60, () => EvaluateAsync(port, "chrome://extensions/",
                $"chrome.developerPrivate.getExtensionsInfo().then(l => l.filter(e => e.id === '{id}').map(e => e.state + ' ' + e.userMayModify + ' ' + e.mustRemainInstalled).join())"), "ENABLED false true");
        }

        // An address nobody answers on stands in for our DNS server: Chrome must not fall back to the PC's own DNS.
        SecureDnsEnforcer.Apply(_state, "https://127.0.0.1:9/dns-query/1-aaaaaaaaaaaaaaaaaaaaaaaaaa");
        port = await FollowAsync(port);
        await Until("Chrome asks only our DNS address", 40, () => OpenAsync(port, "https://www.iana.org/"), NoSuchName);
    }

    /// <summary>On an ordinary PC (no company, no domain) Chrome installs the store's sites as programs by itself.</summary>
    [Fact]
    [Trait("Category", "Store")]
    public async Task A_site_of_the_store_becomes_a_program_with_an_icon_on_the_desktop()
    {
        var apps = new[] { "sefaria", "chatgpt", "gmail" }.Select(id => StoreCatalog.Find(id)!).ToList();
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var before = Directory.GetFiles(desktop);
        try
        {
            apps.ForEach(SiteApps.Add);
            await StartChromeAsync();
            var programs = Path.Combine(_profile, "Default", "Web Applications", "Manifest Resources");
            await Until("Chrome installed the sites", 90,
                () => Task.FromResult((Directory.Exists(programs) ? Directory.GetDirectories(programs).Length : 0).ToString(CultureInfo.InvariantCulture)), "3");
            await Until("their icons are on the desktop", 60,
                () => Task.FromResult((Directory.GetFiles(desktop, "*.lnk").Except(before).Count()).ToString(CultureInfo.InvariantCulture)), "3");
        }
        finally
        {
            Console.WriteLine("Desktop: " + string.Join(" | ", Directory.GetFiles(desktop).Except(before).Select(Path.GetFileName)));
            apps.ForEach(SiteApps.Remove);
            foreach (var icon in Directory.GetFiles(desktop, "*.lnk").Except(before))
            {
                File.Delete(icon);
            }
        }
    }

    /// <summary>What the service does after a change: Windows announces it, or the open Chrome is closed and opened again.</summary>
    private async Task<int> FollowAsync(int port)
    {
        var changed = DateTimeOffset.UtcNow;
        if (ChromePolicyRefresh.Notify(Log, TimeSpan.FromSeconds(5)))
        {
            Console.WriteLine("Windows announced the change");
            return port;
        }
        var open = ChromeRestart.StartedBefore(changed).Where(c => c.Pid == _chrome!.Id).ToList();
        Assert.Contains(_profile, Assert.Single(open).CommandLine, StringComparison.OrdinalIgnoreCase);
        var clock = Stopwatch.StartNew();
        Assert.True(ChromeRestart.Close(open), "Chrome did not close");
        Assert.True(_chrome!.HasExited);
        Console.WriteLine($"Chrome closed in an orderly way: {clock.Elapsed.TotalSeconds:0.0} s");
        using (var preferences = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(_profile, "Default", "Preferences"))))
        {
            Assert.NotEqual("Crashed", preferences.RootElement.GetProperty("profile").GetProperty("exit_type").GetString());
        }
        _chrome.Dispose();
        return await StartChromeAsync("--restore-last-session");
    }

    private Task<string> Installed(string extensionId)
    {
        var folder = Path.Combine(_profile, "Default", "Extensions", extensionId);
        var installed = Directory.Exists(folder) && Directory.EnumerateFiles(folder, "manifest.json", SearchOption.AllDirectories).Any();
        return Task.FromResult(installed ? "installed" : "not installed");
    }

    private async Task<int> StartChromeAsync(string page = "about:blank")
    {
        var file = Path.Combine(_profile, "DevToolsActivePort");
        File.Delete(file);
        var chrome = ChromeOnlyEnforcer.FindChrome();
        Assert.True(chrome is not null, "Google Chrome is needed for this test");
        _chrome = Process.Start(new ProcessStartInfo(chrome!)
        {
            ArgumentList =
            {
                "--user-data-dir=" + _profile, "--remote-debugging-port=0", "--no-first-run", "--no-default-browser-check",
                "--do-not-de-elevate", page,
            },
            UseShellExecute = false,
        });
        await Until("Chrome started", 40, () => Task.FromResult(File.Exists(file) ? "started" : "no debugging port"), "started");
        await Task.Delay(500);
        return int.Parse((await File.ReadAllLinesAsync(file))[0], CultureInfo.InvariantCulture);
    }

    private static async Task Until(string what, int seconds, Func<Task<string>> state, string wanted)
    {
        var clock = Stopwatch.StartNew();
        string now;
        while ((now = await state()) != wanted)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(seconds), $"Not within {seconds} seconds: {what} (now: '{now}')");
            await Task.Delay(1000);
        }
        Console.WriteLine($"{what}: {clock.Elapsed.TotalSeconds:0.0} s");
    }

    /// <summary>Opens the address in a new tab and returns Chrome's network error, or an empty string when it opened.</summary>
    private async Task<string> OpenAsync(int port, string url)
    {
        var result = await InNewTabAsync(port, "about:blank", "Page.navigate", new { url });
        return result.TryGetProperty("errorText", out var error) ? error.GetString()! : Opened;
    }

    private async Task<string> EvaluateAsync(int port, string url, string expression)
    {
        var result = await InNewTabAsync(port, url, "Runtime.evaluate", new { expression, awaitPromise = true, returnByValue = true });
        return result.GetProperty("result").TryGetProperty("value", out var value) ? value.ToString() : result.ToString();
    }

    /// <summary>Opens a tab, sends it one DevTools command, returns the command's result and closes the tab.</summary>
    private async Task<JsonElement> InNewTabAsync(int port, string url, string method, object parameters)
    {
        using var opened = await _http.PutAsync(new Uri($"http://127.0.0.1:{port}/json/new?{Uri.EscapeDataString(url)}"), null);
        var tab = await opened.Content.ReadFromJsonAsync<JsonElement>();
        try
        {
            await Task.Delay(1000);
            using var socket = new ClientWebSocket();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await socket.ConnectAsync(new Uri(tab.GetProperty("webSocketDebuggerUrl").GetString()!), limit.Token);
            var request = JsonSerializer.SerializeToUtf8Bytes(new { id = 1, method, @params = parameters });
            await socket.SendAsync(request, WebSocketMessageType.Text, endOfMessage: true, limit.Token);
            var text = new StringBuilder();
            var buffer = new byte[64 * 1024];
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(buffer, limit.Token);
                text.Append(Encoding.UTF8.GetString(buffer, 0, part.Count));
            }
            while (!part.EndOfMessage);
            using var reply = JsonDocument.Parse(text.ToString());
            return reply.RootElement.TryGetProperty("result", out var result)
                ? result.Clone()
                : throw new InvalidOperationException($"{method}: {text}");
        }
        finally
        {
            using var closed = await _http.GetAsync(new Uri($"http://127.0.0.1:{port}/json/close/{tab.GetProperty("id").GetString()}"));
        }
    }
}
