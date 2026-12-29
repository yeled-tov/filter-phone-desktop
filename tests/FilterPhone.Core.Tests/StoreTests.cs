using FilterPhone.Core.Articles;
using FilterPhone.Core.Store;

namespace FilterPhone.Core.Tests;

public sealed class StoreTests
{
    [Fact]
    public void Every_entry_is_a_signed_program_of_its_maker_or_a_site()
    {
        Assert.Equal(StoreCatalog.All.Count, StoreCatalog.All.Select(a => a.Id).Distinct().Count());
        foreach (var app in StoreCatalog.All)
        {
            Assert.Matches("^[a-z0-9_]{1,40}$", app.Id);
            Assert.True(app.Title.Length > 0 && app.About.Length > 0, app.Id);
            Assert.True((app.Address is null) != (app.Program is null), app.Id);
            if (app.Address is not null)
            {
                Assert.Equal(Uri.UriSchemeHttps, app.Address.Scheme);
                continue;
            }
            var program = app.Program!;
            Assert.NotEmpty(program.Publishers);
            Assert.NotEmpty(program.InstalledAs);
            Assert.NotEmpty(program.Shortcuts);
            Assert.True((program.Direct is null) != (program.Index is null && program.Latest is null), app.Id);
            Assert.Equal(Uri.UriSchemeHttps, (program.Direct ?? program.Index)!.Scheme);
            Assert.All(program.Arguments.Where(a => a.StartsWith(ProgramSource.Folder, StringComparison.Ordinal)),
                a => Assert.Contains(a[ProgramSource.Folder.Length..], program.Files.Keys));
        }
        Assert.Null(StoreCatalog.Find("../setup"));
        var office = StoreCatalog.Find("office")!.Program!;
        Assert.Equal("Configuration", System.Xml.Linq.XDocument.Parse(office.Files["office.xml"]).Root!.Name.LocalName);
    }

    [Fact]
    public void The_recovery_script_knows_every_site_of_the_store()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(folder!.FullName, "recovery")))
        {
            folder = folder.Parent;
        }
        var script = File.ReadAllText(Path.Combine(folder.FullName, "recovery", "FilterPhone-Clean-Policies.ps1"));
        Assert.All(StoreCatalog.All.Where(a => a.Address is not null), a => Assert.Contains($"'{a.Address!.AbsoluteUri}'", script, StringComparison.Ordinal));
    }

    [Fact]
    public void The_newest_libreoffice_is_read_from_its_list_of_versions()
    {
        const string page = """
            <a href="/libreoffice/">Parent Directory</a>
            <a href="25.8.7/">25.8.7/</a> <a href="26.8.4/">26.8.4/</a> <a href="26.8.10/">26.8.10/</a> <a href="26.2.7/">26.2.7/</a>
            """;
        Assert.Equal(new StoreRelease("26.8.10", new Uri(
            "https://download.documentfoundation.org/libreoffice/stable/26.8.10/win/x86_64/LibreOffice_26.8.10_Win_x86-64.msi")), StoreReleases.LibreOffice(page));
        Assert.Null(StoreReleases.LibreOffice("<html>maintenance</html>"));
    }

    [Theory]
    [InlineData("""{"products":{"reader":[{"displayName":"x64","version":"26.003.22210"}]}}""", true)]
    [InlineData("""{"products":{"reader":[{"version":"26.003.22210/../../evil"}]}}""", false)]
    [InlineData("""{"products":{"reader":[]}}""", false)]
    [InlineData("""{"products":[]}""", false)]
    [InlineData("<html>", false)]
    public void The_newest_reader_is_read_from_adobes_list(string json, bool found) =>
        Assert.Equal(found ? "https://ardownload2.adobe.com/pub/adobe/acrobat/win/AcrobatDC/2600322210/AcroRdrDCx642600322210_MUI.exe" : null,
            StoreReleases.AcrobatReader(json)?.Address.AbsoluteUri);

    [Theory]
    [InlineData("26.8.4", "26.8.3.2", true)]
    [InlineData("26.8.4", "26.8.4.2", false)]
    [InlineData("26.8.10", "26.8.9", true)]
    [InlineData("26.003.22210", "26.001.21000", true)]
    [InlineData("26.8.4", "", false)]
    [InlineData(null, "1.0", false)]
    [InlineData("26.8.4", "unknown", false)]
    public void An_update_is_offered_only_for_a_newer_version(string? latest, string installed, bool newer) =>
        Assert.Equal(newer, StoreReleases.IsNewer(latest, installed));

    [Fact]
    public void The_article_of_the_day_is_the_one_the_phone_shows()
    {
        static Article New(string id, string kind) => new(id, kind, kind == "weekly" ? "ב" : "א", id, "", "", 2, ["טקסט"]);
        var library = new ArticleLibrary([New("w0", "weekly"), New("w1", "weekly"), New("d0", "daily"), New("d1", "daily"), New("d2", "daily"), New("d3", "daily"), New("d4", "daily")]);
        Assert.Equal("d0", library.DailyFor(new DateOnly(2026, 1, 1))!.Id);
        Assert.Equal("d1", library.DailyFor(new DateOnly(2026, 1, 7))!.Id);
        Assert.Equal(["d2", "d3", "d4"], library.MoreFor(new DateOnly(2026, 1, 7), 3).Select(a => a.Id));
        // The week begins on Sunday: 27.12.2026 is one.
        var saturday = library.WeeklyFor(new DateOnly(2026, 12, 26))!.Id;
        var sunday = library.WeeklyFor(new DateOnly(2026, 12, 27))!.Id;
        Assert.NotEqual(saturday, sunday);
        Assert.Equal(sunday, library.WeeklyFor(new DateOnly(2027, 1, 2))!.Id);
        Assert.Equal(["א", "ב"], library.Categories);
    }

    [Fact]
    public void Articles_are_read_from_the_servers_list_and_a_broken_one_is_left_out()
    {
        var library = ArticleLibrary.Parse("""
            {"rev": "1", "articles": [
              {"id": "a", "kind": "daily", "category": "מידות", "title": "כותרת", "subtitle": "משנה", "source": "מקור", "minutes": 3, "paragraphs": ["א", "ב"]},
              {"id": "b", "kind": "daily", "title": "בלי טקסט"}]}
            """);
        Assert.Equal((3, "מקור", 2), (Assert.Single(library.All).Minutes, library.All[0].Source, library.All[0].Paragraphs.Count));
        Assert.Empty(ArticleLibrary.Parse("""{"rev": "1"}""").All);
        Assert.Empty(ArticleLibrary.Parse("<html>").All);
        Assert.Null(ArticleLibrary.Empty.DailyFor(new DateOnly(2026, 1, 1)));
    }
}
