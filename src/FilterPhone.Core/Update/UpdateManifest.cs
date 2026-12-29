using System.Text.Json;
using System.Text.Json.Serialization;

namespace FilterPhone.Core.Update;

/// <summary>
/// The update feed (a small JSON document served over HTTPS): the newest version, the HTTPS URL of its
/// installer, and the SHA-256 of that installer. Pure and cross-platform so it is unit-tested on every OS.
/// Two ways lead from here to an update: the user presses "update now" in the program, which downloads the
/// installer, checks the SHA-256 and starts it with Windows' own administrator prompt (<see cref="UpdateDownloader"/>);
/// or, in a signed build only, the service installs it by itself after verifying the publisher (UpdateManager).
/// </summary>
public sealed record UpdateManifest(Version Version, Uri Url, string Sha256)
{
    /// <summary>Parses the feed, returning null for anything malformed (a bad feed never triggers an update).</summary>
    public static UpdateManifest? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 64 * 1024)
        {
            return null;
        }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            if (!Version.TryParse(Str(r, "version"), out var version)
                || !Uri.TryCreate(Str(r, "url"), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            {
                return null;
            }
            var sha = Str(r, "sha256").ToLowerInvariant();
            return sha.Length == 64 && sha.All(Uri.IsHexDigit) ? new UpdateManifest(version, url, sha) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The installer comes from the same place as the feed: the releases of the same GitHub repository. (Another feed
    /// address, set at build time, must serve the installer from its own host.)
    /// </summary>
    public bool IsFrom(Uri feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        if (!string.Equals(Url.Host, feed.Host, StringComparison.OrdinalIgnoreCase) || Url.Port != feed.Port)
        {
            return false;
        }
        var releases = feed.AbsolutePath.IndexOf("/releases/", StringComparison.Ordinal);
        return releases < 0 || Url.AbsolutePath.StartsWith(feed.AbsolutePath[..(releases + "/releases/".Length)], StringComparison.Ordinal);
    }

    /// <summary>True when this feed offers a strictly newer version than <paramref name="currentVersion"/>.</summary>
    public bool IsNewerThan(string currentVersion) => IsNewer(Version, currentVersion);

    public static bool IsNewer(Version offered, string currentVersion) =>
        Version.TryParse((currentVersion ?? string.Empty).Split('-', '+')[0], out var current) && offered > current;

    private static string Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : string.Empty;
}

/// <summary>The automatic-update state the UI shows (service: UpdateManager).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UpdateState>))]
public enum UpdateState
{
    Unknown,
    Disabled,       // no feed configured
    UpToDate,
    Checking,
    Downloading,
    Available,      // a newer version exists; the user installs it from the program ("update now")
    Installing,
    Error,
}
