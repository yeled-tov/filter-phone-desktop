using System.Runtime.InteropServices;
using FilterPhone.Service.Native;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service.Policy;

/// <summary>
/// Chrome reads its machine policies when it starts, every 15 minutes, and when Windows announces that Group Policy was
/// applied. After changing one we ask Windows for a refresh. Windows announces it only on a PC that has a Group Policy
/// of its own (a business PC, or one with application control); on others an open Chrome follows only after it is
/// started again (<see cref="ChromeRestart"/>) or at its next 15 minutes.
/// </summary>
internal static class ChromePolicyRefresh
{
    /// <summary>Asks for the refresh. True when Windows announced it within <paramref name="wait"/>: an open Chrome follows now.</summary>
    public static bool Notify(ILogger log, TimeSpan wait = default)
    {
        ArgumentNullException.ThrowIfNull(log);
        using var applied = new ManualResetEvent(false);
        var listening = wait > TimeSpan.Zero && Win32.RegisterGPNotification(applied.SafeWaitHandle, machine: true);
        try
        {
            if (!Win32.RefreshPolicyEx(machine: true, Win32.RP_FORCE))
            {
                log.LogWarning("Windows did not refresh the policies (error {Code})", Marshal.GetLastPInvokeError());
                return false;
            }
            return listening && applied.WaitOne(wait);
        }
        finally
        {
            if (listening)
            {
                Win32.UnregisterGPNotification(applied.SafeWaitHandle);
            }
        }
    }
}
