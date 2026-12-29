using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FilterPhone.Core.Api;

namespace FilterPhone.Core.Tests;

/// <summary>
/// Contract tests against the real FilterPhone API code (tests/contract/backend_harness.py runs
/// yeled-tov/filterphone/server at a pinned commit with its own WireGuard/Redis test doubles).
/// Run with: dotnet test --filter Category=Contract, with FP_CONTRACT_INFO pointing at the harness info file.
/// These tests fail (they do not silently pass) when the harness is not running.
/// </summary>
[Trait("Category", "Contract")]
public sealed class BackendContractTests : IDisposable
{
    private readonly Info _info;
    private readonly FilterPhoneApiClient _client;

    private sealed record Info(string BaseUrl, string Code, string AdminUser, string AdminPassword);

    public BackendContractTests()
    {
        var path = Environment.GetEnvironmentVariable("FP_CONTRACT_INFO");
        Assert.False(string.IsNullOrEmpty(path), "FP_CONTRACT_INFO is not set: start tests/contract/backend_harness.py first.");
        using var doc = JsonDocument.Parse(File.ReadAllText(path!));
        var r = doc.RootElement;
        _info = new Info(r.GetProperty("base_url").GetString()!, r.GetProperty("code").GetString()!,
            r.GetProperty("admin_user").GetString()!, r.GetProperty("admin_password").GetString()!);
        _client = new FilterPhoneApiClient(new Uri(_info.BaseUrl));
    }

    public void Dispose() => _client.Dispose();

    private static string Uid() => Convert.ToHexStringLower(Guid.NewGuid().ToByteArray());

    [Fact]
    public async Task Invalid_activation_code_is_refused()
    {
        var e = await Assert.ThrowsAsync<ApiException>(() => _client.EnrollAsync("WRONG-CODE1", "pc", Uid(), default));
        Assert.Equal(ApiErrorKind.Forbidden, e.Kind);
        Assert.False(string.IsNullOrEmpty(e.ServerMessage));
    }

    [Fact]
    public async Task Valid_enrollment_activates_a_pc_without_a_vpn()
    {
        var result = await _client.EnrollAsync(_info.Code, "Contract PC", Uid(), default);
        Assert.Equal("active", result.Status);
        Assert.Equal(2, result.Level);

        var device = await _client.GetDeviceAsync(result.Token, default);
        Assert.True(device.IsActive);
        Assert.Equal(result.DeviceId, device.DeviceId);

        var other = await _client.EnrollAsync(_info.Code, "Another PC", Uid(), default);
        Assert.NotEqual(result.DeviceId, other.DeviceId);
        Assert.NotEqual(result.Token, other.Token);
    }

    [Fact]
    public async Task Invalid_token_is_unauthorized()
    {
        var e = await Assert.ThrowsAsync<ApiException>(() => _client.GetDeviceAsync("not-a-real-token-not-a-real-token", default));
        Assert.Equal(ApiErrorKind.Unauthorized, e.Kind);
    }

