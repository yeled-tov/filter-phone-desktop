using System.Text.Json;

namespace FilterPhone.Core.Api;

/// <summary>Result of <c>POST /v1/enroll</c> or <c>POST /v1/transfer</c> (server: Services.enroll / transfer_enroll).</summary>
public sealed record EnrollmentResult(int DeviceId, string Token, string Status, int Level, string LevelName)
{
    public override string ToString() =>
        $"EnrollmentResult(device={DeviceId}, status={Status}, level={Level}, token=<redacted>)";
}

/// <summary>Subset of <c>GET /v1/device</c> (Services.device_status) that the desktop client uses.</summary>
public sealed record DeviceInfo(
    int DeviceId,
    string Name,
    string Status,
    int Level,
    string LevelName,
    string Message,
    int HeartbeatIntervalSeconds,
    string SupportWhatsApp,
    long ServerTime)
{
    public bool IsActive => Status == "active";
}

/// <summary><c>POST /v1/device/heartbeat</c> response (Services.heartbeat).</summary>
public sealed record HeartbeatResult(string Status, int? PolicyVersion, int IntervalSeconds, string Message)
{
    /// <summary>What the administrator set in the dashboard; null when the server does not send it.</summary>
    public DesktopControls? Controls { get; init; }

    /// <summary>This PC's removal-code key, sent only when the PC asked for it; null otherwise.</summary>
    public string? RemovalKey { get; init; }

    /// <summary>
    /// When the administrator paused protection from the dashboard (maintenance mode), the moment the pause
    /// expires; null when not paused. While paused the PC stands down completely and re-arms on its own at this
    /// time (or earlier, when the dashboard resumes it), so a missed heartbeat can never leave it paused forever.
    /// </summary>
    public DateTimeOffset? PausedUntil { get; init; }

    public bool IsPaused(DateTimeOffset now) => PausedUntil is { } until && now < until;

    public override string ToString() =>
        $"HeartbeatResult(status={Status}, policy={PolicyVersion}, controls={Controls}, paused={(PausedUntil is { } u ? u.ToString("u") : "no")}, removalKey={(RemovalKey is null ? "none" : "<redacted>")})";
}

/// <summary>
/// The dashboard's settings for a Windows PC (server: DeviceSettings.desktop). ChromeOnly and BlockStore are
/// applied only if the administrator also consented to them in the installer; the extra Windows toggles are
/// optional, off by default, and the administrator turns each one on or off per computer in the dashboard.
/// </summary>
public sealed record DesktopControls(bool ChromeOnly, bool BlockStore, IReadOnlyDictionary<string, bool> Extras)
{
    /// <summary>The optional Windows-only toggles the server can send (server: catalog.DESKTOP_DEFAULTS).</summary>
    public static readonly IReadOnlyList<string> ExtraNames =
        ["block_copilot", "block_widgets", "block_spotlight", "block_web_search", "block_removable"];

    public bool Extra(string name) => Extras.TryGetValue(name, out var on) && on;

    /// <summary>
    /// Ad blocking in Chrome by an extension the user manages from its own button (server: block_ads). On unless the
    /// dashboard turned it off.
    /// </summary>
    public bool BlockAds { get; init; } = true;

    /// <summary>
    /// This PC's own filtering DNS address (server: windows.dns.template), already checked to be
    /// on the product's API host (<see cref="Network.SecureDns.IsValidTemplate"/>); null when not sent or not valid.
    /// </summary>
    public string? DnsTemplate { get; init; }
}

/// <summary>What the PC verified, per protection layer, for the dashboard (server: heartbeat "windows").</summary>
public sealed record WindowsReport(string Overall, string Edition, string Build, long? ProtectedSince,
    IReadOnlyDictionary<string, string> Layers);

/// <summary>
/// What the desktop client reports in a heartbeat. Only fields the server keeps
/// (server/filterphone/api/service.py: sanitize_heartbeat) are sent; there is no personal content.
/// </summary>
public sealed record HeartbeatReport
{
    public required string AppVersion { get; init; }
    public required string DeviceUid { get; init; }
    public int? PolicyVersion { get; init; }
    public WindowsReport? Windows { get; init; }
    /// <summary>Ask the server for this PC's removal-code key (until the PC holds one).</summary>
    public bool WantRemovalKey { get; init; }

    internal Dictionary<string, object?> ToJsonBody()
    {
        var body = new Dictionary<string, object?>
        {
            ["app_version"] = AppVersion,
            ["device_uid"] = DeviceUid,
            ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        };
        AddIf(body, "policy_version", PolicyVersion);
        if (Windows is { } w)
        {
            var win = new Dictionary<string, object?>
            {
                ["overall"] = Truncate(w.Overall),
                ["edition"] = Truncate(w.Edition),
                ["build"] = Truncate(w.Build),
                ["mode"] = "light",        // the server's name for a PC without a VPN
            };
            AddIf(win, "protected_since", w.ProtectedSince);
            foreach (var (layer, state) in w.Layers)
            {
                if (Status.Layers.All.Contains(layer))
                {
                    win[layer] = state;
                }
            }
            body["windows"] = win;
        }
        if (WantRemovalKey)
        {
            body["want_removal_key"] = true;
        }
        return body;
    }

    private static string? Truncate(string? s) => s is null ? null : s.Length <= 80 ? s : s[..80];

    private static void AddIf(Dictionary<string, object?> d, string key, object? value)
    {
        if (value is not null)
        {
            d[key] = value;
        }
    }
}

internal static class Json
{
    public static string String(JsonElement o, string name, string fallback = "") =>
        o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? fallback : fallback;

    public static int Int(JsonElement o, string name, int fallback = 0) =>
        o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var v) ? v : fallback;

    public static int? NullableInt(JsonElement o, string name) =>
        o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var v) ? v : null;

    public static long Long(JsonElement o, string name) =>
        o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var v) ? v : 0;

    public static bool? Bool(JsonElement o, string name) =>
        o.TryGetProperty(name, out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : null;
}
