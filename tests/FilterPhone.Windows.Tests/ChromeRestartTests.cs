using System.Diagnostics;
using FilterPhone.Service.Policy;

namespace FilterPhone.Windows.Tests;

/// <summary>Closing a real Chrome is tested in <see cref="ChromeLiveTests"/>, and from the service's own account in the installer check of CI.</summary>
public class ChromeRestartTests
{
    [Fact]
    public void The_user_is_told_first_and_no_answer_does_not_hold_it_up()
    {
        using var self = Process.GetCurrentProcess();
        var clock = Stopwatch.StartNew();
        Assert.True(ChromeRestart.Tell((uint)self.SessionId, TimeSpan.FromSeconds(2)));
        Assert.InRange(clock.Elapsed.TotalSeconds, 1.5, 20);       // it was on the screen for its time, then went away by itself
    }

    [Fact]
    public void A_chrome_opened_after_the_change_is_left_alone() =>
        Assert.Empty(ChromeRestart.StartedBefore(DateTimeOffset.UnixEpoch));
}
