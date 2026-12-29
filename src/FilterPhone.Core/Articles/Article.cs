using System.Text.Json;
using System.Text.Json.Serialization;

namespace FilterPhone.Core.Articles;

/// <summary>An article of the home screen — the same ones as in the phone app (server: <c>GET /v1/articles</c>).</summary>
public sealed record Article(string Id, string Kind, string Category, string Title, string Subtitle, string Source, int Minutes,
    IReadOnlyList<string> Paragraphs)
{
    [JsonIgnore]
    public bool IsWeekly => Kind == "weekly";
}

/// <summary>The articles, and which of them is today's: the same calculation as in the phone app, so both show the same one.</summary>
public sealed class ArticleLibrary
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public ArticleLibrary(IEnumerable<Article> articles)
    {
        All = [.. articles];
        Daily = [.. All.Where(a => !a.IsWeekly)];
        Weekly = [.. All.Where(a => a.IsWeekly)];
        Categories = [.. All.GroupBy(a => a.Category).OrderByDescending(g => g.Count()).Select(g => g.Key)];
    }

    public static ArticleLibrary Empty { get; } = new([]);

    public IReadOnlyList<Article> All { get; }
    public IReadOnlyList<Article> Daily { get; }
    public IReadOnlyList<Article> Weekly { get; }

    /// <summary>The subjects, the one with the most articles first.</summary>
    public IReadOnlyList<string> Categories { get; }

    /// <summary>Reads the server's list (or the kept copy); empty when it is not one.</summary>
    public static ArticleLibrary Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("articles", out var a)
                ? a.Deserialize<List<Article>>(Options) : null;
            return list is null ? Empty
                : new ArticleLibrary(list.Where(x => x is { Id.Length: > 0, Title.Length: > 0, Category: not null, Paragraphs.Count: > 0 }));
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    public Article? DailyFor(DateOnly day) => At(Daily, day.DayOfYear - 1);

    /// <summary>A new one every Sunday.</summary>
    public Article? WeeklyFor(DateOnly day) => At(Weekly, (day.DayNumber - new DateOnly(1970, 1, 4).DayNumber) / 7);

    /// <summary>"More to read today": the ones after today's.</summary>
    public IReadOnlyList<Article> MoreFor(DateOnly day, int count) =>
        Daily.Count <= count ? [] : [.. Enumerable.Range(day.DayOfYear, count).Select(i => Daily[i % Daily.Count])];

    private static Article? At(IReadOnlyList<Article> list, int i) => list.Count == 0 ? null : list[i % list.Count];
}
