using FilterPhone.Core;
using FilterPhone.Service;
using FilterPhone.Service.Engine;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Ipc;
using FilterPhone.Service.Policy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;

// Command-line modes are for the elevated installer/uninstaller and documented recovery only:
//   --cleanup              remove everything FilterPhone Desktop changed (uninstall)
//   --remove-network-lock  only make browsing possible again: the old VPN versions' network lock, the hold (recovery)
//   --status | --verify | --diagnostics | --enroll   talk to the running service (see Ipc/CliClient.cs)
//   --removal-status | --authorize-removal CODE      the uninstaller's removal-code check (see Ipc/RemovalCli.cs)
//   --install-chrome      download and install Google Chrome if the PC has none (see Policy/ChromeInstaller.cs)
//   --restart-chrome [T]  close and reopen the open Google Chrome (in the user's session; see Policy/ChromeRestart.cs)
//   --version
if (args.Length == 1 && args[0] == "--version")
{
    Console.WriteLine(ProductConfig.Version);
    return 0;
}
if (args.Length == 1 && args[0] is "--cleanup" or "--remove-network-lock")
{
    var restoreInternetOnly = args[0] == "--remove-network-lock";
    // Restoring internet must work even when the secure data dirs are missing or broken (recovery after a
    // half-finished uninstall), so only the full cleanup prepares them, and even that is best-effort.
    if (!restoreInternetOnly)
    {
        try
        {
            SecureDirectory.EnsureAll();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("Secure directories not ready, continuing cleanup: " + e.Message);
        }
    }
    using var loggers = LoggerFactory.Create(b =>
    {
        b.AddSimpleConsole();
        if (!restoreInternetOnly)
        {
            b.AddProvider(new ServiceLog(Paths.Logs));
        }
    });
    return await Cleanup.RunAsync(loggers, restoreInternetOnly).ConfigureAwait(false);
}
if (args.Length == 1 && args[0] == "--install-chrome")
{
    using var loggers = LoggerFactory.Create(b => b.AddSimpleConsole());
    var result = await ChromeInstaller.EnsureAsync(loggers.CreateLogger("ChromeInstaller"), CancellationToken.None).ConfigureAwait(false);
    Console.WriteLine("Google Chrome: " + result);
    return ChromeInstaller.Ok(result) ? 0 : 1;      // a failure is not fatal: the service tries again
}
if (args.Length is 1 or 2 && args[0] == ChromeRestart.Command)
{
    var changed = args.Length == 2 && long.TryParse(args[1], out var ticks) && ticks > 0 && ticks <= DateTime.MaxValue.Ticks
        ? new DateTimeOffset(ticks, TimeSpan.Zero)
        : DateTimeOffset.UtcNow;
    using var self = System.Diagnostics.Process.GetCurrentProcess();
    if (self.SessionId != 0)
    {
        return ChromeRestart.InThisSession(changed) ? 0 : 1;
    }
    using var loggers = LoggerFactory.Create(b => b.AddSimpleConsole());
    ChromeRestart.InUserSessions(changed, tellFirst: false, loggers.CreateLogger("ChromeRestart"));
    return 0;
}
if (args.Length == 1 && args[0] == "--removal-status")
{
    return RemovalCli.Status();
}
if (args.Length == 2 && args[0] == "--authorize-removal")
{
    return await RemovalCli.AuthorizeAsync(args[1]).ConfigureAwait(false);
}
if (args.Length >= 1 && args[0] is "--status" or "--verify" or "--enroll" or "--diagnostics")
{
    return await FilterPhone.Service.Ipc.CliClient.RunAsync(args).ConfigureAwait(false);
}
if (args.Length > 0 || !WindowsServiceHelpers.IsWindowsService())
{
    Console.Error.WriteLine("FilterPhone.Service runs as the 'FilterPhoneService' Windows service.");
    Console.Error.WriteLine("Maintenance: --status | --verify | --diagnostics | --enroll | --install-chrome | --cleanup | --remove-network-lock | --removal-status | --authorize-removal CODE | --version");
    return 2;
}

SecureDirectory.EnsureAll();
var log = new ServiceLog(Paths.Logs);
ServiceLog.Instance = log;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
builder.Services.AddWindowsService(o => o.ServiceName = Paths.ServiceName);
builder.Logging.ClearProviders();
builder.Logging.AddProvider(log);
builder.Services.Configure<HostOptions>(o =>
{
    // A failing background step is logged and retried inside the loop; it never stops the service.
    o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore;
    o.ShutdownTimeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddSingleton<ChromeOnlyEnforcer>();
builder.Services.AddSingleton<FilterPhone.Service.Infrastructure.UpdateStatus>();
builder.Services.AddSingleton<FilterPhone.Service.Update.UpdateManager>();
builder.Services.AddSingleton<ProtectionEngine>();
builder.Services.AddSingleton<FilterPhone.Service.Store.AppStore>();
builder.Services.AddSingleton<ArticleStore>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ProtectionEngine>());
builder.Services.AddHostedService(sp =>
{
    var engine = sp.GetRequiredService<ProtectionEngine>();
    return new BrowserWatchdog(sp.GetRequiredService<ILogger<BrowserWatchdog>>(), () => engine.Enforcing);
});
builder.Services.AddHostedService(sp => sp.GetRequiredService<FilterPhone.Service.Update.UpdateManager>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<FilterPhone.Service.Store.AppStore>());
builder.Services.AddHostedService<PipeServer>();

await builder.Build().RunAsync().ConfigureAwait(false);
return 0;
