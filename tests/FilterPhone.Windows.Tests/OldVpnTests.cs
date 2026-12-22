using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.ServiceProcess;
using FilterPhone.Service;
using FilterPhone.Service.Infrastructure;
using FilterPhone.Service.Legacy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FilterPhone.Windows.Tests;

/// <summary>
/// A PC that ran a version with a VPN must be left with none of it, and never without internet: the network lock of
/// those versions is persistent, and once left a PC permanently offline. On the real Windows filtering platform,
/// service manager and certificate store.
/// </summary>
[Collection("wfp")]
public sealed class OldVpnTests : IDisposable
{
    private readonly string _removalKey = Path.Combine(Paths.Secrets, SecretStore.RemovalKey + ".bin");
    private readonly byte[]? _stateBackup;
    private readonly bool _keyExisted;

    public OldVpnTests()
    {
        Directory.CreateDirectory(Paths.Secrets);
        Directory.CreateDirectory(Paths.Logs);
        _stateBackup = File.Exists(Paths.StateFile) ? File.ReadAllBytes(Paths.StateFile) : null;
        _keyExisted = File.Exists(_removalKey);
        OldVpn.RemoveLock();
    }

    public void Dispose()
    {
        OldVpn.RemoveLock();
        if (_stateBackup is null)
        {
            File.Delete(Paths.StateFile);
        }
        else
        {
            File.WriteAllBytes(Paths.StateFile, _stateBackup);
        }
        if (!_keyExisted)
        {
            File.Delete(_removalKey);
        }
    }

    private static SocketError ConnectToTestNet()
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            return s.ConnectAsync(new IPEndPoint(IPAddress.Parse("192.0.2.10"), 80)).Wait(TimeSpan.FromSeconds(3))
                ? SocketError.Success
                : SocketError.TimedOut;
        }
        catch (AggregateException e) when (e.InnerException is SocketException se)
        {
            return se.SocketErrorCode;
        }
    }

    private static X509Certificate2 AddRoot(string friendlyName)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=FilterPhone Desktop test " + Guid.NewGuid().ToString("N"), rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var self = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var cert = X509CertificateLoader.LoadCertificate(self.Export(X509ContentType.Cert));
        cert.FriendlyName = friendlyName;
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        store.Add(cert);
        return cert;
    }

    private static bool InRoot(X509Certificate2 cert)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        return store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, validOnly: false).Count > 0;
    }

    private static bool TunnelServiceExists() => ServiceController.GetServices().Any(s => s.ServiceName == OldVpn.TunnelService);

    [Fact]
    public void Everything_the_vpn_versions_left_is_removed_and_nothing_else()
    {
        OldNetworkLock.Install(filters: 3);
        Assert.Equal(3, OldVpn.LockFilterCount());
        Assert.Equal(SocketError.AccessDenied, ConnectToTestNet());      // Windows refuses at once: the lock works
        using (var sc = Process.Start(Path.Combine(Paths.System32, "sc.exe"),
            ["create", OldVpn.TunnelService, "binPath=", Path.Combine(Paths.System32, "svchost.exe"), "start=", "demand"]))
        {
            sc.WaitForExit();
            Assert.Equal(0, sc.ExitCode);
        }
        using var ours = AddRoot(OldVpn.CertificateName);
        using var other = AddRoot("Another company's certificate");
        var tunnel = Directory.CreateDirectory(Path.Combine(Paths.DataRoot, "Tunnel"));
        File.WriteAllText(Path.Combine(tunnel.FullName, "FilterPhone.conf.dpapi"), "x");
        var key = Path.Combine(Paths.Secrets, "wg-private-key.bin");
        File.WriteAllText(key, "x");
        try
        {
            OldVpn.Remove(NullLogger.Instance);

            Assert.Equal(0, OldVpn.LockFilterCount());
            Assert.NotEqual(SocketError.AccessDenied, ConnectToTestNet());
            Assert.False(TunnelServiceExists());
            Assert.False(InRoot(ours));
            Assert.True(InRoot(other));
            Assert.False(Directory.Exists(tunnel.FullName));
            Assert.False(File.Exists(key));

            OldVpn.Remove(NullLogger.Instance);      // a PC that has nothing of it: does nothing
        }
        finally
        {
            using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            store.Remove(other);
        }
    }

    /// <summary>Removing FilterPhone needs a code on an activated PC; getting the internet back never does.</summary>
    [Fact]
    public async Task Restoring_internet_is_never_gated_by_the_removal_code()
    {
        using var loggers = LoggerFactory.Create(_ => { });
        // Make this PC look activated and holding its removal key, with no valid authorization: a code is required.
        File.WriteAllText(Paths.StateFile, "{\"Enrolled\":true}");
        if (!_keyExisted)
        {
            File.WriteAllBytes(_removalKey, [1, 2, 3]);
        }
        OldNetworkLock.Install(filters: 1);

        Assert.Equal(Cleanup.RemovalCodeRequired, await Cleanup.RunAsync(loggers, restoreInternetOnly: false));
        Assert.Equal(1, OldVpn.LockFilterCount());

        Assert.Equal(0, await Cleanup.RunAsync(loggers, restoreInternetOnly: true));
        Assert.Equal(0, OldVpn.LockFilterCount());
    }
}
