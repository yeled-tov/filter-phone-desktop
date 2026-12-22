using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.ServiceProcess;
using FilterPhone.Service.Infrastructure;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service.Legacy;

/// <summary>
/// Versions up to 0.9 filtered through a VPN: a persistent network lock (Windows Filtering Platform), a WireGuard tunnel
/// service and a filtering certificate. This version has none of that, and removes what they left on the PC. Everything
/// is recognised by itself (fixed keys, names), so it also works when the state file was lost; nothing else is touched.
/// (The WireGuard program itself is removed by the installer, which installed it.)
/// </summary>
internal static unsafe partial class OldVpn
{
    public const string TunnelService = "WireGuardTunnel$FilterPhone";
    public const string CertificateName = "FilterPhone filtering CA (added by FilterPhone Desktop)";
    internal static readonly Guid ProviderKey = new("f1e7c3a0-6f2b-4d8e-9a4b-2c5d7e8f9a01");
    internal static readonly Guid SubLayerKey = new("f1e7c3a0-6f2b-4d8e-9a4b-2c5d7e8f9a02");
    private const int MaxFilters = 64;
    private const uint RpcAuthnWinNt = 10;
    private static readonly string[] OldSecrets = ["wg-private-key", "vpn-settings", "filtering-ca"];
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(45);

    private static string TunnelFolder => Path.Combine(Paths.DataRoot, "Tunnel");

    /// <summary>Removes everything the VPN versions left. The network lock goes first, so the PC is never offline.</summary>
    public static void Remove(ILogger log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (LockFilterCount() > 0)
        {
            RemoveLock();
            log.LogInformation("The old network lock was removed");
        }
        if (RemoveTunnelService())
        {
            log.LogInformation("The old VPN tunnel was removed");
        }
        if (RemoveCertificates() > 0)
        {
            log.LogInformation("The old filtering certificate was removed");
        }
        foreach (var name in OldSecrets)
        {
            SecretStore.Delete(name);
        }
        if (Directory.Exists(TunnelFolder))
        {
            Directory.Delete(TunnelFolder, recursive: true);
        }
    }

    // ------------------------------------------------------------------ network lock

    internal static Guid FilterKey(int index)
    {
        var bytes = new Guid("f1e7c3a0-6f2b-4d8e-9a4b-2c5d7e8f9b00").ToByteArray();
        bytes[15] = (byte)index;
        return new Guid(bytes);
    }

    /// <summary>
    /// Removes the old network lock and verifies it is gone. Each object is deleted independently, so one stuck object
    /// cannot keep the rest in place. Safe to call when nothing is installed.
    /// </summary>
    public static void RemoveLock()
    {
        WithEngine(engine =>
        {
            for (var i = 0; i < MaxFilters; i++)
            {
                var key = FilterKey(i);
                _ = FwpmFilterDeleteByKey0(engine, &key);
            }
            var sub = SubLayerKey;
            _ = FwpmSubLayerDeleteByKey0(engine, &sub);
            var provider = ProviderKey;
            _ = FwpmProviderDeleteByKey0(engine, &provider);
            return 0;
        });
        var left = LockFilterCount();
        if (left != 0)
        {
            throw new InvalidOperationException($"The old network lock still has {left} filter(s) after removal.");
        }
    }

    public static int LockFilterCount() => WithEngine(engine =>
    {
        var count = 0;
        for (var i = 0; i < MaxFilters; i++)
        {
            var key = FilterKey(i);
            void* filter = null;
            if (FwpmFilterGetByKey0(engine, &key, &filter) == 0)
            {
                count++;
                FwpmFreeMemory0(&filter);
            }
        }
        return count;
    });

    private static int WithEngine(Func<IntPtr, int> use)
    {
        var error = FwpmEngineOpen0(null, RpcAuthnWinNt, null, null, out var engine);
        if (error != 0)
        {
            throw new InvalidOperationException($"The Windows Filtering Platform could not be opened (0x{error:x8}).");
        }
        try
        {
            return use(engine);
        }
        finally
        {
            _ = FwpmEngineClose0(engine);
        }
    }

    // ------------------------------------------------------------------ tunnel and certificate

    private static bool RemoveTunnelService()
    {
        using var sc = new ServiceController(TunnelService);
        try
        {
            if (sc.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending))
            {
                sc.Stop();
            }
            sc.WaitForStatus(ServiceControllerStatus.Stopped, StopTimeout);
        }
        catch (InvalidOperationException e) when (e.InnerException is System.ComponentModel.Win32Exception { NativeErrorCode: 1060 })
        {
            return false;       // there is no such service
        }
        var r = ProcessRunner.RunAsync(Path.Combine(Paths.System32, "sc.exe"), ["delete", TunnelService], StopTimeout,
            CancellationToken.None).GetAwaiter().GetResult();
        return r.ExitCode == 0 ? true : throw new InvalidOperationException($"The old tunnel service could not be deleted ({r.ExitCode}).");
    }

    private static int RemoveCertificates()
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        var removed = 0;
        foreach (var c in store.Certificates)
        {
            if (c.FriendlyName == CertificateName)
            {
                store.Remove(c);
                removed++;
            }
            c.Dispose();
        }
        return removed;
    }

    private const string Dll = "fwpuclnt.dll";

    [LibraryImport(Dll)]
    private static partial uint FwpmEngineOpen0(char* serverName, uint authnService, void* authIdentity, void* session, out IntPtr engine);

    [LibraryImport(Dll)]
    private static partial uint FwpmEngineClose0(IntPtr engine);

    [LibraryImport(Dll)]
    private static partial uint FwpmProviderDeleteByKey0(IntPtr engine, Guid* key);

    [LibraryImport(Dll)]
    private static partial uint FwpmSubLayerDeleteByKey0(IntPtr engine, Guid* key);

    [LibraryImport(Dll)]
    private static partial uint FwpmFilterDeleteByKey0(IntPtr engine, Guid* key);

    [LibraryImport(Dll)]
    private static partial uint FwpmFilterGetByKey0(IntPtr engine, Guid* key, void** filter);

    [LibraryImport(Dll)]
    private static partial void FwpmFreeMemory0(void** p);
}
