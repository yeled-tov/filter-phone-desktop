using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using FilterPhone.Core;
using FilterPhone.Core.Policy;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Policy;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilterPhone.Windows.Tests;

/// <summary>
/// The whole promise in the real Google Chrome of this PC, through the code the service runs: no site opens before the
/// picture filter is installed; Chrome installs both extensions from the store by itself; browsing then opens within
/// seconds in a Chrome that is already running; the extensions cannot be turned off or removed; and names of sites are
/// asked only through our DNS address. A new, empty Chrome profile is used and everything is put back afterwards.
/// </summary>
[Collection("wfp")]
public sealed class ChromeLiveTests : IDisposable
{
    private const string Blocked = "ERR_BLOCKED_BY_ADMINISTRATOR";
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
        FilterExtensionEnforcer.Apply(_state, paused: false, Log);
        AdBlockEnforcer.Apply(_state, Log);
        var port = await StartChromeAsync();

        await Until("sites are held", 40, async () => (await PageTextAsync(port, "https://example.com/")).Contains(Blocked, StringComparison.Ordinal));
        await Until("Chrome installed the picture filter", 180, () => Task.FromResult(Installed(ProductConfig.FilterExtensionId)));
        await Until("Chrome installed the ad blocker", 60, () => Task.FromResult(Installed(AdBlockEnforcer.ExtensionId)));
        Assert.Contains(Blocked, await PageTextAsync(port, "https://example.com/"), StringComparison.Ordinal);

        // Chrome alone would notice only at its next policy check, up to 15 minutes later.
        BrowsingHold.Set(hold: false, Log);
        ChromePolicyRefresh.Notify(Log);
        await Until("browsing opened in the running Chrome", 40,
            async () => (await PageTextAsync(port, "https://example.com/")).Contains("Example Domain", StringComparison.Ordinal));

        foreach (var id in new[] { ProductConfig.FilterExtensionId, AdBlockEnforcer.ExtensionId })
        {
            var info = await EvaluateAsync(port, "chrome://extensions/",
                $"chrome.developerPrivate.getExtensionsInfo().then(l => l.filter(e => e.id === '{id}').map(e => e.state + ' ' + e.userMayModify + ' ' + e.mustRemainInstalled).join())");
            Assert.Equal("ENABLED false true", info);
        }

        // An address nobody answers on stands in for our DNS server: Chrome must not fall back to the PC's own DNS.
        SecureDnsEnforcer.Apply(_state, "https://127.0.0.1:9/dns-query/1-aaaaaaaaaaaaaaaaaaaaaaaaaa");
        ChromePolicyRefresh.Notify(Log);
        await Until("Chrome asks only our DNS address", 40, async () =>
        {
            var text = await PageTextAsync(port, "https://www.iana.org/?" + Guid.NewGuid().ToString("N"));
            return text.Contains("ERR_NAME_NOT_RESOLVED", StringComparison.Ordinal) || text.Contains("DNS_PROBE", StringComparison.Ordinal);
        });
    }

    private bool Installed(string extensionId)
    {
        var folder = Path.Combine(_profile, "Default", "Extensions", extensionId);
        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "manifest.json", SearchOption.AllDirectories).Any();
    }

    private async Task<int> StartChromeAsync()
    {
        var chrome = ChromeOnlyEnforcer.FindChrome();
        Assert.True(chrome is not null, "Google Chrome is needed for this test");
        _chrome = Process.Start(new ProcessStartInfo(chrome!)
        {
            ArgumentList =
            {
                "--user-data-dir=" + _profile, "--remote-debugging-port=0", "--no-first-run", "--no-default-browser-check",
                "--do-not-de-elevate", "about:blank",
            },
            UseShellExecute = false,
        });
        var file = Path.Combine(_profile, "DevToolsActivePort");
        await Until("Chrome started", 40, () => Task.FromResult(File.Exists(file)));
        await Task.Delay(500);
        return int.Parse((await File.ReadAllLinesAsync(file))[0], CultureInfo.InvariantCulture);
    }

    private static async Task Until(string what, int seconds, Func<Task<bool>> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(seconds), $"Not within {seconds} seconds: {what}");
            await Task.Delay(1000);
        }
        Console.WriteLine($"{what}: {clock.Elapsed.TotalSeconds:0.0} s");
    }

    private Task<string> PageTextAsync(int port, string url) => EvaluateAsync(port, url, "document.body ? document.body.innerText : ''");

    /// <summary>Opens the address in a new tab, waits until it loaded, returns the value of the expression, closes the tab.</summary>
    private async Task<string> EvaluateAsync(int port, string url, string expression)
    {
        using var opened = await _http.PutAsync(new Uri($"http://127.0.0.1:{port}/json/new?{Uri.EscapeDataString(url)}"), null);
        var tab = await opened.Content.ReadFromJsonAsync<JsonElement>();
        try
        {
            await Task.Delay(1500);
            using var socket = new ClientWebSocket();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await socket.ConnectAsync(new Uri(tab.GetProperty("webSocketDebuggerUrl").GetString()!), limit.Token);
            var request = JsonSerializer.SerializeToUtf8Bytes(new
            {
                id = 1,
                method = "Runtime.evaluate",
                @params = new { expression, awaitPromise = true, returnByValue = true },
            });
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
            return reply.RootElement.GetProperty("result").GetProperty("result").TryGetProperty("value", out var value)
                ? value.ToString()
                : text.ToString();
        }
        finally
        {
            using var closed = await _http.GetAsync(new Uri($"http://127.0.0.1:{port}/json/close/{tab.GetProperty("id").GetString()}"));
        }
    }
}
