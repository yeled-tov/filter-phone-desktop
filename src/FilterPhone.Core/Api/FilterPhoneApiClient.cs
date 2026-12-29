using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FilterPhone.Core.Api;

/// <summary>
/// Client for the device-facing FilterPhone API. Routes, bodies and responses follow
/// server/filterphone/api/app.py and service.py in yeled-tov/filterphone (verified, not assumed).
/// Authentication: <c>Authorization: Bearer &lt;device token&gt;</c>.
/// </summary>
public sealed partial class FilterPhoneApiClient : IDisposable
{
    public const int MaxResponseBytes = 1_000_000;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions BodyOptions = new() { WriteIndented = false };

    private readonly HttpClient _http;
    private readonly Uri _base;

    public FilterPhoneApiClient(Uri baseUrl, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        _base = baseUrl;
        _http = new HttpClient(handler ?? CreateHandler(), disposeHandler: true)
        {
            Timeout = RequestTimeout,
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FilterPhone-Desktop", ProductConfig.Version));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public Uri BaseUrl => _base;

    private static SocketsHttpHandler CreateHandler() =>
        new()
        {
            AllowAutoRedirect = false,              // the API never redirects; a redirect is treated as an error
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseProxy = false,                       // a user-level proxy must not sit between the service and the API
            UseCookies = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
            },
        };

    // ------------------------------------------------------------------ enrolment

    /// <summary>
    /// <c>POST /v1/enroll</c> with an activation code, or <c>POST /v1/transfer</c> for a device-replacement
    /// code (prefix "FPT-", same rule as the Android app). Only non-identifying metadata is sent.
    /// </summary>
    public async Task<EnrollmentResult> EnrollAsync(string code, string deviceName, string deviceUid, CancellationToken ct)
    {
        var trimmed = code.Trim();
        if (!IsPlausibleCode(trimmed))
        {
            throw new ArgumentException("Activation code format is invalid.", nameof(code));
        }
        var isTransfer = trimmed.StartsWith("FPT-", StringComparison.OrdinalIgnoreCase);
        var body = new Dictionary<string, object?>
        {
            [isTransfer ? "token" : "code"] = trimmed,
            ["public_key"] = UnusedKey(),
            ["name"] = Clip(deviceName, 60),
            ["platform"] = ProductConfig.Platform,
            ["app_version"] = Clip(ProductConfig.Version, 20),
        };
        if (deviceUid.Length > 0)
        {
            body["device_uid"] = deviceUid;
        }
        using var doc = await SendAsync(HttpMethod.Post, isTransfer ? "/v1/transfer" : "/v1/enroll", null, body, ct)
            .ConfigureAwait(false);
        var root = doc.RootElement;
        var token = Json.String(root, "token");
        if (token.Length is < 20 or > 200)
        {
            throw new ApiException(ApiErrorKind.InvalidResponse, 201, null);
        }
        return new EnrollmentResult(Json.Int(root, "device_id"), token, Json.String(root, "status", "active"),
            Json.Int(root, "level"), Json.String(root, "level_name"));
    }

    /// <summary>
    /// The server registers every device with a WireGuard public key (phones filter through its VPN). A PC has no VPN,
    /// so it sends random bytes: nobody holds a private key for them, and nothing can ever connect with them.
    /// </summary>
    private static string UnusedKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary><c>GET /v1/catalog</c>: what a computer can filter and block, for the registration form.</summary>
    public async Task<Catalog> GetCatalogAsync(CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/v1/catalog?platform=" + ProductConfig.Platform, null, null, ct).ConfigureAwait(false);
        return Catalog.Parse(doc.RootElement);
    }

    /// <summary>
    /// <c>POST /v1/register</c>: a registration request (like the phone app's). The PC gets a device token but
    /// no filtering until the administrator approves the request in the dashboard (usually after payment).
    /// </summary>
    public async Task<RegistrationResult> RegisterAsync(RegistrationForm form, string deviceUid, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (form.Problem() is { } problem)
        {
            throw new ArgumentException(problem, nameof(form));
        }
        var body = new Dictionary<string, object?>
        {
            ["name"] = Clip(form.Name, 80),
            ["phone"] = Clip(form.Phone, 30),
            ["email"] = Clip(form.Email, 200),
            ["level"] = form.Level,
            ["options"] = form.Options.Distinct(StringComparer.Ordinal).Take(100).ToArray(),
            ["web_level"] = form.WebLevel,
            ["desktop"] = form.Desktop,
            ["note"] = Clip(form.Note, 1500),
            ["public_key"] = UnusedKey(),
            ["device_name"] = Clip(form.DeviceName, 60),
            ["platform"] = ProductConfig.Platform,
            ["app_version"] = Clip(ProductConfig.Version, 20),
        };
        if (deviceUid.Length > 0)
        {
            body["device_uid"] = deviceUid;
        }
        using var doc = await SendAsync(HttpMethod.Post, "/v1/register", null, body, ct).ConfigureAwait(false);
        var root = doc.RootElement;
        var token = Json.String(root, "token");
        if (token.Length is < 20 or > 200 || Json.Int(root, "device_id") <= 0)
        {
            throw new ApiException(ApiErrorKind.InvalidResponse, 201, null);
        }
        return new RegistrationResult(Json.Int(root, "device_id"), token, Json.String(root, "status", "pending"),
            Json.Int(root, "request_id"), Json.String(root, "message"));
    }

    /// <summary><c>DELETE /v1/device</c>: cancels a registration that was not approved yet.</summary>
    public async Task CancelRegistrationAsync(string token, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Delete, "/v1/device", token, null, ct).ConfigureAwait(false);
    }

