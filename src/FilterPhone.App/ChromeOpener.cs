using System.Diagnostics;

namespace FilterPhone.App;

/// <summary>
/// Chrome downloads FilterPhone's picture filter only while it is open. After activation the app opens Chrome once
/// (an ordinary visible window), so nobody has to be told to do it.
/// </summary>
internal sealed class ChromeOpener(Func<bool>? isOpen = null, Action? open = null)
{
    private readonly Func<bool> _isOpen = isOpen ?? IsOpen;
    private readonly Action _open = open ?? Open;
    private bool _done;

    /// <summary>Opens Chrome if it is needed and not open. Once per run of the app: the user may close it.</summary>
    public void Ensure(bool needed)
    {
        if (!needed || _done)
        {
            return;
        }
        _done = true;
        if (!_isOpen())
        {
            _open();
        }
    }

    private static bool IsOpen()
    {
        using var self = Process.GetCurrentProcess();
        var all = Process.GetProcessesByName("chrome");
        try
        {
            return all.Any(p => p.SessionId == self.SessionId);
        }
        finally
        {
            foreach (var p in all)
            {
                p.Dispose();
            }
        }
    }

    internal static void Open()
    {
        try
        {
            // Resolved by Windows through Chrome's own registration (App Paths).
            using var p = Process.Start(new ProcessStartInfo("chrome.exe") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Not possible now: the status page asks the user to open Chrome.
        }
    }
}
