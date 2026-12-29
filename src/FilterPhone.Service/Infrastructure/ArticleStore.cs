using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FilterPhone.Core;
using FilterPhone.Core.Api;
using Microsoft.Extensions.Logging;

namespace FilterPhone.Service.Infrastructure;

/// <summary>The articles of the home screen: kept on the disk, so they are there at once and without internet; refreshed twice a day.</summary>
internal sealed class ArticleStore(ILogger<ArticleStore> log) : IDisposable
{
    private static readonly TimeSpan Fresh = TimeSpan.FromHours(12);
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _next = DateTimeOffset.MinValue;

    /// <summary>The server's list, or null when it was never received.</summary>
    public async Task<JsonNode?> ReadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var kept = Kept();
            var now = DateTimeOffset.UtcNow;
            if (now < _next)
            {
                return kept;
            }
            _next = now + Retry;
            try
            {
                using var api = new FilterPhoneApiClient(ProductConfig.Current.ApiBaseUrl);
                var rev = kept?["rev"]?.GetValueKind() == JsonValueKind.String ? kept["rev"]!.GetValue<string>() : string.Empty;
                if (await api.GetArticlesAsync(rev, ct).ConfigureAwait(false) is { } fresh)
                {
                    SecureDirectory.WriteAllBytesAtomic(Paths.ArticlesFile, Encoding.UTF8.GetBytes(fresh));
                    kept = JsonNode.Parse(fresh);
                }
                _next = now + Fresh;
            }
            catch (Exception e) when (e is ApiException or IOException or UnauthorizedAccessException)
            {
                log.LogInformation("The articles could not be refreshed ({Type})", e.GetType().Name);
            }
            return kept;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private static JsonNode? Kept()
    {
        try
        {
            return File.Exists(Paths.ArticlesFile) ? JsonNode.Parse(File.ReadAllBytes(Paths.ArticlesFile)) : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
