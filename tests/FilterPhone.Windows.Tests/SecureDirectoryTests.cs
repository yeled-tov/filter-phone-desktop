using System.Security.AccessControl;
using System.Security.Principal;
using FilterPhone.Service.Infrastructure;

namespace FilterPhone.Windows.Tests;

/// <summary>
/// The installer and the uninstaller run our commands as an elevated administrator, not as SYSTEM (like these
/// tests). The protected folders must be created there as well, still closed to standard users.
/// </summary>
public sealed class SecureDirectoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fp-secure-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void An_elevated_administrator_can_create_and_repair_the_protected_folder()
    {
        SecureDirectory.Ensure(_dir, usersCanRead: false);      // new
        SecureDirectory.Ensure(_dir, usersCanRead: false);      // existing

        var acl = new DirectoryInfo(_dir).GetAccessControl();
        var owner = (SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier))!;
        Assert.True(owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
        Assert.True(acl.AreAccessRulesProtected);
        var allowed = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(r => (SecurityIdentifier)r.IdentityReference).Distinct().ToList();
        Assert.Equal(2, allowed.Count);
        Assert.Contains(allowed, s => s.IsWellKnown(WellKnownSidType.LocalSystemSid));
        Assert.Contains(allowed, s => s.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
    }
}