    /// <summary>Activation codes: "XXXXX-XXXXX" (6-32 chars per the API); transfer codes: "FPT-" + token.</summary>
    public static bool IsPlausibleCode(string code) =>
        code.Length is >= 6 and <= 80 && CodePattern().IsMatch(code)
        && (code.StartsWith("FPT-", StringComparison.OrdinalIgnoreCase) || code.Length <= 32);

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex CodePattern();

    // ------------------------------------------------------------------ device

    /// <summary><c>GET /v1/device</c>.</summary>
    public async Task<DeviceInfo> GetDeviceAsync(string token, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/v1/device", token, null, ct).ConfigureAwait(false);
        var r = doc.RootElement;
        var support = r.TryGetProperty("support", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        var wa = support.ValueKind == JsonValueKind.Object ? Json.String(support, "whatsapp") : string.Empty;
        return new DeviceInfo(
            Json.Int(r, "device_id"), Json.String(r, "name"), Json.String(r, "status"), Json.Int(r, "level"),
            Json.String(r, "level_name"), Json.String(r, "message"),
            Math.Clamp(Json.Int(r, "heartbeat_interval_s", 900), 300, 86_400), wa, Json.Long(r, "server_time"));
    }

    /// <summary><c>POST /v1/device/heartbeat</c>.</summary>
    public async Task<HeartbeatResult> HeartbeatAsync(string token, HeartbeatReport report, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(report);
        using var doc = await SendAsync(HttpMethod.Post, "/v1/device/heartbeat", token, report.ToJsonBody(), ct)
            .ConfigureAwait(false);
        var r = doc.RootElement;
        DesktopControls? controls = null;
        string? removalKey = null;
        if (r.TryGetProperty("windows", out var w) && w.ValueKind == JsonValueKind.Object)
        {
            // A missing or malformed value never weakens protection: it keeps the restriction on.
            // chrome_only / block_store default to on when missing (never weaken those); the extra toggles are
            // opt-in, so a missing value means off.
            var extras = DesktopControls.ExtraNames.ToDictionary(n => n, n => Json.Bool(w, n) ?? false, StringComparer.Ordinal);
            string? dns = null;
            if (w.TryGetProperty("dns", out var d) && d.ValueKind == JsonValueKind.Object
                && Json.String(d, "template") is var template && Network.SecureDns.IsValidTemplate(template, _base))
            {
                dns = template;
            }
            controls = new DesktopControls(Json.Bool(w, "chrome_only") ?? true, Json.Bool(w, "block_store") ?? true, extras)
            {
                BlockAds = Json.Bool(w, "block_ads") ?? true,
                AppStore = Json.Bool(w, "app_store") ?? true,
                StoreOff = w.TryGetProperty("store_off", out var off) && off.ValueKind == JsonValueKind.Array
                    ? [.. off.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(Catalog.IsOptionId).Take(100)] : [],
                DnsTemplate = dns,
                Chrome = w.TryGetProperty("chrome", out var c) && c.ValueKind == JsonValueKind.Object ? ChromeFilter.Parse(c, _base) : null,
            };
            var key = Json.String(w, "removal_key");
            removalKey = Removal.RemovalCode.IsValidKey(key) ? key : null;
        }
        DateTimeOffset? pausedUntil = null;
        if (r.TryGetProperty("paused", out var pz) && pz.ValueKind == JsonValueKind.Object
            && pz.TryGetProperty("until", out var untilEl) && untilEl.ValueKind == JsonValueKind.Number
            && untilEl.TryGetInt64(out var untilSec) && untilSec > 0)
        {
            pausedUntil = DateTimeOffset.FromUnixTimeSeconds(untilSec);
        }
        return new HeartbeatResult(Json.String(r, "status"), Json.NullableInt(r, "policy_version"),
            Math.Clamp(Json.Int(r, "interval_s", 900), 300, 86_400), Json.String(r, "message"))
        {
            Controls = controls,
            RemovalKey = removalKey,
            PausedUntil = pausedUntil,
        };
    }

    /// <summary>
    /// Asks this PC's filtering DNS address for the A record of <paramref name="name"/>, the way Chrome
    /// does (RFC 8484 POST). Returns the addresses (empty for NXDOMAIN); throws <see cref="ApiException"/> when the
    /// address refuses the PC (403), the server cannot be reached, or the answer is not a DNS response.
    /// </summary>
    public async Task<IReadOnlyList<IPAddress>> ResolveSecureAsync(string template, string name, CancellationToken ct)
    {
        if (!Network.SecureDns.IsValidTemplate(template, _base))
        {
            throw new ApiException(ApiErrorKind.InvalidResponse, 0, null);
        }
        var id = (ushort)RandomNumberGenerator.GetInt32(1, 65536);
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(template));
        req.Content = new ByteArrayContent(Network.SecureDns.Query(name, id));
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
        req.Headers.Accept.Clear();
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
        HttpResponseMessage res;
        try
        {
            res = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new ApiException(ApiErrorKind.Timeout, 0, null, e);
        }
        catch (HttpRequestException e)
        {
            throw new ApiException(ApiErrorKind.Network, 0, null, e);
        }
        using (res)
        {
            if (!res.IsSuccessStatusCode)
            {
                throw new ApiException(ApiException.FromStatus(res.StatusCode), (int)res.StatusCode, null);
            }
            var bytes = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return Network.SecureDns.Answers(bytes, id) ?? throw new ApiException(ApiErrorKind.InvalidResponse, (int)res.StatusCode, null);
        }
    }

