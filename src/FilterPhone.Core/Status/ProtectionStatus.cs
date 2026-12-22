using System.Text.Json.Serialization;

namespace FilterPhone.Core.Status;

[JsonConverter(typeof(JsonStringEnumConverter<CheckState>))]
public enum CheckState
{
    Unknown,
    Pending,
    Ok,
    Failed,
    Unsupported,
}

/// <summary>The independent protection layers. Each one is verified separately; none implies another.</summary>
public static class Layers
{
    public const string Enrollment = "enrollment";
    public const string Tunnel = "tunnel";               // tunnel service running + fresh WireGuard handshake
    public const string ServerPath = "server_path";      // server sees our API calls from the tunnel IP + traffic flows
    public const string KillSwitch = "kill_switch";      // fail-closed WFP filters installed
    public const string CaTrust = "ca_trust";            // filtering CA in LocalMachine\Root
    public const string Interception = "interception";   // HTTPS from the internet is presented by the filtering proxy
    public const string ImagePath = "image_path";        // an image request is handled by the filtering proxy
    public const string ChromeOnly = "chrome_only";      // other browsers blocked by Windows application control
    public const string ChromePolicy = "chrome_policy";  // Chrome machine policies (QUIC, DoH, proxy) applied
    public const string StoreBlock = "store_block";      // Microsoft Store app blocked (optional, chosen at install)
    // The light mode (no VPN): sites through the filtering DNS in Chrome, pictures checked inside Chrome.
    public const string SecureDns = "secure_dns";        // Chrome's secure-DNS policy set + this PC's DNS address answers
    public const string ChromeExtension = "chrome_extension";   // the on-device picture filter is installed in Chrome

    /// <summary>The VPN mode's layers (the filtering happens on the server).</summary>
    public static readonly string[] Vpn =
        [Enrollment, Tunnel, ServerPath, KillSwitch, CaTrust, Interception, ImagePath, ChromeOnly, ChromePolicy, StoreBlock];

    /// <summary>The light mode's layers.</summary>
    public static readonly string[] Light = [Enrollment, SecureDns, ChromeExtension, ChromeOnly, ChromePolicy, StoreBlock];

    public static readonly string[] All = [.. Vpn, SecureDns, ChromeExtension];

    public static IReadOnlyList<string> For(bool light) => light ? Light : Vpn;
}

public sealed record LayerCheck(string Layer, CheckState State, string Code, DateTimeOffset? CheckedAt)
{
    public static LayerCheck Unknown(string layer) => new(layer, CheckState.Unknown, "not_checked", null);
}

[JsonConverter(typeof(JsonStringEnumConverter<OverallState>))]
public enum OverallState
{
    NotEnrolled,
    AwaitingApproval,       // registration sent; waiting for the administrator (usually after payment)
    RegistrationRejected,
    SetupIncomplete,
    Connecting,
    Reconnecting,
    ServerUnavailable,
    FilteringTestFailed,
    AdminActionRequired,
    DeviceInactive,
    Paused,                 // the administrator paused protection from the dashboard (maintenance); everything stood down
    ProtectedWithLimitations,
    Protected,
}

/// <summary>Everything the UI needs to show. Contains no secrets (no token, key, code or CA private data).</summary>
public sealed record ProtectionSnapshot
{
    public required OverallState Overall { get; init; }
    public required IReadOnlyDictionary<string, LayerCheck> Checks { get; init; }
    public int? DeviceId { get; init; }
    public string? DeviceName { get; init; }
    public string? LevelName { get; init; }
    public string? ServerStatus { get; init; }
    public string? ServerMessage { get; init; }
    public string? TunnelAddress { get; init; }
    public DateTimeOffset? LastHandshake { get; init; }
    public DateTimeOffset? LastVerified { get; init; }
    public DateTimeOffset? ProtectedSince { get; init; }
    /// <summary>When Overall is Paused: the moment the dashboard-set maintenance pause ends; null otherwise.</summary>
    public DateTimeOffset? PausedUntil { get; init; }
    /// <summary>The light mode: no VPN; pictures are checked inside Chrome and sites through the filtering DNS.</summary>
    public bool LightMode { get; init; }
    public string Version { get; init; } = ProductConfig.Version;
    public string WindowsEdition { get; init; } = string.Empty;
    public string WindowsBuild { get; init; } = string.Empty;
    public string SupportWhatsApp { get; init; } = string.Empty;
    public bool SupportEmailConfigured { get; init; }
    public RegistrationInfo? Registration { get; init; }
    public FilterPhone.Core.Update.UpdateState Update { get; init; } = FilterPhone.Core.Update.UpdateState.Unknown;
    public string? UpdateVersion { get; init; }
    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Google Chrome is being downloaded and installed right now.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool InstallingChrome => Active && Has(Layers.ChromeOnly, "chrome_installing");

    /// <summary>
    /// Chrome was told to install the picture filter but has not yet: it downloads it only while it is open, so the
    /// app opens Chrome for the user.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ChromeMustOpen => Active && !InstallingChrome
        && (Has(Layers.ChromeExtension, "no_chrome_profile_yet") || Has(Layers.ChromeExtension, "not_installed_yet")
            || Has(Layers.ChromeExtension, "not_installed_in_chrome"));

    private bool Active => Overall is not (OverallState.NotEnrolled or OverallState.AwaitingApproval
        or OverallState.RegistrationRejected or OverallState.DeviceInactive or OverallState.Paused);

    private bool Has(string layer, string code) => Checks.TryGetValue(layer, out var c) && c.Code == code;
}

/// <summary>
/// A registration waiting for (or refused by) the administrator, as the customer sent it — shown on the
/// "waiting for approval" screen. Contains no secret.
/// </summary>
public sealed record RegistrationInfo
{
    public required string Status { get; init; }        // "pending" / "rejected"
    public string Message { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Phone { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public int Level { get; init; }
    public IReadOnlyList<string> Options { get; init; } = [];
    public string Note { get; init; } = string.Empty;
    public DateTimeOffset SubmittedAt { get; init; }
    public DateTimeOffset? LastChecked { get; init; }
}
