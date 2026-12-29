using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using FilterPhone.Core;
using FilterPhone.Core.Api;
using FilterPhone.Core.Diagnostics;
using FilterPhone.Core.Removal;
using FilterPhone.Core.Status;
using FilterPhone.Core.Util;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Legacy;
using FilterPhone.Service.Policy;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service.Engine;

/// <summary>Outcome of checking a removal code.</summary>
internal enum RemovalAuthorization
{
    Authorized,
    NotRequired,
    WrongCode,
}

public sealed class EnrollmentException(string code, string? serverMessage = null) : Exception(code)
{
    public string Code { get; } = code;
    public string? ServerMessage { get; } = serverMessage;
}

/// <summary>
/// The protection loop. Every 15 seconds (or immediately after a network change, resume or UI request) it
/// makes each layer converge to its required state and records a separate, verified check per layer.
/// All the filtering happens inside Chrome: sites through this PC's own filtering DNS address, pictures by FilterPhone's
/// extension on the PC itself. Until Chrome has the extension it opens no site (<see cref="BrowsingHold"/>).
/// Every corrective action goes through a bounded back-off; an exception in one step never stops the loop
/// or the other layers.
/// </summary>
internal sealed class ProtectionEngine(
    ILogger<ProtectionEngine> log,
    ChromeOnlyEnforcer chromeOnly,
    UpdateStatus updateStatus) : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HeldTickInterval = TimeSpan.FromSeconds(5);     // browsing is held: open it soon after the filter is in
    private static readonly TimeSpan VerifyEvery = TimeSpan.FromMinutes(30);
    // Dashboard changes (blocks, pause, removal codes) arrive with the server sync: a PC
    // syncs at least this often (the server's 15-minute default is for phone batteries; a PC is always on).
    private static readonly TimeSpan DashboardSyncEvery = TimeSpan.FromSeconds(60);
    // How often this PC's filtering DNS address is asked (proof that sites are filtered), how often the Chrome profiles
    // are looked at for the picture filter, and how long Chrome may take to install it before that is a failure.
    private static readonly TimeSpan DnsProbeEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ExtensionCheckEvery = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ExtensionInstallGrace = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, LayerCheck> _checks = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private readonly Backoff _apiBackoff = new();
    private readonly Backoff _policyBackoff = new([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)]);
    private readonly Backoff _chromeBackoff = new([TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2)]);

    private MachineState _state = new();
    private volatile ProtectionSnapshot _snapshot = new() { Overall = OverallState.NotEnrolled, Checks = new Dictionary<string, LayerCheck>() };
    private DateTimeOffset _nextServerSync = DateTimeOffset.MinValue;
    private DateTimeOffset _nextChromeVerify = DateTimeOffset.MinValue;
    private DateTimeOffset _nextRegistrationCheck = DateTimeOffset.MinValue;
    private DateTimeOffset _nextDnsProbe = DateTimeOffset.MinValue;
    private DateTimeOffset _nextExtensionCheck = DateTimeOffset.MinValue;
    private DateTimeOffset? _extensionMissingSince;
    private DateTimeOffset? _lastVerified;
    private bool _stoodDown;                    // everything was already taken down for this pause
    private bool _synced;                       // the server answered since the service started
    private bool _oldVpnRemoved;                // nothing is left of a version that filtered through a VPN
    private Task _chromeRestart = Task.CompletedTask;       // an open Chrome is being restarted with the new settings
    private Task<ChromeInstallResult>? _chromeInstall;      // Google Chrome is being downloaded and installed
    private (Catalog Catalog, DateTimeOffset At)? _catalog;

    public ProtectionSnapshot Snapshot => _snapshot;

    /// <summary>This PC is activated and protection is not paused.</summary>
    public bool Enforcing => _state.Enrolled && !Paused(DateTimeOffset.UtcNow);

    private bool Paused(DateTimeOffset now) => _state.PausedUntil is { } until && now < until;

    public void Wake() => _wake.Release();

    // ------------------------------------------------------------------ loop

    /// <summary>
    /// Reads who this PC is before anything else starts, the pipe to the program included: a PC that is registered must
    /// never be shown as new, not even in the first seconds after an update.
    /// </summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                SecureDirectory.EnsureAll();
                _state = MachineState.Load();
                if (string.IsNullOrEmpty(_state.DeviceUid))
                {
                    _state.DeviceUid = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
                    _state.Save();
                }
                break;
            }
            catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
            {
                log.LogWarning(e, "The saved state cannot be read yet; trying again");
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }
        Publish();
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        NetworkChange.NetworkAddressChanged += (_, _) => Wake();
        NetworkChange.NetworkAvailabilityChanged += (_, _) => Wake();
        log.LogInformation("FilterPhone service {Version} started on {Edition} build {Build}", ProductConfig.Version,
            WindowsInfo.EditionId, WindowsInfo.Build);
        UserSession.ReopenAppAfterUpdate(log);

        var lastWall = DateTimeOffset.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await TickAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                log.LogError(e, "Protection tick failed; continuing");
            }
            finally
            {
                _gate.Release();
                Publish();
            }

            try
            {
                await _wake.WaitAsync(_state.Enrolled && BrowsingHold.Active ? HeldTickInterval : TickInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            var now = DateTimeOffset.UtcNow;
            if (now - lastWall > TickInterval * 4)
            {
                // The machine slept (or the clock jumped): re-check everything now instead of trusting old results.
                log.LogInformation("Resume or clock change detected; re-verifying");
                _nextServerSync = _nextDnsProbe = _nextExtensionCheck = DateTimeOffset.MinValue;
            }
            lastWall = now;
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        RemoveOldVpn();
        if (!_state.Enrolled)
        {
            await RegistrationTickAsync(ct).ConfigureAwait(false);
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var token = SecretStore.Get(SecretStore.Token);
        if (token is null)
        {
            Set(Layers.Enrollment, CheckState.Failed, "secrets_missing");
            return;
        }
        Set(Layers.Enrollment, CheckState.Ok, _state.ServerStatus == "unauthorized" ? "unauthorized" : "enrolled");

        // Maintenance pause (set by the administrator in the dashboard): stand everything down — no component
        // stays active. Keep talking to the server so we learn when it is resumed; and the PC re-arms on its own
        // at PausedUntil even if it never hears back, so a pause can never become permanent.
        if (Paused(now))
        {
            await StandDownForPauseAsync(ct).ConfigureAwait(false);
            await ServerSyncIfDueAsync(token, now, ct).ConfigureAwait(false);
            return;
        }
        _stoodDown = false;

        CheckExtension(now);
        ApplyChromeSettings();
        await ServerSyncIfDueAsync(token, now, ct).ConfigureAwait(false);
        await CheckSecureDnsAsync(now, ct).ConfigureAwait(false);
        await EnsureChromeOnlyAsync(now, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ filtering in Chrome

    /// <summary>
    /// Everything the filtering needs from Chrome, as Chrome policy: the picture filter, the filtering DNS, ad blocking —
    /// and no browsing at all until the picture filter is installed and this PC has its filtering DNS address.
    /// </summary>
    private void ApplyChromeSettings()
    {
        var template = Choices.DnsTemplate;
        var changed = false;
        var started = false;        // filtering starts now: a Chrome that is open does not have it yet
        var released = false;       // the picture filter is in: a Chrome that is open still holds browsing
        try
        {
            var ready = template is not null && Is(Layers.ChromeExtension, CheckState.Ok);
            if (!ready)
            {
                started = BrowsingHold.Set(hold: true, log);            // first, so nothing opens before the rest is in place
            }
            changed |= FilterExtensionEnforcer.Apply(_state, paused: false, Choices.ChromeFilter, log);
            if (template is not null && SecureDnsEnforcer.Apply(_state, template))
            {
                changed = true;
                started |= ready && !BrowsingHold.Active;
                log.LogInformation("Chrome's filtering settings were (re)applied");
            }
            if (ready)
            {
                changed |= AdBlockEnforcer.Apply(_state, log);
                released = BrowsingHold.Set(hold: false, log);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            log.LogWarning(e, "Chrome settings could not be applied; retrying next tick");
        }
        if (started || released)
        {
            var now = DateTimeOffset.UtcNow;
            if (!ChromePolicyRefresh.Notify(log, wait: TimeSpan.FromSeconds(5)))
            {
                // One after the other, and not on this loop: the user gets a minute before the first one.
                _chromeRestart = _chromeRestart.ContinueWith(_ => RestartChrome(now, tellFirst: started), CancellationToken.None,
                    TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
        else if (changed)
        {
            ChromePolicyRefresh.Notify(log);
        }
        var applied = SecureDnsEnforcer.Applied(template);
        Set(Layers.ChromePolicy, applied ? CheckState.Ok : CheckState.Pending, applied ? "applied" : "not_applied");
    }

    private void RestartChrome(DateTimeOffset changed, bool tellFirst)
    {
        try
        {
            ChromeRestart.InUserSessions(changed, tellFirst, log);
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Chrome could not be restarted; it follows the new settings within 15 minutes");
        }
    }

    /// <summary>
    /// Whether Chrome installed the picture filter (in at least one profile). Before Chrome was ever opened there is no
    /// profile: Chrome downloads the filter once it is opened.
    /// </summary>
    private void CheckExtension(DateTimeOffset now)
    {
        if (now < _nextExtensionCheck)
        {
            return;
        }
        _nextExtensionCheck = now + (BrowsingHold.Active ? TimeSpan.Zero : ExtensionCheckEvery);
        var (profiles, with) = FilterExtensionEnforcer.InstalledIn();
        if (with > 0)
        {
            _extensionMissingSince = null;
            Set(Layers.ChromeExtension, CheckState.Ok, with == profiles ? "installed" : "installed_some");
            return;
        }
        if (profiles == 0)
        {
            _extensionMissingSince = null;
            Set(Layers.ChromeExtension, CheckState.Pending, "no_chrome_profile_yet");
            return;
        }
        _extensionMissingSince ??= now;
        var late = now - _extensionMissingSince > ExtensionInstallGrace;
        Set(Layers.ChromeExtension, late ? CheckState.Failed : CheckState.Pending, late ? "not_installed_in_chrome" : "not_installed_yet");
    }

    private async Task CheckSecureDnsAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (Choices.DnsTemplate is not { } template)
        {
            Set(Layers.SecureDns, _synced ? CheckState.Failed : CheckState.Pending, "no_dns_address");
            return;
        }
        if (now >= _nextDnsProbe)
        {
            await ProbeSecureDnsAsync(template, now, ct).ConfigureAwait(false);
        }
        if (Is(Layers.SecureDns, CheckState.Ok) && Is(Layers.ChromeExtension, CheckState.Ok) && _state.ProtectedSince is null)
        {
            _state.ProtectedSince = now;
            _state.Save();
        }
    }

    /// <summary>Asks this PC's filtering DNS address for the API host, as Chrome would.</summary>
    private async Task ProbeSecureDnsAsync(string template, DateTimeOffset now, CancellationToken ct)
    {
        _nextDnsProbe = now + DnsProbeEvery;
        try
        {
            using var api = CreateApi();
            var answers = await api.ResolveSecureAsync(template, ProductConfig.Current.ApiBaseUrl.Host, ct).ConfigureAwait(false);
            if (answers.Count > 0 && !answers.Any(a => a.Equals(IPAddress.Any)))
            {
                Set(Layers.SecureDns, CheckState.Ok, "answers");
                if (Is(Layers.ChromeExtension, CheckState.Ok))
                {
                    _lastVerified = now;
                }
                return;
            }
            Set(Layers.SecureDns, CheckState.Failed, "no_answer");
        }
        catch (ApiException e)
        {
            if (e.IsTransient)
            {
                _nextDnsProbe = now + TimeSpan.FromMinutes(1);
                Set(Layers.SecureDns, CheckState.Pending, "unreachable");
            }
            else
            {
                Set(Layers.SecureDns, CheckState.Failed, e.Kind is ApiErrorKind.Forbidden or ApiErrorKind.Unauthorized ? "refused" : "invalid_answer");
            }
        }
    }

    // ------------------------------------------------------------------ pause

    /// <summary>
    /// Dashboard maintenance pause: take every restriction off, so the PC is completely unfiltered and unblocked for
    /// the duration. Nothing here is destructive — a normal tick re-arms everything when the pause ends (the picture
    /// filter stays installed and only stands down).
    /// </summary>
    private async Task StandDownForPauseAsync(CancellationToken ct)
    {
        if (_stoodDown)
        {
            return;
        }
        try
        {
            BrowsingHold.Set(hold: false, log);                               // browsing opens first
            await chromeOnly.RemoveAsync(_state, ct).ConfigureAwait(false);   // browser restriction + Store block + Chrome settings off
            FilterExtensionEnforcer.Apply(_state, paused: true, Choices.ChromeFilter, log);
            DesktopExtrasEnforcer.RemoveAll(_state);                          // optional Windows blocks off
            AdBlockEnforcer.RemoveAll(_state);                                // ad-blocking extension off
            _state.Save();
            _stoodDown = true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Pause: could not fully remove the blocks (will retry next tick)");
        }
        ChromePolicyRefresh.Notify(log);
        Set(Layers.SecureDns, CheckState.Pending, "paused");
        Set(Layers.ChromeExtension, CheckState.Pending, "paused");
        _nextDnsProbe = _nextExtensionCheck = _nextChromeVerify = DateTimeOffset.MinValue;      // check everything when it ends
    }

    // ------------------------------------------------------------------ old versions

    /// <summary>Takes down what a version that filtered through a VPN left on this PC, activated or not.</summary>
    private void RemoveOldVpn()
    {
        if (_oldVpnRemoved)
        {
            return;
        }
        try
        {
            OldVpn.Remove(log);
            _oldVpnRemoved = true;
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Not everything of the old VPN could be removed yet; retrying next tick");
        }
    }

    // ------------------------------------------------------------------ server

    private async Task ServerSyncIfDueAsync(string token, DateTimeOffset now, CancellationToken ct)
    {
        if (now >= _nextServerSync && _apiBackoff.CanAttempt(now))
        {
            await ServerSyncAsync(token, now, ct).ConfigureAwait(false);
        }
    }

    private async Task ServerSyncAsync(string token, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            using var api = CreateApi();
            var device = await api.GetDeviceAsync(token, ct).ConfigureAwait(false);
            _synced = true;
            _apiBackoff.Succeeded();
            _state.ServerStatus = device.Status;
            _state.ServerMessage = device.Message;
            _state.LevelName = device.LevelName;
            _state.DeviceName = device.Name;
            _state.HeartbeatIntervalSeconds = device.HeartbeatIntervalSeconds;
            if (device.SupportWhatsApp.Length > 0)
            {
                _state.SupportWhatsApp = device.SupportWhatsApp;
            }

            var hb = await api.HeartbeatAsync(token, BuildHeartbeat(), ct).ConfigureAwait(false);
            _state.PolicyVersion = hb.PolicyVersion ?? _state.PolicyVersion;
            _state.ServerStatus = hb.Status.Length > 0 ? hb.Status : _state.ServerStatus;
            _state.PausedUntil = hb.PausedUntil;      // maintenance pause from the dashboard (null once resumed/expired)
            ApplyServerControls(hb);
            _state.Save();
            var serverInterval = TimeSpan.FromSeconds(Math.Max(1, Math.Min(hb.IntervalSeconds, _state.HeartbeatIntervalSeconds)));
            _nextServerSync = now + (serverInterval < DashboardSyncEvery ? serverInterval : DashboardSyncEvery);
        }
        catch (ApiException e)
        {
            if (e.Kind == ApiErrorKind.Unauthorized)
            {
                // The device was removed on the server. Protection stays in place; the user is told.
                _state.ServerStatus = "unauthorized";
                _state.Save();
                _nextServerSync = now + TimeSpan.FromMinutes(15);
            }
            else if (e.Kind == ApiErrorKind.Forbidden)
            {
                _nextServerSync = now + TimeSpan.FromMinutes(5);
            }
            else
            {
                var delay = _apiBackoff.Failed(now);
                _nextServerSync = now + delay;
                log.LogWarning("Server sync failed ({Kind} {Status}); retry in {Delay}", e.Kind, e.Status, delay);
            }
        }
    }

    private async Task EnsureChromeOnlyAsync(DateTimeOffset now, CancellationToken ct)
    {
        // Optional Windows blocks the dashboard turned on (Copilot, widgets, Spotlight, web search, USB).
        if (DesktopExtrasEnforcer.Apply(_state, log))
        {
            ChromePolicyRefresh.Notify(log);        // one of them (downloads) is a Chrome policy
        }
        if (InstallingChrome(now, ct))
        {
            Set(Layers.ChromeOnly, CheckState.Pending, "chrome_installing");
            return;
        }
        if (!_policyBackoff.CanAttempt(now))
        {
            return;
        }
        try
        {
            var current = _checks.TryGetValue(Layers.ChromeOnly, out var c) ? c : LayerCheck.Unknown(Layers.ChromeOnly);
            // (On Windows Home nothing is applied, so "turned off from the dashboard" is final until the choice changes.)
            var offOnHome = _state.AppLockerMode is null && current is { State: CheckState.Ok, Code: "disabled_by_admin" };
            if ((_state.AppLockerMode is null && !offOnHome) || current.State == CheckState.Failed || ChromeOnlyEnforcer.PolicyOutdated(_state))
            {
                var applied = await chromeOnly.ApplyAsync(_state, ct).ConfigureAwait(false);
                Set(Layers.ChromeOnly, applied.State, applied.Code);
                if (applied.State is CheckState.Failed or CheckState.Unsupported)
                {
                    var store = await chromeOnly.VerifyStoreAsync(_state, applied, ct).ConfigureAwait(false);
                    Set(Layers.StoreBlock, store.State, store.Code);
                    _policyBackoff.Failed(now);
                    return;
                }
                _nextChromeVerify = DateTimeOffset.MinValue;
            }
            if (now >= _nextChromeVerify)
            {
                var verified = await chromeOnly.VerifyAsync(_state, ct).ConfigureAwait(false);
                Set(Layers.ChromeOnly, verified.State, verified.Code);
                var store = await chromeOnly.VerifyStoreAsync(_state, verified, ct).ConfigureAwait(false);
                Set(Layers.StoreBlock, store.State, store.Code);
                _nextChromeVerify = now + (verified.State == CheckState.Ok ? VerifyEvery : TimeSpan.FromMinutes(1));
                if (verified.State == CheckState.Ok)
                {
                    _policyBackoff.Succeeded();
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException
                                      or System.ComponentModel.Win32Exception)
        {
            log.LogWarning(e, "Chrome-only enforcement step failed");
            Set(Layers.ChromeOnly, CheckState.Failed, "error");
            _policyBackoff.Failed(now);
        }
    }

    /// <summary>
    /// Without Chrome the PC has no allowed browser: install it (in the background, so the loop keeps running) and
    /// retry with a back-off. True while an installation is running.
    /// </summary>
    private bool InstallingChrome(DateTimeOffset now, CancellationToken ct)
    {
        if (_chromeInstall is { } running)
        {
            if (!running.IsCompleted)
            {
                return true;
            }
            _chromeInstall = null;
            if (running.IsCompletedSuccessfully && ChromeInstaller.Ok(running.Result))
            {
                _chromeBackoff.Succeeded();
                _policyBackoff.Succeeded();                         // apply and check the browser rules now
                _nextChromeVerify = _nextExtensionCheck = DateTimeOffset.MinValue;
            }
            else
            {
                if (running.Exception is { } e)
                {
                    log.LogWarning(e, "Installing Google Chrome failed");
                }
                _chromeBackoff.Failed(now);
            }
        }
        if (!Choices.ChromeOnly || !_chromeBackoff.CanAttempt(now) || ChromeOnlyEnforcer.FindChrome() is not null)
        {
            return false;
        }
        _chromeInstall = Task.Run(async () =>
        {
            try
            {
                return await ChromeInstaller.EnsureAsync(log, ct).ConfigureAwait(false);
            }
            finally
            {
                Wake();
            }
        }, ct);
        return true;
    }

    // ------------------------------------------------------------------ enrolment (from the UI)

    public async Task EnrollAsync(string code, string deviceName, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_state.Enrolled && _state.ServerStatus != "unauthorized")
            {
                throw new EnrollmentException("already_enrolled");
            }
            using var api = CreateApi();
            if (_state.Registration is not null)
            {
                // An activation code replaces a registration that was still waiting.
                await WithdrawRegistrationAsync(api, ct).ConfigureAwait(false);
            }
            EnrollmentResult result;
            try
            {
                result = await api.EnrollAsync(code, deviceName.Length > 0 ? deviceName : "מחשב Windows",
                    _state.DeviceUid, ct).ConfigureAwait(false);
            }
            catch (ApiException e)
            {
                throw new EnrollmentException(e.Kind switch
                {
                    ApiErrorKind.Forbidden => "invalid_code",
                    ApiErrorKind.RateLimited => "rate_limited",
                    ApiErrorKind.Conflict => "conflict",
                    ApiErrorKind.Network or ApiErrorKind.Timeout or ApiErrorKind.Tls => "network",
                    _ => "server",
                }, e.ServerMessage);
            }
            SecretStore.Put(SecretStore.Token, result.Token);
            _state.Enrolled = true;
            _state.DeviceId = result.DeviceId;
            _state.DeviceName = deviceName;
            _state.LevelName = result.LevelName;
            _state.ServerStatus = result.Status;
            _state.ServerMessage = null;
            _state.Save();
            _nextServerSync = DateTimeOffset.MinValue;
            log.LogInformation("Enrolled as device {Id}", result.DeviceId);
        }
        finally
        {
            _gate.Release();
            Wake();
        }
    }

    // ------------------------------------------------------------------ registration (from the UI)

    /// <summary>The registration form's levels and options, from the server (cached for 10 minutes).</summary>
    public async Task<Catalog> CatalogAsync(CancellationToken ct)
    {
        if (_catalog is { } c && DateTimeOffset.UtcNow - c.At < TimeSpan.FromMinutes(10))
        {
            return c.Catalog;
        }
        using var api = CreateApi();
        var fresh = await api.GetCatalogAsync(ct).ConfigureAwait(false);
        _catalog = (fresh, DateTimeOffset.UtcNow);
        return fresh;
    }

    /// <summary>
    /// Sends a registration request, like the phone app's "הצטרפות לשירות". The PC keeps a device token,
    /// but nothing is filtered or blocked until the administrator approves the request in the
    /// dashboard; then the service activates protection by itself (<see cref="RegistrationTickAsync"/>).
    /// </summary>
    public async Task RegisterAsync(RegistrationForm form, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(form);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_state.Enrolled && _state.ServerStatus != "unauthorized")
            {
                throw new EnrollmentException("already_enrolled");
            }
            if (_state.Registration is { Status: "pending" })
            {
                throw new EnrollmentException(Core.Ipc.IpcProtocol.Errors.AlreadyRegistered);
            }
            using var api = CreateApi();
            if (_state.Registration is not null)
            {
                await WithdrawRegistrationAsync(api, ct).ConfigureAwait(false);   // a refused request is replaced
            }
            var deviceName = form.DeviceName.Trim().Length > 0 ? form.DeviceName.Trim() : "מחשב Windows";
            RegistrationResult result;
            try
            {
                result = await api.RegisterAsync(form with { DeviceName = deviceName }, _state.DeviceUid, ct)
                    .ConfigureAwait(false);
            }
            catch (ApiException e)
            {
                throw new EnrollmentException(e.Kind switch
                {
                    ApiErrorKind.Forbidden => Core.Ipc.IpcProtocol.Errors.RegistrationClosed,
                    ApiErrorKind.RateLimited => "rate_limited",
                    ApiErrorKind.Conflict => "conflict",
                    ApiErrorKind.BadRequest => "bad_request",
                    ApiErrorKind.Network or ApiErrorKind.Timeout or ApiErrorKind.Tls => "network",
                    _ => "server",
                }, e.ServerMessage);
            }
            SecretStore.Put(SecretStore.Token, result.Token);
            _state.Enrolled = false;
            _state.DeviceId = result.DeviceId;
            _state.DeviceName = deviceName;
            _state.ServerStatus = result.Status;
            _state.ServerMessage = null;
            _state.Registration = new PendingRegistration
            {
                Status = "pending",
                Message = result.Message,
                RequestId = result.RequestId,
                Name = form.Name.Trim(),
                Phone = form.Phone.Trim(),
                Email = form.Email.Trim(),
                Level = form.Level,
                Options = [.. form.Options],
                WebLevel = form.WebLevel,
                Desktop = new Dictionary<string, bool>(form.Desktop),
                Note = form.Note.Trim(),
                SubmittedAt = DateTimeOffset.UtcNow,
            };
            _state.Save();
            _nextRegistrationCheck = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(20);
            log.LogInformation("Registration request {Request} sent (device {Id}); waiting for the administrator",
                result.RequestId, result.DeviceId);
        }
        finally
        {
            _gate.Release();
            Publish();
            Wake();
        }
    }

    /// <summary>Withdraws a registration that was not approved yet (also a refused one).</summary>
    public async Task CancelRegistrationAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_state.Enrolled || _state.Registration is null)
            {
                return;
            }
            using var api = CreateApi();
            await WithdrawRegistrationAsync(api, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            Publish();
            Wake();
        }
    }

    /// <summary>Caller holds the gate. Best effort on the server; always forgets the request locally.</summary>
    private async Task WithdrawRegistrationAsync(FilterPhoneApiClient api, CancellationToken ct)
    {
        if (SecretStore.Get(SecretStore.Token) is { } token && !_state.Enrolled)
        {
            try
            {
                await api.CancelRegistrationAsync(token, ct).ConfigureAwait(false);
            }
            catch (ApiException e)
            {
                log.LogInformation("Registration cancel on the server: {Kind}", e.Kind);
            }
        }
        SecretStore.Delete(SecretStore.Token);
        _state.Registration = null;
        _state.DeviceId = null;
        _state.ServerStatus = null;
        _state.ServerMessage = null;
        _state.Save();
        log.LogInformation("Registration withdrawn");
    }

    /// <summary>
    /// While a registration waits: asks the server every ~30 seconds. When the administrator approved it, protection
    /// starts by itself; from then on everything is as if the PC had been activated with a code.
    /// </summary>
    private async Task RegistrationTickAsync(CancellationToken ct)
    {
        var reg = _state.Registration;
        var now = DateTimeOffset.UtcNow;
        if (reg is null && now >= _nextRegistrationCheck && SecretStore.Get(SecretStore.Token) is { } kept)
        {
            await RestoreRegistrationAsync(kept, now, ct).ConfigureAwait(false);
            return;
        }
        if (reg is not { Status: "pending" } || now < _nextRegistrationCheck)
        {
            return;
        }
        var token = SecretStore.Get(SecretStore.Token);
        if (token is null)
        {
            _state.Registration = null;
            _state.Save();
            return;
        }
        _nextRegistrationCheck = now + TimeSpan.FromSeconds(30);
        using var api = CreateApi();
        try
        {
            var device = await api.GetDeviceAsync(token, ct).ConfigureAwait(false);
            reg.LastChecked = now;
            reg.Message = device.Message;
            _state.ServerStatus = device.Status;
            switch (device.Status)
            {
                case "active":
                    CompleteApproval(device);
                    break;
                case "rejected":
                    reg.Status = "rejected";
                    log.LogInformation("Registration was not approved");
                    break;
            }
        }
        catch (ApiException e) when (e.Kind == ApiErrorKind.Unauthorized)
        {
            reg.Status = "rejected";
            reg.Message = "הבקשה כבר לא קיימת בשרת. אפשר לשלוח בקשה חדשה.";
        }
        catch (ApiException e)
        {
            _nextRegistrationCheck = now + TimeSpan.FromMinutes(1);
            log.LogInformation("Registration check failed ({Kind}); retrying", e.Kind);
        }
        _state.Save();
    }

    /// <summary>
    /// The saved state was lost (a damaged file) but this PC's token is still here: the server knows the PC, so the
    /// customer is not asked to register again.
    /// </summary>
    private async Task RestoreRegistrationAsync(string token, DateTimeOffset now, CancellationToken ct)
    {
        _nextRegistrationCheck = now + TimeSpan.FromMinutes(1);
        using var api = CreateApi();
        try
        {
            var device = await api.GetDeviceAsync(token, ct).ConfigureAwait(false);
            if (device.Status == "active")
            {
                log.LogWarning("The saved state was lost; the registration was restored from the server");
                CompleteApproval(device);
            }
        }
        catch (ApiException e) when (e.Kind == ApiErrorKind.Unauthorized)
        {
            SecretStore.Delete(SecretStore.Token);      // removed on the server: a new registration is needed
        }
        catch (ApiException e)
        {
            log.LogInformation("Restoring the registration: {Kind}; retrying", e.Kind);
        }
    }

    private void CompleteApproval(DeviceInfo device)
    {
        _state.Enrolled = true;
        _state.Registration = null;
        _state.DeviceId = device.DeviceId;
        _state.DeviceName = device.Name.Length > 0 ? device.Name : _state.DeviceName;
        _state.LevelName = device.LevelName;
        _state.ServerStatus = device.Status;
        _state.ServerMessage = null;
        _state.Save();
        _nextServerSync = DateTimeOffset.MinValue;
        log.LogInformation("Registration approved: device {Id} activated", device.DeviceId);
        Wake();
    }

    public async Task<ProtectionSnapshot> VerifyNowAsync(CancellationToken ct)
    {
        _nextServerSync = _nextDnsProbe = _nextExtensionCheck = _nextChromeVerify = _nextRegistrationCheck = DateTimeOffset.MinValue;
        _apiBackoff.Succeeded();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await TickAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            Publish();
        }
        return _snapshot;
    }

    public string Diagnostics() =>
        DiagnosticReport.Build(_snapshot, ServiceLog.Instance?.Recent() ?? [], DateTimeOffset.UtcNow);

    // ------------------------------------------------------------------ helpers

    private static FilterPhoneApiClient CreateApi() => new(ProductConfig.Current.ApiBaseUrl);

    private bool Is(string layer, CheckState state) => _checks.TryGetValue(layer, out var c) && c.State == state;

    /// <summary>The dashboard's choices for this PC and, once, the key that verifies its removal codes.</summary>
    private void ApplyServerControls(HeartbeatResult hb)
    {
        if (hb.Controls is { } controls && Choices.Save(controls))
        {
            log.LogInformation("Dashboard settings changed: Chrome only {Chrome}, Store blocked {Store}",
                controls.ChromeOnly, controls.BlockStore);
            _nextChromeVerify = DateTimeOffset.MinValue;      // re-apply and re-verify now
            _policyBackoff.Succeeded();
            Set(Layers.ChromeOnly, CheckState.Pending, "not_applied");
        }
        if (hb.RemovalKey is { } key && !SecretStore.Has(SecretStore.RemovalKey))
        {
            SecretStore.Put(SecretStore.RemovalKey, key);
            log.LogInformation("Removal-code key received; removing FilterPhone now needs a code from the dashboard");
        }
    }

    /// <summary>
    /// Checks a removal code from the dashboard. A valid code authorizes the uninstaller for a short time; it
    /// changes nothing else (protection keeps running until the uninstaller removes it).
    /// </summary>
    internal async Task<RemovalAuthorization> AuthorizeRemovalAsync(string code, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (!RemovalGate.CodeRequired(_state))
            {
                return RemovalAuthorization.NotRequired;
            }
            if (_state.DeviceId is not int id || !RemovalCode.Verify(SecretStore.Get(SecretStore.RemovalKey), id, code, now))
            {
                log.LogWarning("Removal code rejected");
                return RemovalAuthorization.WrongCode;
            }
            _state.RemovalAuthorizedUntil = now + RemovalPolicy.AuthorizationLifetime;
            _state.Save();
            log.LogWarning("Removal authorized with a code from the dashboard (valid for {Minutes} minutes)",
                (int)RemovalPolicy.AuthorizationLifetime.TotalMinutes);
            return RemovalAuthorization.Authorized;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string StateWord(CheckState s) => s switch
    {
        CheckState.Ok => "ok",
        CheckState.Pending => "pending",
        CheckState.Failed => "failed",
        CheckState.Unsupported => "unsupported",
        _ => "unknown",
    };

    private HeartbeatReport BuildHeartbeat() => new()
    {
        Windows = new WindowsReport(_snapshot.Overall.ToString(), WindowsInfo.EditionId, WindowsInfo.Build,
            _state.ProtectedSince?.ToUnixTimeSeconds(),
            Layers.All.ToDictionary(l => l, l => StateWord(_checks.TryGetValue(l, out var c) ? c.State : CheckState.Unknown), StringComparer.Ordinal)),
        WantRemovalKey = !SecretStore.Has(SecretStore.RemovalKey),
        AppVersion = ProductConfig.Version,
        DeviceUid = _state.DeviceUid,
        PolicyVersion = _state.PolicyVersion,
    };

    private void Set(string layer, CheckState state, string code) =>
        _checks[layer] = new LayerCheck(layer, state, code, DateTimeOffset.UtcNow);

    private void Publish()
    {
        var checks = Layers.All.ToDictionary(l => l, l => _checks.TryGetValue(l, out var c) ? c : LayerCheck.Unknown(l));
        var now = DateTimeOffset.UtcNow;
        var ctx = new EvaluationContext(_state.Enrolled, _state.ServerStatus, now)
        {
            Registration = _state.Enrolled ? null : _state.Registration?.Status,
        };
        var reg = _state.Enrolled ? null : _state.Registration;
        var paused = Paused(now);
        _snapshot = new ProtectionSnapshot
        {
            Overall = paused ? OverallState.Paused : ProtectionEvaluator.Evaluate(checks, ctx),
            PausedUntil = paused ? _state.PausedUntil : null,
            Checks = checks,
            DeviceId = _state.DeviceId,
            DeviceName = _state.DeviceName,
            LevelName = _state.LevelName,
            ServerStatus = _state.ServerStatus,
            ServerMessage = _state.ServerMessage,
            LastVerified = _lastVerified,
            ProtectedSince = _state.ProtectedSince,
            WindowsEdition = WindowsInfo.EditionId,
            WindowsBuild = WindowsInfo.Build,
            SupportWhatsApp = _state.SupportWhatsApp.Length > 0 ? _state.SupportWhatsApp : ProductConfig.Current.SupportWhatsApp,
            SupportEmailConfigured = ProductConfig.Current.SupportEmail.Length > 0,
            Update = updateStatus.Read().State,
            UpdateVersion = updateStatus.Read().Version,
            Registration = reg is null ? null : new RegistrationInfo
            {
                Status = reg.Status,
                Message = reg.Message,
                Name = reg.Name,
                Phone = reg.Phone,
                Email = reg.Email,
                Level = reg.Level,
                Options = [.. reg.Options],
                WebLevel = reg.WebLevel,
                Desktop = new Dictionary<string, bool>(reg.Desktop),
                Note = reg.Note,
                SubmittedAt = reg.SubmittedAt,
                LastChecked = reg.LastChecked,
            },
        };
    }
}