    // ------------------------------------------------------------------ articles

    /// <summary>
    /// The articles of the home screen, as the server's JSON; null when <paramref name="rev"/> (of the kept copy) is still
    /// the newest.
    /// </summary>
    public async Task<string?> GetArticlesAsync(string rev, CancellationToken ct)
    {
        using var doc = await SendAsync(HttpMethod.Get, "/v1/articles?rev=" + Uri.EscapeDataString(rev), null, null, ct).ConfigureAwait(false);
        return doc.RootElement.TryGetProperty("articles", out var a) && a.ValueKind == JsonValueKind.Array ? doc.RootElement.GetRawText() : null;
    }

    // ------------------------------------------------------------------ transport

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, string? token,
        Dictionary<string, object?>? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, new Uri(_base, path));
        if (token is not null)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (body is not null)
        {
            req.Content = new StringContent(JsonSerializer.Serialize(body, BodyOptions), Encoding.UTF8, "application/json");
        }

        HttpResponseMessage res;
        try
        {
            res = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new ApiException(ApiErrorKind.Timeout, 0, null, e);
        }
        catch (HttpRequestException e)
        {
            var kind = e.InnerException is AuthenticationException || e.HttpRequestError == HttpRequestError.SecureConnectionError
                ? ApiErrorKind.Tls
                : ApiErrorKind.Network;
            throw new ApiException(kind, 0, null, e);
        }

        using (res)
        {
            byte[] bytes;
            try
            {
                bytes = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                throw new ApiException(ApiErrorKind.Network, (int)res.StatusCode, null, e);
            }
            JsonDocument? doc = null;
            if (bytes.Length > 0)
            {
                try
                {
                    doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
                }
                catch (JsonException)
                {
                    doc = null;
                }
            }
            var status = (int)res.StatusCode;
            if (status is >= 200 and < 300)
            {
                if (status == 204)
                {
                    doc?.Dispose();
                    return JsonDocument.Parse("{}");
                }
                if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    doc?.Dispose();
                    throw new ApiException(ApiErrorKind.InvalidResponse, status, null);
                }
                return doc;
            }
            string? message = null;
            if (doc is not null && doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                var m = Json.String(doc.RootElement, "error");
                message = m.Length is > 0 and <= 500 ? m : null;
            }
            doc?.Dispose();
            throw new ApiException(ApiException.FromStatus(res.StatusCode), status, message);
        }
    }

    private static string Clip(string s, int max)
    {
        s = s.Trim();
        return s.Length <= max ? s : s[..max];
    }

    public void Dispose() => _http.Dispose();
}
