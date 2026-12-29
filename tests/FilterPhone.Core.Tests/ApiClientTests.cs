using System.Net;
using System.Text;
using System.Text.Json;
using FilterPhone.Core.Api;

namespace FilterPhone.Core.Tests;

internal sealed class FakeHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string? Body)> Calls { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Calls.Add((request, body));
        return respond(request, body);
    }

    public static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public class ApiClientTests
{
    private static readonly Uri Base = new("https://api.filterphone.com");

    /// <summary>The server's answer also has the phone's VPN settings and filtering CA, which a PC ignores.</summary>
    private static readonly string EnrollResponse =
        "{\"device_id\": 7, \"token\": \"" + new string('t', 43) + "\", \"status\": \"active\", \"level\": 2, " +
        "\"level_name\": \"בינוני\", \"vpn\": {\"address\": \"10.8.0.10/32\"}, \"ca\": {\"pem\": \"x\"}}";

    [Fact]
    public async Task Enroll_sends_only_public_metadata_to_the_verified_route()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.Created, EnrollResponse));
        using var client = new FilterPhoneApiClient(Base, handler);

        var result = await client.EnrollAsync(" ABCDE-FGHJK ", "מחשב Windows", "0123456789abcdef0123456789abcdef", default);

        var (req, body) = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal("/v1/enroll", req.RequestUri!.AbsolutePath);
        Assert.Null(req.Headers.Authorization);
        using var doc = JsonDocument.Parse(body!);
        var o = doc.RootElement;
        Assert.Equal("ABCDE-FGHJK", o.GetProperty("code").GetString());
        Assert.Equal("windows", o.GetProperty("platform").GetString());
        Assert.Equal("מחשב Windows", o.GetProperty("name").GetString());
        Assert.Equal("0123456789abcdef0123456789abcdef", o.GetProperty("device_uid").GetString());
        Assert.Equal(6, o.EnumerateObject().Count()); // code, public_key, name, platform, app_version, device_uid

        Assert.Equal(7, result.DeviceId);
        Assert.Equal(2, result.Level);
        Assert.DoesNotContain(result.Token, result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_key_the_server_requires_is_random_and_different_every_time()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.Created, EnrollResponse));
        using var client = new FilterPhoneApiClient(Base, handler);
        await client.EnrollAsync("ABCDE-FGHJK", "pc", "", default);
        await client.EnrollAsync("ABCDE-FGHJK", "pc", "", default);
        var keys = handler.Calls.Select(c => JsonDocument.Parse(c.Body!).RootElement.GetProperty("public_key").GetString()!).ToList();
        Assert.All(keys, k => Assert.Equal(32, Convert.FromBase64String(k).Length));
        Assert.All(keys, k => Assert.Equal(44, k.Length));       // the server's rule (security.is_wg_key)
        Assert.NotEqual(keys[0], keys[1]);
    }

    [Fact]
    public async Task Transfer_codes_use_the_transfer_route()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.Created, EnrollResponse));
        using var client = new FilterPhoneApiClient(Base, handler);
        await client.EnrollAsync("FPT-abcdefghijklmnop_-123", "pc", "", default);
        var (req, body) = Assert.Single(handler.Calls);
        Assert.Equal("/v1/transfer", req.RequestUri!.AbsolutePath);
        Assert.Contains("\"token\":\"FPT-abcdefghijklmnop_-123\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("device_uid", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_code_surfaces_the_server_message()
    {
        var handler = new FakeHandler((_, _) =>
            FakeHandler.Json(HttpStatusCode.Forbidden, "{\"error\": \"קוד ההפעלה לא תקין או שפג תוקפו\"}"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var e = await Assert.ThrowsAsync<ApiException>(() => client.EnrollAsync("WRONG-CODE1", "pc", "", default));
        Assert.Equal(ApiErrorKind.Forbidden, e.Kind);
        Assert.Equal(403, e.Status);
        Assert.Equal("קוד ההפעלה לא תקין או שפג תוקפו", e.ServerMessage);
        Assert.False(e.IsTransient);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("ABCDE FGHJK")]
    [InlineData("ABCDE-FG\nHJK")]
    [InlineData("<script>")]
    public async Task Malformed_codes_are_rejected_before_any_request(string code)
    {
        var handler = new FakeHandler((_, _) => throw new InvalidOperationException("must not be called"));
        using var client = new FilterPhoneApiClient(Base, handler);
        await Assert.ThrowsAsync<ArgumentException>(() => client.EnrollAsync(code, "pc", "", default));
        Assert.Empty(handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ApiErrorKind.Unauthorized, false)]
    [InlineData(HttpStatusCode.TooManyRequests, ApiErrorKind.RateLimited, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ApiErrorKind.ServerError, true)]
    [InlineData(HttpStatusCode.Conflict, ApiErrorKind.Conflict, false)]
    [InlineData(HttpStatusCode.Found, ApiErrorKind.InvalidResponse, false)]
    public async Task Http_errors_map_to_kinds(HttpStatusCode code, ApiErrorKind kind, bool transient)
    {
        var handler = new FakeHandler((_, _) => new HttpResponseMessage(code) { Content = new StringContent("not json") });
        using var client = new FilterPhoneApiClient(Base, handler);
        var e = await Assert.ThrowsAsync<ApiException>(() => client.GetDeviceAsync("token-token-token-token", default));
        Assert.Equal(kind, e.Kind);
        Assert.Equal(transient, e.IsTransient);
        Assert.Null(e.ServerMessage);
    }

    [Fact]
    public async Task Network_failure_is_transient()
    {
        var handler = new FakeHandler((_, _) => throw new HttpRequestException("connection refused"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var e = await Assert.ThrowsAsync<ApiException>(() => client.GetDeviceAsync("tok", default));
        Assert.Equal(ApiErrorKind.Network, e.Kind);
        Assert.True(e.IsTransient);
    }

    [Fact]
    public async Task Timeout_is_reported_as_timeout()
    {
        var handler = new FakeHandler((_, _) => throw new TaskCanceledException("timeout"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var e = await Assert.ThrowsAsync<ApiException>(() => client.GetDeviceAsync("tok", default));
        Assert.Equal(ApiErrorKind.Timeout, e.Kind);
    }

    [Fact]
    public async Task Device_status_reads_the_state_and_support_number()
    {
        var handler = new FakeHandler((req, _) =>
        {
            Assert.Equal("Bearer secret-token", req.Headers.Authorization!.ToString());
            return FakeHandler.Json(HttpStatusCode.OK, """
                {"device_id": 3, "name": "pc", "status": "active", "level": 1, "level_name": "מחמיר", "server_time": 1700000000,
                 "message": "", "vpn_ip": "10.8.0.10", "via_vpn": true, "heartbeat_interval_s": 900,
                 "support": {"unread": 0, "whatsapp": "972500000000"}}
                """);
        });
        using var client = new FilterPhoneApiClient(Base, handler);
        var d = await client.GetDeviceAsync("secret-token", default);
        Assert.True(d.IsActive);
        Assert.Equal(900, d.HeartbeatIntervalSeconds);
        Assert.Equal("972500000000", d.SupportWhatsApp);
    }

    [Fact]
    public async Task Heartbeat_reports_windows_layers_and_reads_the_dashboard_controls()
    {
        const string key = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
            "{\"status\": \"active\", \"policy_version\": 1, \"interval_s\": 900, \"message\": \"\"," +
            "\"windows\": {\"chrome_only\": true, \"block_store\": false, \"block_copilot\": true, " +
            "\"removal_key\": \"" + key + "\"}}"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var r = await client.HeartbeatAsync("tok", new HeartbeatReport
        {
            AppVersion = "1.0.0",
            DeviceUid = "0123456789abcdef",
            WantRemovalKey = true,
            Windows = new WindowsReport("Protected", "Professional", "22631", 1_700_000_000,
                new Dictionary<string, string> { ["chrome_only"] = "ok", ["store_block"] = "unsupported", ["secret"] = "x" }),
        }, default);
        Assert.True(r.Controls!.ChromeOnly);
        Assert.False(r.Controls.BlockStore);
        Assert.True(r.Controls.Extra("block_copilot"));
        Assert.False(r.Controls.Extra("block_removable"));
        Assert.Equal(key, r.RemovalKey);
        Assert.DoesNotContain(key, r.ToString(), StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(handler.Calls[0].Body!);
        var win = doc.RootElement.GetProperty("windows");
        Assert.Equal("ok", win.GetProperty("chrome_only").GetString());
        Assert.Equal("unsupported", win.GetProperty("store_block").GetString());
        Assert.Equal("Professional", win.GetProperty("edition").GetString());
        Assert.False(win.TryGetProperty("secret", out _));            // only known layers are sent
        Assert.True(doc.RootElement.GetProperty("want_removal_key").GetBoolean());
    }

    [Fact]
    public async Task Heartbeat_from_an_older_server_keeps_restrictions_on_and_has_no_key()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
            "{\"status\": \"active\", \"policy_version\": 1, \"interval_s\": 900, \"message\": \"\"," +
            "\"windows\": {\"chrome_only\": \"no\", \"removal_key\": \"short\"}}"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var r = await client.HeartbeatAsync("tok", new HeartbeatReport { AppVersion = "1", DeviceUid = "0123456789abcdef" }, default);
        Assert.True(r.Controls!.ChromeOnly && r.Controls.BlockStore);   // malformed values never weaken protection
        Assert.All(DesktopControls.ExtraNames, n => Assert.False(r.Controls.Extra(n)));
        Assert.Null(r.RemovalKey);
        using var doc = JsonDocument.Parse(handler.Calls[0].Body!);
        Assert.False(doc.RootElement.TryGetProperty("want_removal_key", out _));

        var old = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
            "{\"status\": \"active\", \"policy_version\": 1, \"interval_s\": 900, \"message\": \"\"}"));
        using var oldClient = new FilterPhoneApiClient(Base, old);
        var o = await oldClient.HeartbeatAsync("tok", new HeartbeatReport { AppVersion = "1", DeviceUid = "0123456789abcdef" }, default);
        Assert.Null(o.Controls);
        Assert.Null(o.RemovalKey);
    }

    [Theory]
    [InlineData(", \"block_ads\": true", true)]
    [InlineData(", \"block_ads\": false", false)]
    [InlineData("", true)]                                  // on unless the dashboard turned it off
    public async Task Heartbeat_reads_ad_blocking(string field, bool on)
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
            "{\"status\": \"active\", \"policy_version\": 1, \"interval_s\": 900, \"message\": \"\"," +
            "\"windows\": {\"chrome_only\": true, \"block_store\": true" + field + "}}"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var r = await client.HeartbeatAsync("tok", new HeartbeatReport { AppVersion = "1", DeviceUid = "0123456789abcdef" }, default);
        Assert.Equal(on, r.Controls!.BlockAds);
    }

    [Fact]
    public async Task Heartbeat_reads_the_settings_of_the_extension_in_chrome()
    {
        const string token = "7-0123456789abcdefABCDEF";
        async Task<ChromeFilter?> Read(string chrome)
        {
            var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
                "{\"status\": \"active\", \"interval_s\": 900, \"windows\": {\"chrome_only\": true" + chrome + "}}"));
            using var client = new FilterPhoneApiClient(Base, handler);
            var r = await client.HeartbeatAsync("tok", new HeartbeatReport { AppVersion = "1", DeviceUid = "0123456789abcdef" }, default);
            Assert.DoesNotContain(token, r.ToString(), StringComparison.Ordinal);
            return r.Controls!.Chrome;
        }

        Assert.Null(await Read(""));                              // an older server
        var all = await Read(", \"chrome\": {\"server\": \"https://" + Base.Host + "\", \"token\": \"" + token + "\", \"level\": 2, " +
            "\"images\": \"filter\", \"video\": \"allow\", \"youtube\": \"filtered\", \"web\": \"clean\", \"shorts\": \"block\", \"googleImages\": \"block\"}");
        Assert.Equal(2, all!.Level);
        Assert.Equal(ChromeFilter.TextNames.Order(), all.Text.Keys.Order());
        Assert.Equal(("https://" + Base.Host, token, "allow", "clean"), (all.Text["server"], all.Text["token"], all.Text["video"], all.Text["web"]));

        // What is not known is left out, and picture addresses never go to another server.
        var bad = await Read(", \"chrome\": {\"server\": \"https://other.example\", \"token\": \"" + token + "\", \"level\": 9, " +
            "\"video\": \"off\", \"web\": 3, \"images\": \"hide\"}");
        Assert.Null(bad!.Level);
        Assert.Equal(["images"], bad.Text.Keys);
    }

    [Theory]
    [InlineData("", true, "")]                                                       // an older server
    [InlineData(", \"app_store\": false, \"store_off\": []", false, "")]
    [InlineData(", \"app_store\": true, \"store_off\": [\"chatgpt\", 3, \"../x\", \"gemini\"]", true, "chatgpt,gemini")]
    public async Task Heartbeat_reads_whether_the_store_is_on_and_what_it_leaves_out(string sent, bool on, string off)
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
            "{\"status\": \"active\", \"interval_s\": 900, \"windows\": {\"chrome_only\": true" + sent + "}}"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var r = await client.HeartbeatAsync("tok", new HeartbeatReport { AppVersion = "1", DeviceUid = "0123456789abcdef" }, default);
        Assert.Equal((on, off), (r.Controls!.AppStore, string.Join(',', r.Controls.StoreOff)));
    }

    [Fact]
    public async Task Articles_are_downloaded_only_when_the_list_changed()
    {
        var handler = new FakeHandler((request, _) => FakeHandler.Json(HttpStatusCode.OK,
            request.RequestUri!.Query == "?rev=abc" ? "{\"rev\": \"abc\"}" : "{\"rev\": \"abc\", \"articles\": [{\"id\": \"d1\"}]}"));
        using var client = new FilterPhoneApiClient(Base, handler);
        Assert.Contains("d1", await client.GetArticlesAsync("", default), StringComparison.Ordinal);
        Assert.Null(await client.GetArticlesAsync("abc", default));
    }

    [Fact]
    public async Task Heartbeat_reads_a_dashboard_pause_and_its_end_time()
    {
        var until = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds();
        var handler = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
            "{\"status\": \"active\", \"policy_version\": 1, \"interval_s\": 900, \"message\": \"\"," +
            $"\"paused\": {{\"until\": {until}, \"reason\": \"maintenance\"}}}}"));
        using var client = new FilterPhoneApiClient(Base, handler);
        var r = await client.HeartbeatAsync("tok", new HeartbeatReport { AppVersion = "1", DeviceUid = "0123456789abcdef" }, default);
        Assert.Equal(until, r.PausedUntil!.Value.ToUnixTimeSeconds());
        Assert.True(r.IsPaused(DateTimeOffset.UtcNow));
        Assert.False(r.IsPaused(DateTimeOffset.UtcNow.AddHours(1)));

        // No pause block => not paused (older server, or an active PC).
        var none = new FakeHandler((_, _) => FakeHandler.Json(HttpStatusCode.OK,
            "{\"status\": \"active\", \"policy_version\": 1, \"interval_s\": 900, \"message\": \"\"}"));
        using var noneClient = new FilterPhoneApiClient(Base, none);
        var n = await noneClient.HeartbeatAsync("tok", new HeartbeatReport { AppVersion = "1", DeviceUid = "0123456789abcdef" }, default);
        Assert.Null(n.PausedUntil);
        Assert.False(n.IsPaused(DateTimeOffset.UtcNow));
    }
}
