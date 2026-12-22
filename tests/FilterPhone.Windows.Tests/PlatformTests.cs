using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Ipc;
using FilterPhone.Service.Policy;

namespace FilterPhone.Windows.Tests;

public class DpapiTests
{
    [Fact]
    public void Round_trips_and_binds_entropy()
    {
        var secret = Encoding.UTF8.GetBytes("token = test-only");
        var blob = Dpapi.Protect(secret, "entropy"u8);
        Assert.DoesNotContain("test-only", Encoding.UTF8.GetString(blob), StringComparison.Ordinal);
        Assert.Equal(secret, Dpapi.Unprotect(blob, "entropy"u8));
        Assert.Throws<System.ComponentModel.Win32Exception>(() => Dpapi.Unprotect(blob, "other"u8));
    }
}

public class PipeSecurityTests
{
    [Fact]
    public void Pipe_admits_interactive_users_and_denies_network_logons()
    {
        var rules = PipeServer.CreateSecurity().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        var interactive = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        var anonymous = new SecurityIdentifier(WellKnownSidType.AnonymousSid, null);
        Assert.Contains(rules, r => r.IdentityReference.Equals(interactive) && r.AccessControlType == AccessControlType.Allow);
        Assert.Contains(rules, r => r.IdentityReference.Equals(network) && r.AccessControlType == AccessControlType.Deny);
        Assert.DoesNotContain(rules, r => r.IdentityReference.Equals(everyone) || r.IdentityReference.Equals(anonymous));
        Assert.DoesNotContain(rules, r => r.IdentityReference.Equals(interactive) && r.PipeAccessRights.HasFlag(PipeAccessRights.ChangePermissions));
    }
}

public class SignatureTests
{
    [Fact]
    public void Embedded_signature_is_verified_and_the_publisher_is_checked()
    {
        // The test host is Authenticode-signed by Microsoft (embedded signature).
        var host = Environment.ProcessPath!;
        Assert.True(SignatureVerifier.IsTrusted(host, "Microsoft Corporation", out var ok), ok);
        Assert.False(SignatureVerifier.IsTrusted(host, ChromeInstaller.Publisher, out var why));
        Assert.Equal("unexpected_publisher", why);
    }

    [Fact]
    public void Unsigned_or_missing_files_are_not_trusted()
    {
        var tmp = Path.GetTempFileName();
        File.WriteAllText(tmp, "not a binary");
        Assert.False(SignatureVerifier.IsTrusted(tmp, ChromeInstaller.Publisher, out _));
        File.Delete(tmp);
        Assert.False(SignatureVerifier.IsTrusted(tmp, ChromeInstaller.Publisher, out var why));
        Assert.Equal("missing", why);
    }
}

public class WindowsInfoTests
{
    [Theory]
    [InlineData("Enterprise", "LocalPolicy")]
    [InlineData("Education", "LocalPolicy")]
    [InlineData("ServerDatacenter", "LocalPolicy")]
    [InlineData("Professional", "ProWithVerification")]
    [InlineData("Core", "Unsupported")]
    [InlineData("CoreSingleLanguage", "Unsupported")]
    public void Editions_are_classified(string edition, string expected) =>
        Assert.Equal(expected, WindowsInfo.Classify(edition).ToString());

    [Fact]
    public void Reads_the_running_windows() => Assert.False(string.IsNullOrEmpty(WindowsInfo.Build));

    [Fact]
    public void Launch_probe_reports_missing_programs() =>
        Assert.Equal(LaunchResult.NotFound, LaunchProbe.Try(@"C:\does-not-exist\browser.exe"));
}
