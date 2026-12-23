using FilterPhone.Core.Api;
using FilterPhone.Core.Policy;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Policy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using System.IO;

namespace FilterPhone.Windows.Tests;

/// <summary>
/// Proves that an optional Windows toggle (block_copilot) is applied as its Group Policy registry value when
/// the dashboard turns it on, and the original value is restored exactly when it is turned off — on the real
/// registry. Uses a harmless, fully reversible policy key and cleans up after itself.
/// In the "wfp" collection because it saves the machine state file, which CleanupNetworkLockTests plants.
/// </summary>
[Collection("wfp")]
public sealed class DesktopExtrasTests : IDisposable
{
    private readonly PolicyValue _copilot = MachinePolicies.DesktopExtras["block_copilot"][0];

    // The enforcer persists state to ProgramData\FilterPhone; a plain directory is enough for the test
    // (SecureDirectory.EnsureAll would also reset the ACLs of the real folders).
    public DesktopExtrasTests() => Directory.CreateDirectory(Paths.DataRoot);

    public void Dispose()
    {
        // Remove the dashboard choice and any value we might have left.
        using (var server = Registry.LocalMachine.OpenSubKey(Choices.ServerKey, writable: true))
        {
            server?.DeleteValue("block_copilot", throwOnMissingValue: false);
        }
        using var key = Registry.LocalMachine.OpenSubKey(_copilot.KeyPath, writable: true);
        key?.DeleteValue(_copilot.Name, throwOnMissingValue: false);
    }

    private static void SetChoice(bool on)
    {
        using var server = Registry.LocalMachine.CreateSubKey(Choices.ServerKey, writable: true);
        server.SetValue("block_copilot", on ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
    }

    private int? Current()
    {
        using var key = Registry.LocalMachine.OpenSubKey(_copilot.KeyPath);
        return key?.GetValue(_copilot.Name) as int?;
    }

    [Fact]
    public void Optional_toggle_is_applied_when_on_and_restored_exactly_when_off()
    {
        var state = new MachineState();

        // Off by default: nothing is written.
        SetChoice(false);
        DesktopExtrasEnforcer.Apply(state, NullLogger.Instance);
        Assert.Null(Current());

        // Turned on in the dashboard: the policy value is set.
        SetChoice(true);
        DesktopExtrasEnforcer.Apply(state, NullLogger.Instance);
        Assert.Equal(1, Current());
        Assert.Contains(state.DesktopExtraBackup.Keys, k => k.Contains("TurnOffWindowsCopilot", StringComparison.Ordinal));

        // Idempotent: applying again changes nothing.
        DesktopExtrasEnforcer.Apply(state, NullLogger.Instance);
        Assert.Equal(1, Current());

        // Turned off again: the original (absent) value is restored, and the backup is cleared.
        SetChoice(false);
        DesktopExtrasEnforcer.Apply(state, NullLogger.Instance);
        Assert.Null(Current());
        Assert.Empty(state.DesktopExtraBackup);
    }

    [Fact]
    public void The_extension_in_chrome_gets_the_dashboards_settings()
    {
        var policyPath = MachinePolicies.ChromeKey + @"\3rdparty\extensions\" + FilterExtensionEnforcer.ExtensionId + @"\policy";
        var state = new MachineState();
        try
        {
            Assert.True(FilterExtensionEnforcer.Available);
            var filter = new ChromeFilter { Level = 2, Text = new Dictionary<string, string> { ["video"] = "allow", ["web"] = "" } };
            Assert.True(FilterExtensionEnforcer.Apply(state, paused: false, filter, NullLogger.Instance));
            Assert.False(FilterExtensionEnforcer.Apply(state, paused: false, filter, NullLogger.Instance));       // nothing new
            using (var key = Registry.LocalMachine.OpenSubKey(policyPath))
            {
                Assert.Equal((0, 2, "allow", ""), ((int)key!.GetValue("paused")!, (int)key.GetValue("level")!, (string)key.GetValue("video")!, (string)key.GetValue("web")!));
            }
            Assert.True(FilterExtensionEnforcer.Apply(state, paused: true, filter with { Level = 3 }, NullLogger.Instance));
        }
        finally
        {
            FilterExtensionEnforcer.RemoveAll(state, force: true);
        }
        using var left = Registry.LocalMachine.OpenSubKey(policyPath);
        Assert.Null(left);
    }

    [Fact]
    public void RemoveAll_restores_a_pre_existing_value()
    {
        var state = new MachineState();
        using (var key = Registry.LocalMachine.CreateSubKey(_copilot.KeyPath, writable: true))
        {
            key.SetValue(_copilot.Name, 0, Microsoft.Win32.RegistryValueKind.DWord);   // the user had it explicitly off
        }
        SetChoice(true);
        DesktopExtrasEnforcer.Apply(state, NullLogger.Instance);
        Assert.Equal(1, Current());

        DesktopExtrasEnforcer.RemoveAll(state);
        Assert.Equal(0, Current());                                    // exactly what was there before
        Assert.Empty(state.DesktopExtraBackup);
    }

    [Fact]
    public void RemoveAll_clears_our_value_even_when_the_state_file_was_lost()
    {
        // Our value is set in the registry, but the state (and its backup) is gone.
        using (var key = Registry.LocalMachine.CreateSubKey(_copilot.KeyPath, writable: true))
        {
            key.SetValue(_copilot.Name, 1, Microsoft.Win32.RegistryValueKind.DWord);
        }
        DesktopExtrasEnforcer.RemoveAll(new MachineState());
        Assert.Null(Current());                                        // removed, so no policy is left behind
    }
}
