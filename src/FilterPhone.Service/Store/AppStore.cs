using System.Collections.Concurrent;
using System.Threading.Channels;
using FilterPhone.Core;
using FilterPhone.Core.Status;
using FilterPhone.Core.Store;
using FilterPhone.Service.Engine;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Policy;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service.Store;

/// <summary>
/// Installs programs of <see cref="StoreCatalog"/> for everybody who uses this PC, one after the other: downloads the
/// maker's own installer over HTTPS, and runs it silently only if Windows confirms the maker's signature. Nothing that is
/// not in the catalog can be asked for, so a user without administrator rights can use it too.
/// </summary>
internal sealed class AppStore(ILogger<AppStore> log, ProtectionEngine? engine = null) : BackgroundService
{
    private const string FolderPrefix = "store-";
    private const int SuccessRebootInitiated = 1641;
    private const int SuccessRebootRequired = 3010;
    private const int AnotherInstallRunning = 1618;
    private const long MaxBytes = 2L * 1024 * 1024 * 1024;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan LatestFor = TimeSpan.FromHours(6);

    private readonly Channel<StoreApp> _queue = Channel.CreateUnbounded<StoreApp>();
    private readonly ConcurrentDictionary<string, StoreItemStatus> _now = new(StringComparer.Ordinal);      // waiting, running, or failed
    private readonly ConcurrentDictionary<string, (StoreRelease? Release, DateTimeOffset At)> _latest = new(StringComparer.Ordinal);
    private readonly HttpClient _http = NewClient();
    private Task _looking = Task.CompletedTask;

    /// <summary>Only on a PC that was activated, unless the dashboard turned the store off.</summary>
    private bool On => Choices.AppStore
        && engine?.Snapshot.Overall is not (OverallState.NotEnrolled or OverallState.AwaitingApproval or OverallState.RegistrationRejected);

    public StoreStatus Status()
    {
        if (!On)
        {
            return new StoreStatus(false, []);
        }
        var off = Choices.StoreOff;
        var items = StoreCatalog.All.Select(StatusOf).Where(s => s.State != StoreState.Available || !off.Contains(s.Id)).ToList();
        if (_looking.IsCompleted)
        {
            // Not waited for: "there is an update" appears the next time the store is shown.
            _looking = Task.Run(() => LookForUpdatesAsync([.. items.Where(i => i.State == StoreState.Installed).Select(i => i.Id)]));
        }
        return new StoreStatus(true, items);
    }

    internal StoreItemStatus StatusOf(StoreApp app)
    {
        if (_now.TryGetValue(app.Id, out var now) && now.State != StoreState.Available)
        {
            return now;
        }
        if (app.Program is not { } program)
        {
            return new StoreItemStatus(app.Id, SiteApps.Contains(app) ? StoreState.Installed : StoreState.Available);
        }
        var version = InstalledPrograms.VersionOf(program);
        var newer = version is not null && _latest.TryGetValue(app.Id, out var l) && StoreReleases.IsNewer(l.Release?.Version, version);
        return new StoreItemStatus(app.Id, version is null ? StoreState.Available : newer ? StoreState.UpdateAvailable : StoreState.Installed,
            Version: string.IsNullOrEmpty(version) ? null : version, Problem: now?.Problem);
    }

    /// <summary>False when there is no such program in the store of this PC.</summary>
    public bool Install(string id)
    {
        if (!On || StoreCatalog.Find(id) is not { } app || (app.Address is not null && Choices.StoreOff.Contains(id)))
        {
            return false;
        }
        if (app.Program is null)
        {
            SiteApps.Add(app);
            ChromePolicyRefresh.Notify(log);
            log.LogInformation("Store: {App} was added to Chrome's programs", id);
            return true;
        }
        var state = StatusOf(app).State;
        if (state is StoreState.Available or StoreState.UpdateAvailable)
        {
            _now[id] = new StoreItemStatus(id, StoreState.Waiting);
            _queue.Writer.TryWrite(app);
        }
        return true;
    }

    public bool Remove(string id)
    {
        if (StoreCatalog.Find(id) is not { Address: not null } app)
        {
            return false;
        }
        SiteApps.Remove(app);
        ChromePolicyRefresh.Notify(log);
        log.LogInformation("Store: {App} was removed from Chrome's programs", id);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (Directory.Exists(Paths.Updates))
        {
            foreach (var left in Directory.GetDirectories(Paths.Updates, FolderPrefix + "*"))      // the PC was turned off in the middle
            {
                Delete(left);
            }
        }
        await foreach (var app in _queue.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            var problem = await InstallProgramAsync(app, ct).ConfigureAwait(false);
            // Back to what Windows says about the program; a problem is kept until the next attempt.
            _now[app.Id] = new StoreItemStatus(app.Id, StoreState.Available, Problem: problem);
        }
    }

