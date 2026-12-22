using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using FilterPhone.Core.Policy;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Native;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service.Policy;

/// <summary>
/// Closes an open Google Chrome the way Windows does for an installer (the Restart Manager: Chrome saves its state as
/// when the user signs out) and opens it again with the same tabs, because an open Chrome does not notice that the
/// filtering was set up (see <see cref="ChromePolicyRefresh"/>). Used only when the filtering starts and when the picture
/// filter is ready. Before the first one the user is told, and gets a minute to finish what they are writing.
/// Windows are closed from inside the user's own session: the service starts itself there, as that user.
/// </summary>
internal static unsafe class ChromeRestart
{
    public const string Command = "--restart-chrome";
    private static readonly TimeSpan TimeToSave = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan HelperTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(20);

    /// <summary>One open Chrome (its main process).</summary>
    internal sealed record Instance(int Pid, uint Session, DateTime StartedUtc, string CommandLine);

    /// <summary>The open Chromes that started before the settings changed, so do not have them yet.</summary>
    public static List<Instance> StartedBefore(DateTimeOffset changed)
    {
        var chrome = ChromeOnlyEnforcer.FindChrome();
        var found = new List<Instance>();
        foreach (var p in Process.GetProcessesByName("chrome"))
        {
            using (p)
            {
                try
                {
                    var started = p.StartTime.ToUniversalTime();
                    if (started < changed.UtcDateTime
                        && string.Equals(BrowserWatchdog.ImagePath(p), chrome, StringComparison.OrdinalIgnoreCase)
                        && BrowserWatchdog.CommandLine(p) is { } commandLine && ChromeCommandLine.IsWindowed(commandLine))
                    {
                        found.Add(new Instance(p.Id, (uint)p.SessionId, started, commandLine));
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It exited meanwhile, or belongs to someone we may not ask about.
                }
            }
        }
        return found;
    }

    /// <summary>From the service: restarts the open Chromes of every signed-in user.</summary>
    public static void InUserSessions(DateTimeOffset changed, bool tellFirst, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(log);
        foreach (var session in StartedBefore(changed).Select(c => c.Session).Distinct())
        {
            if (tellFirst)
            {
                Tell(session, TimeToSave);
            }
            var result = RunInSession(session, $"{Command} {changed.UtcTicks.ToString(CultureInfo.InvariantCulture)}");
            log.LogInformation("Chrome in session {Session} was restarted for the new settings: {Result}", session, result);
        }
    }

    /// <summary>In the user's own session: closes the open Chromes and opens each again with its tabs.</summary>
    public static bool InThisSession(DateTimeOffset changed)
    {
        using var self = Process.GetCurrentProcess();
        var open = StartedBefore(changed).Where(c => c.Session == (uint)self.SessionId).ToList();
        if (open.Count == 0)
        {
            return true;
        }
        if (!Close(open))
        {
            return false;
        }
        foreach (var c in open)
        {
            using var p = Process.Start(new ProcessStartInfo(ChromeOnlyEnforcer.FindChrome()!, ChromeCommandLine.ToReopen(c.CommandLine))
            {
                UseShellExecute = false,
            });
        }
        return true;
    }

    /// <summary>Closes these Chromes and waits for them to be gone. False when one is still running.</summary>
    public static bool Close(IReadOnlyCollection<Instance> instances)
    {
        ArgumentNullException.ThrowIfNull(instances);
        var processes = instances.Select(i => new RM_UNIQUE_PROCESS(i.Pid, i.StartedUtc.ToFileTimeUtc())).ToArray();
        var key = stackalloc char[Win32.CCH_RM_SESSION_KEY + 1];
        if (Win32.RmStartSession(out var session, 0, key) != 0)
        {
            return false;
        }
        try
        {
            fixed (RM_UNIQUE_PROCESS* p = processes)
            {
                if (Win32.RmRegisterResources(session, 0, IntPtr.Zero, (uint)processes.Length, p, 0, IntPtr.Zero) != 0)
                {
                    return false;
                }
            }
            // "Force" concerns only a Chrome that does not answer within Windows' own 30 seconds.
            _ = Win32.RmShutdown(session, Win32.RmForceShutdown, IntPtr.Zero);
        }
        finally
        {
            _ = Win32.RmEndSession(session);
        }
        return instances.All(HasExited);
    }

    private static bool HasExited(Instance instance)
    {
        try
        {
            using var p = Process.GetProcessById(instance.Pid);
            return p.StartTime.ToUniversalTime() != instance.StartedUtc || p.WaitForExit(CloseTimeout);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>
    /// Tells the user in that session what is about to happen, and waits for OK or for the time to pass (Windows reports
    /// both as OK). False when it could not be shown.
    /// </summary>
    internal static bool Tell(uint session, TimeSpan time)
    {
        const string Title = "FilterPhone";
        const string Message = "הסינון של FilterPhone מתחיל לפעול.\n\n"
            + "כדי שהוא ייכנס לתוקף, כרום ייסגר וייפתח מחדש עם אותן הלשוניות.\n"
            + "אם אתם באמצע כתיבה בכרום — סיימו ולחצו אישור. בלי תשובה זה יקרה לבד בעוד דקה.";
        return Win32.WTSSendMessage(IntPtr.Zero, session, Title, (uint)Title.Length * sizeof(char), Message, (uint)Message.Length * sizeof(char),
            Win32.MB_ICONINFORMATION | Win32.MB_SETFOREGROUND | Win32.MB_TOPMOST | Win32.MB_RIGHT | Win32.MB_RTLREADING,
            (uint)time.TotalSeconds, out _, wait: true);
    }

    /// <summary>Runs this program in the user's session as that user, and returns how it ended.</summary>
    private static string RunInSession(uint session, string arguments)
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
            var program = Environment.ProcessPath!;
            fixed (char* command = $"\"{program}\" {arguments}\0".ToCharArray())
            fixed (char* desktop = @"winsta0\default")
            {
                var si = new STARTUPINFOW { cb = (uint)sizeof(STARTUPINFOW), lpDesktop = (IntPtr)desktop };
                PROCESS_INFORMATION pi = default;
                if (!Win32.CreateProcessAsUser(token, program, command, IntPtr.Zero, IntPtr.Zero, false,
                        Win32.CREATE_NO_WINDOW | Win32.CREATE_UNICODE_ENVIRONMENT, environment, Paths.System32, &si, &pi))
                {
                    return "not started (error " + Marshal.GetLastPInvokeError() + ")";
                }
                try
                {
                    return Win32.WaitForSingleObject(pi.hProcess, (uint)HelperTimeout.TotalMilliseconds) != 0 ? "still running"
                        : Win32.GetExitCodeProcess(pi.hProcess, out var code) && code == 0 ? "done"
                        : "Chrome did not close";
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
