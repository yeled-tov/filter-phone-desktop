using System.Text.Json;
using System.Text.Json.Serialization;

namespace FilterPhone.Service.Infrastructure;

/// <summary>
/// Non-secret persistent state (state.json in the protected data folder). Secrets (the token) are
/// kept separately in <see cref="SecretStore"/>.
/// </summary>
internal sealed class MachineState
{
    public bool Enrolled { get; set; }
    public int? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public string? LevelName { get; set; }
    public string DeviceUid { get; set; } = string.Empty;
    public string? ServerStatus { get; set; }
    public string? ServerMessage { get; set; }
    public int? PolicyVersion { get; set; }
    public int HeartbeatIntervalSeconds { get; set; } = 900;
    public string SupportWhatsApp { get; set; } = string.Empty;

    public DateTimeOffset? ProtectedSince { get; set; }
    public DateTimeOffset? PausedUntil { get; set; }    // maintenance pause from the dashboard; also after a restart or an update

    public string? AppLockerMode { get; set; }          // "local" / "csp" when our policy is applied
    public string? AppLockerPolicySha256 { get; set; }  // which policy was applied (re-applied when the choice changes)
    public int? AppIdSvcOriginalStart { get; set; }
    public Dictionary<string, string?> PolicyBackup { get; set; } = [];

    public DateTimeOffset? RemovalAuthorizedUntil { get; set; }   // set when a valid removal code was entered
    // Original values of the optional Windows toggles, kept so each can be restored exactly when turned off.
    public Dictionary<string, string?> DesktopExtraBackup { get; set; } = [];
    public bool AdBlockForcelistOwned { get; set; }               // we added the ad-blocking extension to Chrome's force-install list
    public bool FilterExtensionOwned { get; set; }                // we added FilterPhone's picture filter to Chrome's force-install list
    public PendingRegistration? Registration { get; set; }        // a registration waiting for the administrator

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static MachineState Load()
    {
        try
        {
            if (File.Exists(Paths.StateFile))
            {
                return Parse(File.ReadAllBytes(Paths.StateFile));
            }
        }
        catch (JsonException)
        {
            // A corrupt state file must not stop protection; secrets and Chrome's settings live elsewhere, and the
            // server says who this PC is as long as its token is here (ProtectionEngine.RestoreRegistrationAsync).
        }
        return new MachineState();
    }

    internal static MachineState Parse(byte[] json) => JsonSerializer.Deserialize<MachineState>(json, Options) ?? new MachineState();

    public void Save() => SecureDirectory.WriteAllBytesAtomic(Paths.StateFile, JsonSerializer.SerializeToUtf8Bytes(this, Options));
}

/// <summary>What the customer sent in the registration form, kept until the administrator decides.</summary>
internal sealed class PendingRegistration
{
    public string Status { get; set; } = "pending";      // "pending" / "rejected"
    public string Message { get; set; } = string.Empty;
    public int RequestId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public int Level { get; set; }
    public List<string> Options { get; set; } = [];
    public string WebLevel { get; set; } = string.Empty;
    public Dictionary<string, bool> Desktop { get; set; } = [];
    public string Note { get; set; } = string.Empty;
    public DateTimeOffset SubmittedAt { get; set; }
    public DateTimeOffset? LastChecked { get; set; }
}
