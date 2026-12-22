using System.Diagnostics;
using FilterPhone.Service.Policy;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilterPhone.Windows.Tests;

/// <summary>
/// Exercises the real process enumerate-and-terminate mechanism of the watchdog, using a harmless copy of
/// cmd.exe placed outside the Windows directory as a stand-in for a browser. The decision logic itself is
/// covered cross-platform by BrowserBlocklistTests.
/// </summary>
public sealed class BrowserWatchdogTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("fp-wd-").FullName;

    public void Dispose()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(_dir, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The fake process may not have released its image file yet; wait briefly and retry.
                Thread.Sleep(200);
            }
        }
    }

    private static void KillAndWait(Process p)
    {
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
            }
            p.WaitForExit(5000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private Process StartFakeBrowser(string name, string options = "")
    {
        var exe = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, Guid.NewGuid().ToString("N"))).FullName, name);
        File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"), exe, overwrite: true);
        var p = Process.Start(new ProcessStartInfo(exe)
        {
            Arguments = "/c ping 127.0.0.1 -n 60 >nul & rem " + options,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
        })!;
        Assert.False(p.WaitForExit(500), "the fake browser should stay running");
        return p;
    }

    private static bool WaitForExit(Process p) => p.WaitForExit(TimeSpan.FromSeconds(10));

    [Fact]
    public void Terminates_a_process_the_predicate_marks_as_a_blocked_browser()
    {
        var watchdog = new BrowserWatchdog(NullLogger<BrowserWatchdog>.Instance, () => true);
        using var fake = StartFakeBrowser("fakebrowser.exe");
        var killed = watchdog.ScanAndTerminate(s => string.Equals(s.FileName, "fakebrowser.exe", StringComparison.OrdinalIgnoreCase), NullLogger.Instance);
        Assert.True(killed >= 1);
        Assert.True(WaitForExit(fake), "the blocked process should have been terminated");
        KillAndWait(fake);
    }

    [Fact]
    public void Leaves_processes_the_predicate_allows_running()
    {
        var watchdog = new BrowserWatchdog(NullLogger<BrowserWatchdog>.Instance, () => true);
        using var fake = StartFakeBrowser("allowed.exe");
        try
        {
            var killed = watchdog.ScanAndTerminate(_ => false, NullLogger.Instance);
            Assert.Equal(0, killed);
            Assert.False(fake.WaitForExit(500), "a process the predicate allows must keep running");
        }
        finally
        {
            KillAndWait(fake);
        }
    }

    [Fact]
    public void Never_terminates_processes_under_the_windows_directory()
    {
        // A predicate that would match cmd.exe must not kill the real System32 cmd processes (system-dir skip).
        var watchdog = new BrowserWatchdog(NullLogger<BrowserWatchdog>.Instance, () => true);
        using var systemCmd = Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"))
        {
            Arguments = "/c ping 127.0.0.1 -n 60 >nul",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
        })!;
        try
        {
            watchdog.ScanAndTerminate(s => string.Equals(s.FileName, "cmd.exe", StringComparison.OrdinalIgnoreCase), NullLogger.Instance);
            Assert.False(systemCmd.WaitForExit(500), "processes under %WINDIR% must never be terminated");
        }
        finally
        {
            KillAndWait(systemCmd);
        }
    }

    [Fact]
    public void Decision_follows_the_administrators_choices()
    {
        var store = new ProcessSnapshot(1, @"C:\Program Files\WindowsApps\Microsoft.WindowsStore_22410.1401.5.0_x64__8wekyb3d8bbwe\WinStore.App.exe",
            "Microsoft Store", "Microsoft Corporation", "WinStore.App.exe");
        var edge = new ProcessSnapshot(2, @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            "Microsoft Edge", "Microsoft Corporation", "msedge.exe");
        var chrome = new ProcessSnapshot(3, @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            "Google Chrome", "Google LLC", "chrome.exe");

        Assert.True(BrowserWatchdog.Decide(store, blockBrowsers: false, blockStore: true));
        Assert.False(BrowserWatchdog.Decide(store, blockBrowsers: true, blockStore: false));
        Assert.True(BrowserWatchdog.Decide(edge, blockBrowsers: true, blockStore: false));
        Assert.False(BrowserWatchdog.Decide(edge, blockBrowsers: false, blockStore: true));
        Assert.False(BrowserWatchdog.Decide(chrome, blockBrowsers: true, blockStore: true));
    }

    /// <summary>The real version info of the programs on this Windows: Edge is a browser, the rest of Windows is not.</summary>
    [Fact]
    public void The_programs_that_come_with_windows_are_left_alone()
    {
        static bool Blocked(string path)
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return BrowserWatchdog.Decide(new ProcessSnapshot(1, path, info.ProductName, info.CompanyName, Path.GetFileName(path)),
                blockBrowsers: true, blockStore: true);
        }
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var roots = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(Environment.GetFolderPath).ToList();
        var windows = roots.SelectMany(r => Directory.GetDirectories(r, "Windows*")).SelectMany(d => Directory.EnumerateFiles(d, "*.exe", options));
        var webView = roots.Select(r => Path.Combine(r, @"Microsoft\EdgeWebView")).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "msedgewebview2.exe", options)).ToList();
        Assert.NotEmpty(webView);
        var blocked = windows.Concat(webView).Where(Blocked).ToList();
        Assert.True(blocked.Count == 0, "Would be closed: " + string.Join(", ", blocked));
        Assert.True(Blocked(ChromeOnlyEnforcer.FindEdge()!));
        Assert.False(Blocked(ChromeOnlyEnforcer.FindChrome()!));
    }

    [Fact]
    public void Closes_a_chrome_that_was_started_without_its_filtering_and_leaves_an_ordinary_one()
    {
        var watchdog = new BrowserWatchdog(NullLogger<BrowserWatchdog>.Instance, () => true);
        using var ordinary = StartFakeBrowser("chrome.exe");
        using var unfiltered = StartFakeBrowser("chrome.exe", "--disable-extensions");
        try
        {
            Assert.Contains("--disable-extensions", BrowserWatchdog.CommandLine(unfiltered), StringComparison.Ordinal);
            var ours = new[] { ordinary.Id, unfiltered.Id };
            watchdog.ScanAndTerminate(p => ours.Contains(p.Pid) && BrowserWatchdog.Decide(p, blockBrowsers: true, blockStore: true), NullLogger.Instance);
            Assert.True(WaitForExit(unfiltered), "Chrome without its filtering should have been closed");
            Assert.False(ordinary.WaitForExit(500), "an ordinary Chrome must keep running");
        }
        finally
        {
            KillAndWait(ordinary);
            KillAndWait(unfiltered);
        }
    }
}
