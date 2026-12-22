using FilterPhone.Core.Policy;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Policy;
using Microsoft.Win32;

namespace FilterPhone.Windows.Tests;

/// <summary>
/// "Managed by your organization" must never outlive an uninstall. An older version could leave one of our Chrome
/// policies behind; the next install must not keep it as the PC's "original" value (restoring it would leave it
/// for good). On the real registry; the Chrome policy key is put back exactly as it was afterwards.
/// </summary>
[Collection("wfp")]
public sealed class ChromePolicyCleanupTests : IDisposable
{
    private static readonly PolicyValue Quic = MachinePolicies.RetiredChrome.Single(p => p.Name == "QuicAllowed");
    private readonly object? _before;

    public ChromePolicyCleanupTests()
    {
        Directory.CreateDirectory(Paths.DataRoot);
        using var key = Registry.LocalMachine.OpenSubKey(MachinePolicies.ChromeKey);
        _before = key?.GetValue(Quic.Name);
    }

    public void Dispose()
    {
        using var key = Registry.LocalMachine.CreateSubKey(MachinePolicies.ChromeKey, writable: true);
        if (_before is null)
        {
            key.DeleteValue(Quic.Name, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(Quic.Name, _before);
        }
    }

    private static object? Current()
    {
        using var key = Registry.LocalMachine.OpenSubKey(MachinePolicies.ChromeKey);
        return key?.GetValue(Quic.Name);
    }

    [Fact]
    public void A_leftover_of_ours_is_removed_not_restored()
    {
        using (var key = Registry.LocalMachine.CreateSubKey(MachinePolicies.ChromeKey, writable: true))
        {
            key.SetValue(Quic.Name, 0, Microsoft.Win32.RegistryValueKind.DWord);   // left by an earlier version
        }
        var state = new MachineState();
        ChromeOnlyEnforcer.SetWithBackup(state, Quic);
        Assert.Null(state.PolicyBackup[Quic.KeyPath + "|" + Quic.Name]);           // the original is "absent"

        ChromeOnlyEnforcer.RestoreValue(state, Quic);
        Assert.Null(Current());
    }

    [Fact]
    public void An_old_backup_holding_our_own_value_is_not_restored()
    {
        using (var key = Registry.LocalMachine.CreateSubKey(MachinePolicies.ChromeKey, writable: true))
        {
            key.SetValue(Quic.Name, 0, Microsoft.Win32.RegistryValueKind.DWord);
        }
        var state = new MachineState();
        state.PolicyBackup[Quic.KeyPath + "|" + Quic.Name] = "0";                  // written by an older version
        ChromeOnlyEnforcer.RestoreValue(state, Quic);
        Assert.Null(Current());
    }

    [Fact]
    public void A_value_the_pc_had_before_is_restored_exactly()
    {
        using (var key = Registry.LocalMachine.CreateSubKey(MachinePolicies.ChromeKey, writable: true))
        {
            key.SetValue(Quic.Name, 1, Microsoft.Win32.RegistryValueKind.DWord);   // the PC's own setting
        }
        var state = new MachineState();
        ChromeOnlyEnforcer.SetWithBackup(state, Quic);
        Assert.Equal(0, Current());
        ChromeOnlyEnforcer.RestoreValue(state, Quic);
        Assert.Equal(1, Current());
    }
}
