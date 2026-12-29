using System.Runtime.InteropServices;
using FilterPhone.Service.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace FilterPhone.Service.Infrastructure;

/// <summary>Starts a program in a signed-in user's own session, as that user and with the user's own rights.</summary>
internal static unsafe class UserSession
{
    /// <summary>
    /// The installer writes here the Windows session whose user started the update from the program (which then closed
    /// itself).
    /// </summary>
    public const string ReopenValue = "ReopenApp";
    private const string ProductKey = @"SOFTWARE\FilterPhone Desktop";

    /// <summary>After an update that was started from the program: opens the program again for the user who started it.</summary>
    public static void ReopenAppAfterUpdate(ILogger log)
    {
        ArgumentNullException.ThrowIfNull(log);
        int session;
        using (var key = Registry.LocalMachine.OpenSubKey(ProductKey, writable: true))
        {
            if (key?.GetValue(ReopenValue) is not { } value)
            {
                return;
            }
            key.DeleteValue(ReopenValue, throwOnMissingValue: false);
            session = value as int? ?? 0;
        }
        if (session > 0)
        {
            var app = Path.Combine(AppContext.BaseDirectory, "FilterPhone.exe");
            var result = Run((uint)session, app, string.Empty, wait: null, window: true);
            log.LogInformation("The program was opened again in session {Session} after the update: {Result}", session, result);
        }
    }

    /// <summary>Returns how it ended: "done", "exit code N", "started" (not waited for), or why it could not start.</summary>
    public static string Run(uint session, string program, string arguments, TimeSpan? wait, bool window)
    {
        if (!Win32.WTSQueryUserToken(session, out var token))
        {
            return "no user (error " + Marshal.GetLastPInvokeError() + ")";
        }
        var environment = IntPtr.Zero;
        try
        {
            if (!Win32.CreateEnvironmentBlock(out environment, token, inherit: false))
            {
                return "no environment (error " + Marshal.GetLastPInvokeError() + ")";
            }
            fixed (char* command = $"\"{program}\" {arguments}\0".ToCharArray())
            fixed (char* desktop = @"winsta0\default")
            {
                var si = new STARTUPINFOW { cb = (uint)sizeof(STARTUPINFOW), lpDesktop = (IntPtr)desktop };
                PROCESS_INFORMATION pi = default;
                if (!Win32.CreateProcessAsUser(token, program, command, IntPtr.Zero, IntPtr.Zero, false,
                        (window ? 0 : Win32.CREATE_NO_WINDOW) | Win32.CREATE_UNICODE_ENVIRONMENT, environment, Paths.System32, &si, &pi))
                {
                    return "not started (error " + Marshal.GetLastPInvokeError() + ")";
                }
                try
                {
                    return wait is not { } time ? "started"
                        : Win32.WaitForSingleObject(pi.hProcess, (uint)time.TotalMilliseconds) != 0 ? "still running"
                        : Win32.GetExitCodeProcess(pi.hProcess, out var code) && code == 0 ? "done"
                        : "exit code " + code;
                }
                finally
                {
                    Win32.CloseHandle(pi.hThread);
                    Win32.CloseHandle(pi.hProcess);
                }
            }
        }
        finally
        {
            if (environment != IntPtr.Zero)
            {
                Win32.DestroyEnvironmentBlock(environment);
            }
            Win32.CloseHandle(token);
        }
    }
}
