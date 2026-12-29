using FilterPhone.Core.Policy;
using FilterPhone.Core.Store;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Store;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace FilterPhone.Windows.Tests;

/// <summary>The store's sites in Chrome's policy, and what the dashboard decides, on the real registry (restored afterwards).</summary>
[Collection("wfp")]
public sealed class AppStoreTests : IDisposable
{
    private const string Theirs = """{"url":"https://intranet.example/","default_launch_container":"tab"}""";
    private readonly string? _before = Policy();
    private readonly RegistryBackup _server = new(Choices.ServerKey);
    private readonly AppStore _store = new(NullLogger<AppStore>.Instance);

    public AppStoreTests() => Policy(null);

    public void Dispose()
    {
        _store.Dispose();
        Policy(_before);
        _server.Dispose();
    }

    [Fact]
    public void A_site_is_added_to_chromes_programs_and_removed_without_touching_other_entries()
    {
        Policy("[" + Theirs + "]");
        Assert.Equal(StoreState.Available, StateOf("chatgpt"));
        Assert.True(_store.Install("chatgpt"));
        Assert.True(_store.Install("chatgpt"));                          // a second click changes nothing
        Assert.True(_store.Install("gmail"));
        Assert.Equal((StoreState.Installed, StoreState.Installed, StoreState.Available), (StateOf("chatgpt"), StateOf("gmail"), StateOf("claude")));
        Assert.StartsWith("[" + Theirs + ",{\"url\":\"https://chatgpt.com/\"", Policy(), StringComparison.Ordinal);

        Assert.True(_store.Remove("gmail"));
        Assert.Equal((StoreState.Installed, StoreState.Available), (StateOf("chatgpt"), StateOf("gmail")));
        SiteApps.RemoveAll();                                            // FilterPhone is uninstalled
        Assert.Equal("[" + Theirs + "]", Policy());
    }

    [Fact]
    public void Nothing_is_left_in_the_registry_after_the_last_site_is_removed()
    {
        Assert.True(_store.Install("sefaria"));
        Assert.True(_store.Remove("sefaria"));
        Assert.Null(Policy());
        SiteApps.RemoveAll();
    }

    [Fact]
    public void Only_what_is_in_the_store_can_be_asked_for_and_the_dashboard_decides()
    {
        Assert.False(_store.Install("notepad"));
        Assert.False(_store.Remove("vlc"));
        Assert.False(_store.Remove("office"));                           // programs are removed in Windows' settings

        Choices.Save(new Core.Api.DesktopControls(true, true, new Dictionary<string, bool>()) { StoreOff = ["chatgpt"] });
        Assert.DoesNotContain(_store.Status().Items, i => i.Id == "chatgpt");
        Assert.Contains(_store.Status().Items, i => i.Id == "claude");
        Assert.False(_store.Install("chatgpt"));

        Choices.Save(new Core.Api.DesktopControls(true, true, new Dictionary<string, bool>()) { AppStore = false });
        Assert.False(_store.Status().On);
        Assert.False(_store.Install("claude"));
        Assert.Null(Policy());
    }

    private StoreState StateOf(string id) => _store.Status().Items.Single(i => i.Id == id).State;

    private static string? Policy()
    {
        using var key = Registry.LocalMachine.OpenSubKey(MachinePolicies.ChromeKey);
        return key?.GetValue(SiteApps.ValueName) as string;
    }

    private static void Policy(string? value)
    {
        using var key = Registry.LocalMachine.CreateSubKey(MachinePolicies.ChromeKey, writable: true);
        if (value is null)
        {
            key.DeleteValue(SiteApps.ValueName, throwOnMissingValue: false);
            return;
        }
        key.SetValue(SiteApps.ValueName, value);
    }
}

/// <summary>
/// The store for real, on a PC of its own (a job of its own in CI): every program is downloaded from its maker, its
/// signature is checked, and it is installed silently.
/// </summary>
[Trait("Category", "Store")]
public sealed class StoreInstallTests(Xunit.Abstractions.ITestOutputHelper output)
{
    /// <summary>All of them, or the one this job is for.</summary>
    public static TheoryData<string> Programs => [.. StoreCatalog.All.Where(a => a.Program is not null).Select(a => a.Id)
        .Where(id => Environment.GetEnvironmentVariable("FP_STORE_PROGRAM") is not { Length: > 0 } only || only == id)];

    [Theory]
    [MemberData(nameof(Programs))]
    public async Task The_makers_installer_is_signed_and_installs_silently(string id)
    {
        var app = StoreCatalog.Find(id)!;
        var log = new List<string>();
        using var store = new AppStore(new ListLogger(log));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var problem = await store.InstallProgramAsync(app, CancellationToken.None);
        Assert.True(problem is null, $"{problem}\n{string.Join('\n', log)}");
        var version = InstalledPrograms.VersionOf(app.Program!);
        output.WriteLine($"{id}: {version} in {clock.Elapsed.TotalSeconds:0} s");
        Assert.False(string.IsNullOrEmpty(version));

        var menu = Directory.EnumerateFiles(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "*.lnk", SearchOption.AllDirectories)
            .Select(Path.GetFileNameWithoutExtension).ToList();
        Assert.True(app.Program!.Shortcuts.Any(s => menu.Contains(s)), $"{id} has no known shortcut in: {string.Join(" | ", menu)}");
        if (await store.LatestAsync(app, CancellationToken.None) is { } latest)
        {
            Assert.False(StoreReleases.IsNewer(latest.Version, version), $"{latest.Version} is offered as an update of {version}");
        }
        Assert.DoesNotContain(Directory.EnumerateDirectories(Paths.Updates), d => Path.GetFileName(d).StartsWith("store-", StringComparison.Ordinal));
    }

    private sealed class ListLogger(List<string> lines) : Microsoft.Extensions.Logging.ILogger<AppStore>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => lines.Add(formatter(state, exception));
    }
}