    [Fact]
    public async Task Heartbeat_gives_the_pc_its_own_filtering_dns_address()
    {
        var r = await _client.EnrollAsync(_info.Code, "HB", Uid(), default);
        var report = new HeartbeatReport
        {
            AppVersion = ProductConfig.Version,
            DeviceUid = Uid(),
            Windows = new WindowsReport("Connecting", "Professional", "22631", null, new Dictionary<string, string>()),
        };
        var hb = await _client.HeartbeatAsync(r.Token, report, default);
        Assert.Equal("active", hb.Status);
        Assert.NotNull(hb.PolicyVersion);
        Assert.True(hb.Controls!.BlockAds);
        Assert.Null(hb.Controls.DnsTemplate);        // the harness has another address than the one in the template: refused

        // The address itself, as the server sends it to a PC that talks to the real host.
        using var http = new HttpClient { BaseAddress = new Uri(_info.BaseUrl) };
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", r.Token);
        var raw = await http.PostAsJsonAsync("/v1/device/heartbeat", new { app_version = "1", windows = new { overall = "Connecting", mode = "light" } });
        var template = (await raw.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("windows").GetProperty("dns").GetProperty("template").GetString();
        Assert.Contains($"/dns-query/{r.DeviceId}-", template, StringComparison.Ordinal);
        Assert.True(Network.SecureDns.IsValidTemplate(template, new Uri("https://api.filterphone.com")), template);

        // What the extension in Chrome enforces (its server is refused here for the same reason as the DNS address).
        Assert.InRange(hb.Controls.Chrome!.Level!.Value, 1, 3);
        Assert.Equal(["googleImages", "images", "shorts", "video", "web", "youtube"], hb.Controls.Chrome.Text.Keys.Order());
    }

    [Fact]
    public async Task The_articles_and_the_store_of_the_program()
    {
        var json = await _client.GetArticlesAsync("", default);
        var library = FilterPhone.Core.Articles.ArticleLibrary.Parse(json!);
        Assert.True(library.Daily.Count > 50 && library.Weekly.Count > 10, $"{library.Daily.Count} daily, {library.Weekly.Count} weekly");
        using var doc = System.Text.Json.JsonDocument.Parse(json!);
        Assert.Null(await _client.GetArticlesAsync(doc.RootElement.GetProperty("rev").GetString()!, default));

        var r = await _client.EnrollAsync(_info.Code, "Store", Uid(), default);
        var hb = await _client.HeartbeatAsync(r.Token, new HeartbeatReport { AppVersion = ProductConfig.Version, DeviceUid = Uid() }, default);
        Assert.True(hb.Controls!.AppStore);
        Assert.All(hb.Controls.StoreOff, id => Assert.NotNull(FilterPhone.Core.Store.StoreCatalog.Find(id)?.Address));
    }

    [Fact]
    public async Task Server_records_the_windows_platform()
    {
        var r = await _client.EnrollAsync(_info.Code, "Platform check", Uid(), default);
        using var http = new HttpClient { BaseAddress = new Uri(_info.BaseUrl) };
        var login = await http.PostAsJsonAsync("/v1/admin/login", new { username = _info.AdminUser, password = _info.AdminPassword });
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/v1/admin/devices/{r.DeviceId}");
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var detail = await http.SendAsync(req);
        detail.EnsureSuccessStatusCode();
        var json = await detail.Content.ReadAsStringAsync();
        Assert.Contains("\"platform\":\"windows\"", json.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    private async Task<HttpClient> AdminAsync()
    {
        var http = new HttpClient { BaseAddress = new Uri(_info.BaseUrl) };
        var login = await http.PostAsJsonAsync("/v1/admin/login", new { username = _info.AdminUser, password = _info.AdminPassword });
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    /// <summary>
    /// The computers tab (server: api/removal.py, DeviceSettings.desktop). Against a server that has it, the
    /// dashboard's controls reach the PC and a removal code issued by the dashboard verifies on the PC with the
    /// key the server sent. Against an older server, the PC must see no controls and no key, so it neither
    /// relaxes anything nor ever requires a code that could not be issued.
    /// </summary>
    [Fact]
    public async Task Dashboard_controls_and_removal_codes_round_trip_or_are_absent_on_an_older_server()
    {
        var r = await _client.EnrollAsync(_info.Code, "Removal check", Uid(), default);
        var report = new HeartbeatReport
        {
            AppVersion = ProductConfig.Version,
            DeviceUid = Uid(),
            WantRemovalKey = true,
            Windows = new WindowsReport("Protected", "Professional", "22631", null,
                Status.Layers.All.ToDictionary(l => l, _ => "ok")),
        };
        var hb = await _client.HeartbeatAsync(r.Token, report, default);
        using var admin = await AdminAsync();
        var issue = await admin.PostAsync($"/v1/admin/devices/{r.DeviceId}/removal-code", null);
        if (hb.Controls is null)
        {
            Assert.Null(hb.RemovalKey);
            Assert.False(issue.IsSuccessStatusCode);
            return;
        }

        Assert.True(hb.Controls!.ChromeOnly && hb.Controls.BlockStore);
        Assert.NotNull(hb.RemovalKey);
        issue.EnsureSuccessStatusCode();
        var code = (await issue.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
        Assert.True(Removal.RemovalCode.Verify(hb.RemovalKey, r.DeviceId, code, DateTimeOffset.UtcNow));
        Assert.False(Removal.RemovalCode.Verify(hb.RemovalKey, r.DeviceId + 1, code, DateTimeOffset.UtcNow));

        var patch = await admin.PatchAsJsonAsync($"/v1/admin/devices/{r.DeviceId}", new { desktop = new { block_store = false } });
        patch.EnsureSuccessStatusCode();
        var after = await _client.HeartbeatAsync(r.Token, report with { WantRemovalKey = false }, default);
        Assert.True(after.Controls!.ChromeOnly);
        Assert.False(after.Controls.BlockStore);
        Assert.Null(after.RemovalKey);                     // sent only when the PC asks for it

        var detail = await admin.GetStringAsync($"/v1/admin/devices/{r.DeviceId}");
        Assert.DoesNotContain(hb.RemovalKey!, detail, StringComparison.Ordinal);   // the dashboard never shows the key
        Assert.Contains("\"store_block\":\"ok\"", detail.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pc_registers_waits_and_is_active_after_approval()
    {
        var catalog = await _client.GetCatalogAsync(default);
        Assert.Equal([1, 2, 3], catalog.Levels.Select(l => l.Level));
        var option = catalog.ForPc.First(o => o.Popular && o.Id != "video_off");

        Assert.Contains("clean", catalog.WebLevels.Select(w => w.Id));
        Assert.Equal(["allow", "block", "filter"], catalog.Video.Select(v => v.Id).Order());
        Assert.Equal(["allow", "filtered", "block"], catalog.YouTube.Select(v => v.Id));
        Assert.Contains("block_downloads", catalog.Settings.Select(s => s.Id));

        var form = new RegistrationForm("בדיקת הרשמה", "050-7654321", "", 2, [option.Id, "youtube_filtered"], "", "מחשב בדיקה")
        {
            WebLevel = "clean",
            Desktop = new Dictionary<string, bool> { ["video_open"] = true, ["block_downloads"] = true },
        };
        var reg = await _client.RegisterAsync(form, Uid(), default);
        Assert.Equal("pending", reg.Status);
        Assert.Equal("pending", (await _client.GetDeviceAsync(reg.Token, default)).Status);

        using var admin = await AdminAsync();
        var requests = await admin.GetFromJsonAsync<JsonElement>("/v1/admin/requests");
        var request = requests.EnumerateArray().Single(r => r.GetProperty("device_id").GetInt32() == reg.DeviceId);
        Assert.Equal("windows", request.GetProperty("platform").GetString());
        var approve = await admin.PostAsJsonAsync($"/v1/admin/requests/{request.GetProperty("id").GetInt32()}/approve",
            new { level = 2, options = new[] { option.Id, "youtube_filtered" }, payment = "paid" });
        approve.EnsureSuccessStatusCode();

        var device = await _client.GetDeviceAsync(reg.Token, default);
        Assert.True(device.IsActive);
        var hb = await _client.HeartbeatAsync(reg.Token, new HeartbeatReport
        {
            AppVersion = ProductConfig.Version,
            DeviceUid = Uid(),
            Windows = new WindowsReport("Connecting", "Professional", "22631", null, new Dictionary<string, string>()),
        }, default);
        Assert.Equal(("clean", "allow"), (hb.Controls!.Chrome!.Text["web"], hb.Controls.Chrome.Text["video"]));   // as chosen in the form
        Assert.Equal("filtered", hb.Controls.Chrome.Text["youtube"]);
        Assert.True(hb.Controls.Extra("block_downloads"));
    }

    [Fact]
    public async Task A_pending_registration_can_be_withdrawn()
    {
        var reg = await _client.RegisterAsync(new RegistrationForm("ביטול בקשה", "050-7654322", "", 1, [], "", ""), Uid(), default);
        await _client.CancelRegistrationAsync(reg.Token, default);
        var e = await Assert.ThrowsAsync<ApiException>(() => _client.GetDeviceAsync(reg.Token, default));
        Assert.Equal(ApiErrorKind.Unauthorized, e.Kind);
    }

    [Fact]
    public async Task Server_outage_is_a_transient_network_error()
    {
        using var dead = new FilterPhoneApiClient(new Uri("http://127.0.0.1:9"));
        var e = await Assert.ThrowsAsync<ApiException>(() => dead.GetDeviceAsync("token", default));
        Assert.True(e.Kind is ApiErrorKind.Network or ApiErrorKind.Timeout);
        Assert.True(e.IsTransient);
        Assert.Equal(0, e.Status);
        _ = HttpStatusCode.OK;
    }
}
