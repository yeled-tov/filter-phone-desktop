using System.Net;
using System.Text.Json;
using FilterPhone.Core.Api;
using FilterPhone.Core.Network;
using FilterPhone.Core.Policy;
using FilterPhone.Core.Status;

namespace FilterPhone.Core.Tests;

public class ChromeFilteringTests
{
    private static readonly Uri Base = new("https://api.filterphone.com");
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private const string Template = "https://api.filterphone.com/dns-query/42-abcdefghijklmnopqrstuvwxyz";

    [Theory]
    [InlineData(Template, true)]
    [InlineData("https://API.filterphone.com/dns-query/7-abcdefghijklmnopqrstuvwx23", true)]
    [InlineData("http://api.filterphone.com/dns-query/42-abcdefghijklmnopqrstuvwxyz", false)]       // not https
    [InlineData("https://evil.example/dns-query/42-abcdefghijklmnopqrstuvwxyz", false)]             // other host
    [InlineData("https://api.filterphone.com:8443/dns-query/42-abcdefghijklmnopqrstuvwxyz", false)] // other port
    [InlineData("https://api.filterphone.com/dns-query/042-abcdefghijklmnopqrstuvwxyz", false)]     // leading zero
    [InlineData("https://api.filterphone.com/dns-query/42-abcdefghijklmnopqrstuvwxy", false)]       // short mac
    [InlineData("https://api.filterphone.com/dns-query/42-ABCDEFGHIJKLMNOPQRSTUVWXYZ", false)]      // not base32 lower
    [InlineData("https://api.filterphone.com/dns-query/42-abcdefghijklmnopqrstuvwxyz?x=1", false)]
    [InlineData("https://api.filterphone.com/dns-query/42-abcdefghijklmnopqrstuvwxyz{?dns}", false)]
    [InlineData("https://u@api.filterphone.com/dns-query/42-abcdefghijklmnopqrstuvwxyz", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_our_own_dns_address_is_accepted(string? template, bool ok) =>
        Assert.Equal(ok, SecureDns.IsValidTemplate(template, Base));

    [Fact]
    public void Query_is_a_standard_a_record_question()
    {
        var q = SecureDns.Query("api.filterphone.com.", 0x1234);
        Assert.Equal(new byte[] { 0x12, 0x34, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 }, q[..12]);
        Assert.Equal((byte)3, q[12]);
        Assert.Equal("api", System.Text.Encoding.ASCII.GetString(q, 13, 3));
        Assert.Equal(new byte[] { 0, 0, 1, 0, 1 }, q[^5..]);
        Assert.Throws<ArgumentException>(() => SecureDns.Query("a..b", 1));
    }

    private static ProtectionSnapshot Snapshot(OverallState overall, string layer, CheckState state, string code) => new()
    {
        Overall = overall,
        Checks = new Dictionary<string, LayerCheck> { [layer] = new(layer, state, code, Now) },
    };

    [Theory]
    [InlineData(OverallState.Protected, "no_chrome_profile_yet", true)]
    [InlineData(OverallState.Protected, "not_installed_yet", true)]
    [InlineData(OverallState.ProtectedWithLimitations, "not_installed_in_chrome", true)]
    [InlineData(OverallState.Protected, "installed", false)]
    [InlineData(OverallState.Paused, "not_installed_yet", false)]
    [InlineData(OverallState.NotEnrolled, "not_installed_yet", false)]
    [InlineData(OverallState.DeviceInactive, "not_installed_yet", false)]
    public void The_app_opens_chrome_only_while_the_picture_filter_waits_for_it(OverallState overall, string code, bool open) =>
        Assert.Equal(open, Snapshot(overall, Layers.ChromeExtension, CheckState.Pending, code).ChromeMustOpen);

    [Fact]
    public void Chrome_is_not_opened_while_it_is_being_installed()
    {
        var s = Snapshot(OverallState.Protected, Layers.ChromeOnly, CheckState.Pending, "chrome_installing");
        Assert.True(s.InstallingChrome);
        Assert.False(s.ChromeMustOpen);
        Assert.DoesNotContain("InstallingChrome", JsonSerializer.Serialize(s), StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] Response(ushort id, params byte[][] answers)
    {
        var q = SecureDns.Query("example.com", id);
        q[2] |= 0x80;                                   // QR: response
        q[7] = (byte)answers.Length;                    // ANCOUNT
        var msg = new List<byte>(q);
        foreach (var a in answers)
        {
            msg.AddRange([0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, (byte)a.Length]);   // pointer, A, IN, TTL 60
            msg.AddRange(a);
        }
        return [.. msg];
    }

    [Fact]
    public void Answers_reads_ipv4_addresses_of_the_matching_response()
    {
        var r = SecureDns.Answers(Response(7, [93, 184, 216, 34], [0, 0, 0, 0]), 7);
        Assert.Equal(new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Any }, r);
        Assert.Null(SecureDns.Answers(Response(7, [1, 2, 3, 4]), 8));             // other id
        Assert.Null(SecureDns.Answers(SecureDns.Query("example.com", 7), 7));      // a question, not an answer
        var cut = Response(7, [1, 2, 3, 4]);
        Assert.Null(SecureDns.Answers(cut.AsSpan(0, cut.Length - 2), 7));         // truncated
        Assert.Empty(SecureDns.Answers(Response(7), 7)!);                         // e.g. NXDOMAIN: no addresses
    }

    [Fact]
    public void Chrome_policies_force_the_filtering_dns_and_keep_the_picture_filter_running()
    {
        var policies = MachinePolicies.Chrome(Template);
        var p = policies.ToDictionary(x => x.Name, x => x.Value);
        Assert.Equal("secure", p["DnsOverHttpsMode"]);
        Assert.Equal(Template, p["DnsOverHttpsTemplates"]);
        Assert.Equal(1, p["BuiltInDnsClientEnabled"]);
        Assert.Equal("direct", p["ProxyMode"]);
        Assert.Equal(1, p["IncognitoModeAvailability"]);
        Assert.Equal(0, p["BrowserGuestModeEnabled"]);
        Assert.Equal(0, p["BrowserAddPersonEnabled"]);
        Assert.Equal(0, p["TaskManagerEndProcessEnabled"]);
        Assert.All(policies, x => Assert.Equal(@"SOFTWARE\Policies\Google\Chrome", x.KeyPath));
        // What only the VPN versions set is still known, so it is put back on an upgrade and on uninstall.
        Assert.Equal(["QuicAllowed"], MachinePolicies.RetiredChrome.Select(x => x.Name));
        Assert.Contains(MachinePolicies.ChromeAll, x => x.Name == "QuicAllowed");
        Assert.Equal(MachinePolicies.ChromeAll.Count, MachinePolicies.ChromeAll.Select(x => x.Name).Distinct().Count());
    }

    [Theory]
    [InlineData(@"""C:\Program Files\Google\Chrome\Application\chrome.exe"" --disable-extensions", true)]
    [InlineData(@"""C:\x\chrome.exe"" --flag-switches-begin --Disable-Extensions https://a.example", true)]
    [InlineData(@"chrome.exe -disable-extensions", true)]
    [InlineData(@"chrome.exe /disable-extensions", true)]
    [InlineData(@"chrome.exe ""--disable-extensions""", true)]
    [InlineData(@"chrome.exe --disable-extensions-except=C:\x", true)]
    [InlineData(@"chrome.exe --host-resolver-rules=""MAP * 1.2.3.4""", true)]
    [InlineData(@"chrome.exe --host-rules=""MAP * 1.2.3.4""", true)]
    [InlineData(@"""C:\Program Files\Google\Chrome\Application\chrome.exe""", false)]
    [InlineData(@"chrome.exe --profile-directory=""Default"" https://a.example/?q=disable-extensions", false)]
    [InlineData(@"chrome.exe https://a.example/--disable-extensions-guide", false)]
    [InlineData(@"chrome.exe --disable-extensions-file-access-check", false)]
    [InlineData(@"chrome.exe --type=renderer --disable-extensions", false)]        // Chrome's own child process
    [InlineData(null, false)]
    public void Chrome_started_without_its_filtering_is_recognised(string? commandLine, bool filteringOff) =>
        Assert.Equal(filteringOff, ChromeCommandLine.TurnsFilteringOff(commandLine));

    [Theory]
    [InlineData(@"""C:\Program Files\Google\Chrome\Application\chrome.exe""", true)]
    [InlineData(@"""C:\x\chrome.exe"" --no-startup-window /prefetch:5", true)]
    [InlineData(@"""C:\x\chrome.exe"" --type=renderer --lang=he", false)]
    [InlineData(@"""C:\x\chrome.exe"" --headless=new --remote-debugging-port=0", false)]     // another program's hidden Chrome
    [InlineData(@"""C:\x\chrome.exe"" https://a.example/?x=--headless-guide", true)]
    public void Only_a_browser_on_the_screen_is_restarted(string commandLine, bool windowed) =>
        Assert.Equal(windowed, ChromeCommandLine.IsWindowed(commandLine));

    [Theory]
    [InlineData(@"""C:\Program Files\Google\Chrome\Application\chrome.exe"" --profile-directory=Default https://a.example", null)]
    [InlineData(@"chrome.exe --user-data-dir=C:\data --no-first-run", @"C:\data")]
    [InlineData(@"chrome.exe --user-data-dir=""C:\my data"" https://a.example", @"C:\my data")]
    [InlineData(@"chrome.exe ""--user-data-dir=C:\my data"" https://a.example", @"C:\my data")]
    public void A_restarted_chrome_opens_with_its_tabs_on_the_same_data_folder(string commandLine, string? folder) =>
        Assert.Equal(folder is null ? ["--restore-last-session"] : ["--restore-last-session", "--user-data-dir=" + folder],
            ChromeCommandLine.ToReopen(commandLine));

    [Fact]
    public async Task Heartbeat_reports_the_layers_and_reads_the_dns_address()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
            "{\"status\": \"active\", \"policy_version\": 1, \"interval_s\": 900, \"message\": \"\"," +
            "\"windows\": {\"chrome_only\": true, \"block_store\": true, \"dns\": {\"template\": \"" + Template + "\", \"client\": \"fpw42\"}}}"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var r = await client.HeartbeatAsync("tok", new HeartbeatReport
        {
            AppVersion = "1.0.0",
            DeviceUid = "0123456789abcdef",
            PolicyVersion = 4,
            Windows = new WindowsReport(new string('x', 300), "Professional", "22631", 1_700_000_000,
                new Dictionary<string, string> { ["secure_dns"] = "ok", ["chrome_extension"] = "ok" }),
        }, default);
        Assert.Equal(Template, r.Controls!.DnsTemplate);
        Assert.Equal("/v1/device/heartbeat", handler.Calls[0].Request.RequestUri!.AbsolutePath);
        using var doc = JsonDocument.Parse(handler.Calls[0].Body!);
        Assert.Equal(["app_version", "device_uid", "ts", "policy_version", "windows"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        var win = doc.RootElement.GetProperty("windows");
        Assert.Equal("light", win.GetProperty("mode").GetString());
        Assert.Equal("ok", win.GetProperty("secure_dns").GetString());
        Assert.Equal(80, win.GetProperty("overall").GetString()!.Length);
    }

    [Theory]
    [InlineData("\"https://evil.example/dns-query/42-abcdefghijklmnopqrstuvwxyz\"")]
    [InlineData("5")]
    [InlineData("null")]
    public async Task A_foreign_or_malformed_dns_address_is_ignored(string template)
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
            "{\"status\": \"active\", \"policy_version\": 1, \"interval_s\": 900, \"message\": \"\"," +
            "\"windows\": {\"chrome_only\": true, \"dns\": {\"template\": " + template + "}}}"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var r = await client.HeartbeatAsync("tok", new HeartbeatReport { AppVersion = "1", DeviceUid = "0123456789abcdef" }, default);
        Assert.Null(r.Controls!.DnsTemplate);
    }
}

public class OurPolicyValueTests
{
    private static readonly Uri Base = new("https://api.filterphone.com");

    private static PolicyValue Chrome(string name) => MachinePolicies.ChromeAll.Single(p => p.Name == name);

    [Theory]
    [InlineData("QuicAllowed", "0", true)]
    [InlineData("QuicAllowed", "1", false)]
    [InlineData("DnsOverHttpsMode", "off", true)]          // the old VPN versions
    [InlineData("DnsOverHttpsMode", "secure", true)]       // ours
    [InlineData("DnsOverHttpsMode", "automatic", false)]
    [InlineData("ProxyMode", "direct", true)]
    [InlineData("ProxyMode", "system", false)]
    [InlineData("IncognitoModeAvailability", "1", true)]
    [InlineData("DnsOverHttpsTemplates", "https://api.filterphone.com/dns-query/42-abcdefghijklmnopqrstuvwxyz", true)]
    [InlineData("DnsOverHttpsTemplates", "https://dns.google/dns-query", false)]
    public void A_value_any_version_wrote_is_recognised(string name, string value, bool ours) =>
        Assert.Equal(ours, MachinePolicies.IsOurValue(Chrome(name), value, Base));

    [Fact]
    public void Absent_and_other_policies_are_not_ours()
    {
        Assert.False(MachinePolicies.IsOurValue(Chrome("QuicAllowed"), null, Base));
        var store = MachinePolicies.Store[0];
        Assert.True(MachinePolicies.IsOurValue(store, "1", Base));
        Assert.False(MachinePolicies.IsOurValue(store, "0", Base));
    }
}
