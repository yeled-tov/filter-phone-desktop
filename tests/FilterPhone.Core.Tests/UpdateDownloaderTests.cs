using System.Net;
using System.Security.Cryptography;
using FilterPhone.Core.Update;

namespace FilterPhone.Core.Tests;

/// <summary>"Update now" in the program: the feed, the download and its check.</summary>
public sealed class UpdateDownloaderTests : IDisposable
{
    private const string Setup = "https://github.com/yeled-tov/filter-phone-desktop/releases/download/v1.0.2/FilterPhone-Desktop-Setup.exe";
    private static readonly byte[] Installer = RandomNumberGenerator.GetBytes(700_000);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "fp-update-" + Guid.NewGuid().ToString("N"));

    private sealed class Server(string feed, byte[] file) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpContent? content = request.RequestUri!.ToString() == ProductConfig.DefaultUpdateManifestUrl ? new StringContent(feed)
                : request.RequestUri.ToString() == Setup ? new ByteArrayContent(file) : null;
            return Task.FromResult(new HttpResponseMessage(content is null ? HttpStatusCode.NotFound : HttpStatusCode.OK) { Content = content });
        }
    }

    private static string Feed(string url = Setup, string? sha = null) =>
        $"{{\"version\":\"1.0.2\",\"url\":\"{url}\",\"sha256\":\"{sha ?? Convert.ToHexStringLower(SHA256.HashData(Installer))}\"}}\n";

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task Downloads_the_published_installer_and_reports_progress()
    {
        using var server = new Server(Feed(), Installer);
        using var updates = new UpdateDownloader(server, new Uri(ProductConfig.DefaultUpdateManifestUrl));
        var manifest = await updates.FindAsync(CancellationToken.None);
        Assert.Equal(new Version(1, 0, 2), manifest!.Version);
        var progress = new Seen();
        await using var file = await updates.DownloadAsync(manifest, _folder, progress, CancellationToken.None);
        Assert.Equal(Installer, await File.ReadAllBytesAsync(file.Name, CancellationToken.None));
        Assert.EndsWith(".exe", file.Name, StringComparison.Ordinal);
        Assert.Equal(1, progress.Values[^1]);
        Assert.True(progress.Values.Count > 2 && progress.Values.SequenceEqual(progress.Values.Order()));
    }

    [Fact]
    public async Task A_file_that_is_not_the_published_one_is_refused_and_deleted()
    {
        using var server = new Server(Feed(sha: new string('a', 64)), Installer);
        using var updates = new UpdateDownloader(server, new Uri(ProductConfig.DefaultUpdateManifestUrl));
        var manifest = await updates.FindAsync(CancellationToken.None);
        await Assert.ThrowsAsync<InvalidDataException>(() => updates.DownloadAsync(manifest!, _folder, null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData("https://example.com/setup.exe")]
    [InlineData("https://github.com/someone-else/filter-phone-desktop/releases/download/v1.0.2/FilterPhone-Desktop-Setup.exe")]
    public async Task A_feed_that_points_elsewhere_offers_nothing(string url)
    {
        using var server = new Server(Feed(url), Installer);
        using var updates = new UpdateDownloader(server, new Uri(ProductConfig.DefaultUpdateManifestUrl));
        Assert.Null(await updates.FindAsync(CancellationToken.None));
    }

    [Fact]
    public void The_installer_asks_nothing_and_opens_the_program_again_in_the_same_session() =>
        Assert.Equal("/SILENT /SUPPRESSMSGBOXES /NORESTART /REOPEN=3", UpdateDownloader.InstallerArguments(3));

    private sealed class Seen : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public void Report(double value) => Values.Add(value);
    }
}
