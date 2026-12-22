using System.Text.RegularExpressions;

namespace FilterPhone.Core.Policy;

/// <summary>
/// Chrome starts without any extension — also the ones installed by policy — when it is launched with
/// "--disable-extensions", and can be told on the command line to resolve names by itself. No Chrome policy turns these
/// options off, so the service closes a Chrome that was started with one of them.
/// </summary>
public static partial class ChromeCommandLine
{
    /// <summary>The command line of Chrome's main process switches off the picture filter or the filtering DNS.</summary>
    public static bool TurnsFilteringOff(string? commandLine) =>
        commandLine is not null && !ChildProcess().IsMatch(commandLine) && FilteringOff().IsMatch(commandLine);

    // Chrome accepts "--", "-" and "/" before an option, in any letter case.
    [GeneratedRegex(@"(?:^|[\s""])(?:--?|/)(?:disable-extensions|disable-extensions-except|host-resolver-rules|host-rules)(?=[=\s""]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FilteringOff();

    // Chrome's own child processes repeat some of the main process's options.
    [GeneratedRegex(@"\s--type=")]
    private static partial Regex ChildProcess();
}
