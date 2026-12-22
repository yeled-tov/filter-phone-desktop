using Microsoft.Win32;

namespace FilterPhone.Service.Infrastructure;

/// <summary>
/// The informed consent the administrator gave in the installer (written to HKLM by the elevated installer).
/// The service restricts browsers and blocks the Store only with it.
/// </summary>
internal static class Consent
{
    public static bool ChromeOnly => Read("ChromeOnly");
    public static bool BlockStore => Read("BlockStore");

    private static bool Read(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(Paths.ConsentKey);
        return key?.GetValue(name) is int v && v == 1;
    }
}
