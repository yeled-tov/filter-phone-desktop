using System.Text.RegularExpressions;

namespace FilterPhone.Core.Policy;

/// <summary>
/// Chrome starts without any extension — also the ones installed by policy — when it is launched with
/// "--disable-extensions", and can be told on the command line to resolve names by itself. No Chrome policy turns these
/// options off, so the service closes a Chrome that was started with one of them. Also: which Chrome is a person's own
/// open browser, and how to open it again.
/// </summary>
public static partial class ChromeCommandLine
{
    /// <summary>The command line of Chrome's main process switches off the picture filter or the filtering DNS.</summary>
    public static bool TurnsFilteringOff(string? commandLine) =>
        commandLine is not null && !ChildProcess().IsMatch(commandLine) && FilteringOff().IsMatch(commandLine);

    /// <summary>A browser on the screen: not one of Chrome's child processes, and not a Chrome that another program runs hidden.</summary>
    public static bool IsWindowed(string commandLine) => !ChildProcess().IsMatch(commandLine) && !Headless().IsMatch(commandLine);

    /// <summary>The options that open a Chrome that was just closed again, with its tabs, on the same data folder.</summary>
    public static IReadOnlyList<string> ToReopen(string commandLine)
    {
        var folder = DataFolder().Match(commandLine).Groups["folder"].Value;
        return folder.Length == 0 ? ["--restore-last-session"] : ["--restore-last-session", "--user-data-dir=" + folder];
    }

    // Chrome accepts "--", "-" and "/" before an option, in any letter case.
    [GeneratedRegex(@"(?:^|[\s""])(?:--?|/)(?:disable-extensions|disable-extensions-except|host-resolver-rules|host-rules)(?=[=\s""]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilteringOff();

    [GeneratedRegex(@"(?:^|[\s""])--headless(?=[=\s""]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Headless();

    [GeneratedRegex(@"""--user-data-dir=(?<folder>[^""]+)""|\s--user-data-dir=(?:""(?<folder>[^""]+)""|(?<folder>[^\s""]+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DataFolder();

    // Chrome's own child processes repeat some of the main process's options.
    [GeneratedRegex(@"\s--type=")]
    private static partial Regex ChildProcess();
}
