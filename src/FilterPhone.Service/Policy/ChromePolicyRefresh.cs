using System.Runtime.InteropServices;
using FilterPhone.Service.Native;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service.Policy;

/// <summary>
/// Chrome reads its machine policies when it starts, every 15 minutes, and when Windows announces that Group Policy was
/// refreshed. After changing one we ask Windows for that refresh, so an open Chrome follows within seconds.
/// </summary>
internal static class ChromePolicyRefresh
{
    public static void Notify(ILogger log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (!Win32.RefreshPolicyEx(machine: true, Win32.RP_FORCE))
        {
            log.LogWarning("Windows did not refresh the policies (error {Code}); Chrome follows within 15 minutes",
                Marshal.GetLastPInvokeError());
        }
    }
}
