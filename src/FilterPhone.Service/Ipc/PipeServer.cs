using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FilterPhone.Core.Api;
using FilterPhone.Core.Ipc;
using FilterPhone.Service.Engine;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Store;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service.Ipc;

/// <summary>
/// Local IPC for the unprivileged UI. The pipe ACL admits only SYSTEM, Administrators and interactively
/// signed-in users (network logons are denied). The command set cannot weaken protection: status,
/// first-time enrolment, verification, reconnect and a redacted diagnostic report. Every request is parsed
/// strictly, size-limited and rate-limited; file paths are never accepted from the client.
/// </summary>
internal sealed partial class PipeServer(ILogger<PipeServer> log, ProtectionEngine engine, FilterPhone.Service.Update.UpdateManager updates,
    AppStore store, ArticleStore articles) : BackgroundService
{
    private const int MaxInstances = 4;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly RateLimiter _enrollLimit = new(5, TimeSpan.FromMinutes(10));
    private readonly RateLimiter _verifyLimit = new(4, TimeSpan.FromMinutes(1));
    private readonly RateLimiter _removalLimit = new(5, TimeSpan.FromMinutes(10));
    private readonly RateLimiter _registerLimit = new(3, TimeSpan.FromMinutes(10));
    private readonly RateLimiter _storeLimit = new(20, TimeSpan.FromMinutes(1));
    private readonly RateLimiter _catalogLimit = new(10, TimeSpan.FromMinutes(1));

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var first = true;
        var active = new List<Task>();
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = NamedPipeServerStreamAcl.Create(IpcProtocol.PipeName, PipeDirection.InOut, MaxInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None),
                    4096, 4096, CreateSecurity());
                first = false;
            }
            catch (IOException e)
            {
                // All instances busy (or, on the first instance, someone else owns the name): wait and retry.
                log.LogWarning("Pipe instance unavailable: {Message}", e.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                continue;
            }
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                break;
            }
            active.RemoveAll(t => t.IsCompleted);
            active.Add(HandleAsync(pipe, ct));
        }
        await Task.WhenAll(active).ConfigureAwait(false);
    }

    internal static PipeSecurity CreateSecurity()
    {
        var sec = new PipeSecurity();
        sec.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return sec;
    }

    private async Task HandleAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        await using var _ = pipe.ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        try
        {
            var frame = await IpcProtocol.ReadFrameAsync(pipe, IpcProtocol.MaxRequestBytes, timeout.Token).ConfigureAwait(false);
            IpcProtocol.Response response;
            try
            {
                var request = IpcProtocol.ParseRequest(frame);
                response = await DispatchAsync(request, timeout.Token).ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                response = new IpcProtocol.Response("0", false, IpcProtocol.Errors.BadRequest, null, null);
            }
            await IpcProtocol.WriteFrameAsync(pipe, IpcProtocol.SerializeResponse(response), IpcProtocol.MaxResponseBytes, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or EndOfStreamException)
        {
            log.LogDebug("IPC connection ended: {Type}", e.GetType().Name);
        }
        catch (Exception e)
        {
            log.LogError(e, "IPC request failed");
        }
    }

    private async Task<IpcProtocol.Response> DispatchAsync(IpcProtocol.Request req, CancellationToken ct)
    {
        switch (req.Command)
        {
            case IpcProtocol.Commands.Status:
                IpcProtocol.RejectUnknownArgs(req.Args);
                return Ok(req, Snapshot(engine.Snapshot));

            case IpcProtocol.Commands.Enroll:
                {
                    IpcProtocol.RejectUnknownArgs(req.Args, "code", "deviceName");
                    var code = IpcProtocol.OptionalString(req.Args, "code", 80, CodePattern())?.Trim()
                        ?? throw new InvalidDataException("code is required");
                    var name = IpcProtocol.OptionalString(req.Args, "deviceName", 60, IpcProtocol.DeviceNamePattern())?.Trim() ?? string.Empty;
                    if (!FilterPhoneApiClient.IsPlausibleCode(code))
                    {
                        return Error(req, IpcProtocol.Errors.InvalidCode, null);
                    }
                    if (!_enrollLimit.Allow())
                    {
                        return Error(req, IpcProtocol.Errors.RateLimited, null);
                    }
                    try
                    {
                        await engine.EnrollAsync(code, name, ct).ConfigureAwait(false);
                        return Ok(req, Snapshot(engine.Snapshot));
                    }
                    catch (EnrollmentException e)
                    {
                        log.LogWarning("Enrolment refused: {Code}", e.Code);
                        return Error(req, e.Code, e.ServerMessage);
                    }
                }

            case IpcProtocol.Commands.Verify:
                IpcProtocol.RejectUnknownArgs(req.Args);
                if (!_verifyLimit.Allow())
                {
                    return Error(req, IpcProtocol.Errors.RateLimited, null);
                }
                return Ok(req, Snapshot(await engine.VerifyNowAsync(ct).ConfigureAwait(false)));

            case IpcProtocol.Commands.Diagnostics:
                IpcProtocol.RejectUnknownArgs(req.Args);
                return Ok(req, new JsonObject { ["report"] = engine.Diagnostics() });

            case IpcProtocol.Commands.Catalog:
                IpcProtocol.RejectUnknownArgs(req.Args);
                if (!_catalogLimit.Allow())
                {
                    return Error(req, IpcProtocol.Errors.RateLimited, null);
                }
                try
                {
                    return Ok(req, JsonSerializer.SerializeToNode(await engine.CatalogAsync(ct).ConfigureAwait(false), JsonOptions));
                }
                catch (ApiException e)
                {
                    return Error(req, e.IsTransient || e.Kind == ApiErrorKind.Tls ? IpcProtocol.Errors.Network : IpcProtocol.Errors.Server, null);
                }

            case IpcProtocol.Commands.Register:
                {
                    IpcProtocol.RejectUnknownArgs(req.Args, "name", "phone", "email", "level", "options", "webLevel", "desktop", "note", "deviceName");
                    var form = new RegistrationForm(
                        IpcProtocol.OptionalString(req.Args, "name", 80, IpcProtocol.PersonNamePattern())?.Trim() ?? string.Empty,
                        IpcProtocol.OptionalString(req.Args, "phone", 30, PhonePattern())?.Trim() ?? string.Empty,
                        IpcProtocol.OptionalString(req.Args, "email", 200, EmailCharsPattern())?.Trim() ?? string.Empty,
                        IpcProtocol.OptionalInt(req.Args, "level", 1, 3) ?? 0,
                        IpcProtocol.OptionalStringArray(req.Args, "options", 100, OptionIdPattern()),
                        IpcProtocol.OptionalString(req.Args, "note", 1500, IpcProtocol.PersonTextPattern())?.Trim() ?? string.Empty,
                        IpcProtocol.OptionalString(req.Args, "deviceName", 60, IpcProtocol.DeviceNamePattern())?.Trim() ?? string.Empty)
                    {
                        WebLevel = IpcProtocol.OptionalString(req.Args, "webLevel", 20) ?? string.Empty,
                        Desktop = IpcProtocol.OptionalSwitches(req.Args, "desktop", 50, OptionIdPattern()),
                    };
                    if (form.Problem() is { } problem)
                    {
                        return Error(req, IpcProtocol.Errors.BadRequest, problem);
                    }
                    if (!_registerLimit.Allow())
                    {
                        return Error(req, IpcProtocol.Errors.RateLimited, null);
                    }
                    try
                    {
                        await engine.RegisterAsync(form, ct).ConfigureAwait(false);
                        return Ok(req, Snapshot(engine.Snapshot));
                    }
                    catch (EnrollmentException e)
                    {
                        log.LogWarning("Registration refused: {Code}", e.Code);
                        return Error(req, e.Code, e.ServerMessage);
                    }
                }

            case IpcProtocol.Commands.CancelRegistration:
                IpcProtocol.RejectUnknownArgs(req.Args);
                await engine.CancelRegistrationAsync(ct).ConfigureAwait(false);
                return Ok(req, Snapshot(engine.Snapshot));

            case IpcProtocol.Commands.CheckUpdate:
                IpcProtocol.RejectUnknownArgs(req.Args);
                updates.CheckNow();
                return Ok(req, Snapshot(engine.Snapshot));

            case IpcProtocol.Commands.Articles:
                IpcProtocol.RejectUnknownArgs(req.Args);
                return Ok(req, await articles.ReadAsync(ct).ConfigureAwait(false));

            case IpcProtocol.Commands.Store:
                IpcProtocol.RejectUnknownArgs(req.Args);
                return Ok(req, JsonSerializer.SerializeToNode(store.Status(), JsonOptions));

            case IpcProtocol.Commands.StoreInstall:
            case IpcProtocol.Commands.StoreRemove:
                {
                    IpcProtocol.RejectUnknownArgs(req.Args, "id");
                    var id = IpcProtocol.OptionalString(req.Args, "id", 40, OptionIdPattern()) ?? throw new InvalidDataException("id is required");
                    if (!_storeLimit.Allow())
                    {
                        return Error(req, IpcProtocol.Errors.RateLimited, null);
                    }
                    var done = req.Command == IpcProtocol.Commands.StoreInstall ? store.Install(id) : store.Remove(id);
                    return done ? Ok(req, JsonSerializer.SerializeToNode(store.Status(), JsonOptions)) : Error(req, IpcProtocol.Errors.BadRequest, null);
                }

            case IpcProtocol.Commands.AuthorizeRemoval:
                {
                    IpcProtocol.RejectUnknownArgs(req.Args, "code");
                    var code = IpcProtocol.OptionalString(req.Args, "code", 40, RemovalCodePattern()) ?? string.Empty;
                    if (!_removalLimit.Allow())
                    {
                        return Error(req, IpcProtocol.Errors.RateLimited, null);
                    }
                    return await engine.AuthorizeRemovalAsync(code, ct).ConfigureAwait(false) switch
                    {
                        RemovalAuthorization.Authorized => Ok(req, new JsonObject { ["authorized"] = true, ["required"] = true }),
                        RemovalAuthorization.NotRequired => Ok(req, new JsonObject { ["authorized"] = true, ["required"] = false }),
                        _ => Error(req, IpcProtocol.Errors.InvalidCode, null),
                    };
                }

            default:
                return Error(req, IpcProtocol.Errors.UnknownCommand, null);
        }
    }

    private static JsonNode? Snapshot(Core.Status.ProtectionSnapshot s) => JsonSerializer.SerializeToNode(s, JsonOptions);

    private static IpcProtocol.Response Ok(IpcProtocol.Request r, JsonNode? data) => new(r.Id, true, null, null, data);

    private static IpcProtocol.Response Error(IpcProtocol.Request r, string code, string? message) => new(r.Id, false, code, message, null);

    [GeneratedRegex(@"^\s*[A-Za-z0-9_-]{6,80}\s*$")]
    private static partial Regex CodePattern();

    [GeneratedRegex(@"^[A-Za-z0-9 -]{0,40}$")]
    private static partial Regex RemovalCodePattern();

    [GeneratedRegex(@"^[0-9+\- ]{0,30}$")]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"^[^\s<>""']{0,200}$")]
    private static partial Regex EmailCharsPattern();

    [GeneratedRegex(@"^[a-z0-9_]{1,40}$")]
    private static partial Regex OptionIdPattern();

    private sealed class RateLimiter(int limit, TimeSpan window)
    {
        private readonly Queue<DateTimeOffset> _hits = new();

        public bool Allow()
        {
            lock (_hits)
            {
                var now = DateTimeOffset.UtcNow;
                while (_hits.Count > 0 && now - _hits.Peek() > window)
                {
                    _hits.Dequeue();
                }
                if (_hits.Count >= limit)
                {
                    return false;
                }
                _hits.Enqueue(now);
                return true;
            }
        }
    }
}
