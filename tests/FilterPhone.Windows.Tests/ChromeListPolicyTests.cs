using System.Globalization;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Policy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace FilterPhone.Windows.Tests;

/// <summary>
/// Ad blocking and the hold on browsing, written to Chrome's numbered policy lists on the real registry: they are added
/// without disturbing what is already there, and taken away completely. Every key they touch is restored afterwards.
/// In the "wfp" collection because it saves the machine state file.
/// </summary>
[Collection("wfp")]
public sealed class ChromeListPolicyTests : IDisposable
{
    private const string Other = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa;https://example.invalid/update";
    private static readonly string Ours = ChromeForcelist.EntryFor(AdBlockEnforcer.ExtensionId);
    private static readonly string Old = ChromeForcelist.EntryFor(AdBlockEnforcer.OldExtensionId);
    private readonly RegistryBackup _forcelist = new(ChromeForcelist.Key);
    private readonly RegistryBackup _blocklist = new(BrowsingHold.Key);
    private readonly RegistryBackup _server = new(Choices.ServerKey);
    private readonly byte[]? _stateBackup;

    public ChromeListPolicyTests()
    {
        Directory.CreateDirectory(Paths.DataRoot);
        _stateBackup = File.Exists(Paths.StateFile) ? File.ReadAllBytes(Paths.StateFile) : null;
    }

    public void Dispose()
    {
        BrowsingHold.Set(hold: false, NullLogger.Instance);
        _forcelist.Dispose();
        _blocklist.Dispose();
        _server.Dispose();
        Registry.LocalMachine.DeleteSubKeyTree(AdBlockEnforcer.OldExtensionKey, throwOnMissingSubKey: false);
        if (_stateBackup is null)
        {
            File.Delete(Paths.StateFile);
        }
        else
        {
            File.WriteAllBytes(Paths.StateFile, _stateBackup);
        }
    }

    private static void Dashboard(bool blockAds)
    {
        using var server = Registry.LocalMachine.CreateSubKey(Choices.ServerKey, writable: true);
        server.SetValue("BlockAds", blockAds ? 1 : 0, RegistryValueKind.DWord);
    }

    private static void SetList(string path, params string[] entries)
    {
        using var key = Registry.LocalMachine.CreateSubKey(path, writable: true);
        for (var i = 0; i < entries.Length; i++)
        {
            key.SetValue((i + 1).ToString(CultureInfo.InvariantCulture), entries[i]);
        }
    }

    [Fact]
    public void Ad_blocking_is_on_by_default_and_follows_the_dashboard()
    {
        SetList(ChromeForcelist.Key, Other);
        var state = new MachineState();

        Assert.True(AdBlockEnforcer.Apply(state, NullLogger.Instance));       // the dashboard said nothing yet
        Assert.Equal([Other, Ours], ChromeForcelist.Read());
        Assert.True(state.AdBlockForcelistOwned);
        Assert.False(AdBlockEnforcer.Apply(state, NullLogger.Instance));      // nothing to do: Chrome is not told again
        Assert.Equal([Other, Ours], ChromeForcelist.Read());

        Dashboard(blockAds: false);
        Assert.True(AdBlockEnforcer.Apply(state, NullLogger.Instance));
        Assert.Equal([Other], ChromeForcelist.Read());                        // the other extension is untouched
        Assert.False(state.AdBlockForcelistOwned);

        Dashboard(blockAds: true);
        Assert.True(AdBlockEnforcer.Apply(state, NullLogger.Instance));
        Assert.Equal([Other, Ours], ChromeForcelist.Read());
    }

    [Fact]
    public void The_ad_blocker_of_older_versions_is_replaced()
    {
        SetList(ChromeForcelist.Key, Old, Other);
        using (var policy = Registry.LocalMachine.CreateSubKey(AdBlockEnforcer.OldExtensionKey + @"\policy", writable: true))
        {
            policy.SetValue("defaultFiltering", "optimal");
        }
        Assert.True(AdBlockEnforcer.Apply(new MachineState { AdBlockForcelistOwned = true }, NullLogger.Instance));
        Assert.Equal([Other, Ours], ChromeForcelist.Read());
        Assert.Null(Registry.LocalMachine.OpenSubKey(AdBlockEnforcer.OldExtensionKey));
    }

    [Fact]
    public void Uninstall_removes_both_ad_blockers_even_after_the_state_file_was_lost()
    {
        SetList(ChromeForcelist.Key, Old, Other, Ours);
        Assert.True(AdBlockEnforcer.RemoveAll(new MachineState(), force: true));
        Assert.Equal([Other], ChromeForcelist.Read());
    }

    [Fact]
    public void Never_removes_an_ad_blocker_someone_else_installed()
    {
        SetList(ChromeForcelist.Key, Ours);
        var state = new MachineState();
        Assert.False(AdBlockEnforcer.Apply(state, NullLogger.Instance));
        Assert.False(state.AdBlockForcelistOwned);
        Dashboard(blockAds: false);
        Assert.False(AdBlockEnforcer.Apply(state, NullLogger.Instance));
        Assert.Equal([Ours], ChromeForcelist.Read());
    }

    [Fact]
    public void The_hold_on_browsing_comes_and_goes_completely()
    {
        Assert.True(BrowsingHold.Set(hold: true, NullLogger.Instance));
        Assert.True(BrowsingHold.Active);
        Assert.Equal([BrowsingHold.AllSites], ChromeListPolicy.Read(BrowsingHold.Key));
        Assert.False(BrowsingHold.Set(hold: true, NullLogger.Instance));

        Assert.True(BrowsingHold.Set(hold: false, NullLogger.Instance));
        Assert.False(BrowsingHold.Active);
        Assert.Null(Registry.LocalMachine.OpenSubKey(BrowsingHold.Key));      // the whole key is gone again
        Assert.False(BrowsingHold.Set(hold: false, NullLogger.Instance));
    }

    [Fact]
    public void The_hold_keeps_other_blocked_sites_and_never_opens_what_someone_else_blocked()
    {
        SetList(BrowsingHold.Key, "example.com", "example.org");
        BrowsingHold.Set(hold: true, NullLogger.Instance);
        Assert.Equal(["example.com", "example.org", "*"], ChromeListPolicy.Read(BrowsingHold.Key));
        BrowsingHold.Set(hold: false, NullLogger.Instance);
        Assert.Equal(["example.com", "example.org"], ChromeListPolicy.Read(BrowsingHold.Key));

        SetList(BrowsingHold.Key, "*");                                       // blocked by the PC's own organization
        BrowsingHold.Set(hold: true, NullLogger.Instance);
        BrowsingHold.Set(hold: false, NullLogger.Instance);
        Assert.Equal("*", ChromeListPolicy.Read(BrowsingHold.Key)[0]);
    }
}