    /// <summary>Downloads, checks and runs the installer. Returns null, or what went wrong (<see cref="StoreProblems"/>).</summary>
    internal async Task<string?> InstallProgramAsync(StoreApp app, CancellationToken ct)
    {
        var program = app.Program ?? throw new ArgumentException("Not a program.", nameof(app));
        // Administrators only, so nobody can swap the file between the signature check and the installation.
        var folder = Path.Combine(Paths.Updates, FolderPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            SecureDirectory.EnsureAll();
            Directory.CreateDirectory(folder);
            Set(app, StoreState.Downloading, 0);
            var address = program.Direct ?? (await LatestAsync(app, ct).ConfigureAwait(false))?.Address
                ?? throw new HttpRequestException("The newest version is not known.");
            log.LogInformation("Store: downloading {App} from {Host}", app.Id, address.Host);
            var file = Path.Combine(folder, program.Msi ? "setup.msi" : "setup.exe");
            await DownloadAsync(address, file, p => Set(app, StoreState.Downloading, p), ct).ConfigureAwait(false);

            var reason = string.Empty;
            if (!program.Publishers.Any(p => SignatureVerifier.IsTrusted(file, p, out reason)))
            {
                log.LogWarning("Store: the installer of {App} is not signed by its maker ({Reason}); it was not run", app.Id, reason);
                return StoreProblems.NotTrusted;
            }
            foreach (var (name, text) in program.Files)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, name), text, ct).ConfigureAwait(false);
            }
            Set(app, StoreState.Installing, 0);
            var code = await RunAsync(program, file, folder, ct).ConfigureAwait(false);
            if (code is 0 or SuccessRebootInitiated or SuccessRebootRequired && InstalledPrograms.VersionOf(program) is not null)
            {
                log.LogInformation("Store: {App} was installed", app.Id);
                return null;
            }
            log.LogWarning("Store: {App} could not be installed (exit code {Code})", app.Id, code);
            return code == AnotherInstallRunning ? StoreProblems.InUse : StoreProblems.Failed;
        }
        catch (Exception e) when (!ct.IsCancellationRequested
                                  && e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Store: {App} could not be downloaded ({Type}: {Message})", app.Id, e.GetType().Name, e.Message);
            return StoreProblems.Download;
        }
        catch (Exception e) when (e is TimeoutException or System.ComponentModel.Win32Exception)
        {
            log.LogWarning("Store: {App} could not be installed ({Message})", app.Id, e.Message);
            return StoreProblems.Failed;
        }
        finally
        {
            Delete(folder);
        }
    }

    private static async Task<int> RunAsync(ProgramSource program, string file, string folder, CancellationToken ct)
    {
        var arguments = program.Arguments.Select(a => a.Replace(ProgramSource.Folder, folder + "\\", StringComparison.Ordinal));
        for (var attempt = 1; ; attempt++)
        {
            var r = program.Msi
                ? await ProcessRunner.RunAsync(Path.Combine(Paths.System32, "msiexec.exe"), ["/i", file, .. arguments], program.Timeout, ct, capture: false).ConfigureAwait(false)
                : await ProcessRunner.RunAsync(file, arguments, program.Timeout, ct, capture: false).ConfigureAwait(false);
            if (r.ExitCode != AnotherInstallRunning || attempt == 10)
            {
                return r.ExitCode;
            }
            await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);       // Windows installs one program at a time
        }
    }

    private async Task DownloadAsync(Uri address, string file, Action<double> progress, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(DownloadTimeout);
        // .NET never follows a redirect from https to http.
        using var response = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? 0;
        await using var from = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using var to = File.Create(file);
        var buffer = new byte[256 * 1024];
        long done = 0;
        while (await from.ReadAsync(buffer, limit.Token).ConfigureAwait(false) is var n and > 0)
        {
            done += n;
            if (done > MaxBytes)
            {
                throw new IOException("The installer is too large.");
            }
            await to.WriteAsync(buffer.AsMemory(0, n), limit.Token).ConfigureAwait(false);
            if (total > 0)
            {
                progress(Math.Min(1, (double)done / total));
            }
        }
    }

    // ------------------------------------------------------------------ versions

    private async Task LookForUpdatesAsync(IReadOnlyList<string> installed)
    {
        foreach (var app in installed.Select(StoreCatalog.Find).OfType<StoreApp>().Where(a => a.Program?.Latest is not null))
        {
            if (_latest.TryGetValue(app.Id, out var l) && DateTimeOffset.UtcNow - l.At < LatestFor)
            {
                continue;
            }
            try
            {
                await LatestAsync(app, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
            {
                _latest[app.Id] = (null, DateTimeOffset.UtcNow);
            }
        }
    }

    internal async Task<StoreRelease?> LatestAsync(StoreApp app, CancellationToken ct)
    {
        if (app.Program is not { Index: { } index, Latest: { } latest })
        {
            return null;
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        var release = latest(await _http.GetStringAsync(index, limit.Token).ConfigureAwait(false));
        _latest[app.Id] = (release, DateTimeOffset.UtcNow);
        return release;
    }

    // ------------------------------------------------------------------ helpers

    private void Set(StoreApp app, StoreState state, double progress) => _now[app.Id] = new StoreItemStatus(app.Id, state, progress);

    private static HttpClient NewClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { MaxAutomaticRedirections = 5, ConnectTimeout = TimeSpan.FromSeconds(20) })
        {
            Timeout = DownloadTimeout,
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("FilterPhone-Desktop/" + ProductConfig.Version);
        return client;
    }

    private static void Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public override void Dispose()
    {
        _http.Dispose();
        base.Dispose();
    }
}
