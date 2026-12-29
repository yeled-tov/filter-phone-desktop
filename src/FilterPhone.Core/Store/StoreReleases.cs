using System.Text.Json;
using System.Text.RegularExpressions;

namespace FilterPhone.Core.Store;

/// <summary>Reads from the makers' own pages which version is the newest. Null when the page is not what it used to be.</summary>
public static partial class StoreReleases
{
    /// <summary>The Document Foundation's list of versions: a folder for each.</summary>
    public static StoreRelease? LibreOffice(string page) =>
        LibreFolder().Matches(page).Select(m => Version.Parse(m.Groups[1].Value)).DefaultIfEmpty().Max() is { } v
            ? new StoreRelease(v.ToString(),
                new Uri($"https://download.documentfoundation.org/libreoffice/stable/{v}/win/x86_64/LibreOffice_{v}_Win_x86-64.msi"))
            : null;

    /// <summary>The list behind Adobe's download page.</summary>
    public static StoreRelease? AcrobatReader(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var version = doc.RootElement.GetProperty("products").GetProperty("reader")[0].GetProperty("version").GetString();
            if (version is null || !AdobeVersion().IsMatch(version))
            {
                return null;
            }
            var digits = version.Replace(".", "", StringComparison.Ordinal);
            return new StoreRelease(version,
                new Uri($"https://ardownload2.adobe.com/pub/adobe/acrobat/win/AcrobatDC/{digits}/AcroRdrDCx64{digits}_MUI.exe"));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether <paramref name="latest"/> is newer than what Windows lists as installed. Only the parts both have count: an
    /// installed 26.8.4.2 is the published 26.8.4. False when either is not a version.
    /// </summary>
    public static bool IsNewer(string? latest, string? installed)
    {
        var a = Parts(latest);
        var b = Parts(installed);
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] != b[i])
            {
                return a[i] > b[i];
            }
        }
        return false;
    }

    private static int[] Parts(string? version) =>
        version is not null && AnyVersion().IsMatch(version) ? [.. version.Split('.').Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture))] : [];

    [GeneratedRegex(@"href=""(\d+\.\d+\.\d+)/""")]
    private static partial Regex LibreFolder();

    [GeneratedRegex(@"^\d{2}\.\d{3}\.\d{5}$")]
    private static partial Regex AdobeVersion();

    [GeneratedRegex(@"^\d{1,8}(\.\d{1,8}){0,5}$")]
    private static partial Regex AnyVersion();
}
