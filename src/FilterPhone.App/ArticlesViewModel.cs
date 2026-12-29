using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using FilterPhone.Core.Articles;
using FilterPhone.Core.Ipc;

namespace FilterPhone.App;

/// <summary>An article as a tile or a row, with whether it was read.</summary>
public sealed class ArticleItem : INotifyPropertyChanged
{
    private bool _isRead;

    internal ArticleItem(Article article, bool isRead, Action<ArticleItem> open)
    {
        Article = article;
        _isRead = isRead;
        OpenCommand = new RelayCommand(() => { open(this); return Task.CompletedTask; });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Article Article { get; }
    public string Title => Article.Title;
    public string Subtitle => Article.Subtitle;
    public string Label => Article.IsWeekly ? "המאמר השבועי" : IsOfToday ? "המאמר היומי" : "מאמר יומי";
    internal bool IsOfToday { get; set; }
    public string Meta => $"{Article.Category} · {Minutes}";
    public string Minutes => Article.Minutes == 1 ? "דקת קריאה" : $"{Article.Minutes} דק׳ קריאה";
    public string Accessible => $"{Title}. {Meta}{(IsRead ? ". נקרא" : string.Empty)}";
    public RelayCommand OpenCommand { get; }

    // The colours of the phone app: a daily one in warm gold, a weekly one in blue.
    public Brush Accent => Article.IsWeekly ? Blue : Gold;
    public Brush Tint => Article.IsWeekly ? BlueTint : GoldTint;
    public Brush MetaColor => Article.IsWeekly ? BlueMeta : GoldMeta;

    private static readonly Brush Gold = Frozen(0xFF, 0x8A, 0x64, 0x00);
    private static readonly Brush GoldTint = Frozen(0x1F, 0x8A, 0x64, 0x00);
    private static readonly Brush GoldMeta = Frozen(0xFF, 0x6B, 0x50, 0x00);
    private static readonly Brush Blue = Frozen(0xFF, 0x0B, 0x78, 0xBD);
    private static readonly Brush BlueTint = Frozen(0x1F, 0x0B, 0x78, 0xBD);
    private static readonly Brush BlueMeta = Frozen(0xFF, 0x2D, 0x58, 0x78);

    private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    public bool IsRead
    {
        get => _isRead;
        internal set
        {
            _isRead = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRead)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Accessible)));
        }
    }
}

/// <summary>A subject to choose above the list of articles.</summary>
public sealed class ArticleCategory(string name, ArticlesViewModel owner) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; } = name;

    public bool IsSelected
    {
        get => owner.Category == Name;
        set
        {
            if (value)
            {
                owner.Category = Name;
            }
        }
    }

    internal void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
}

/// <summary>The articles, as in the phone app: today's, this week's, all of them by subject, and the page that shows one.</summary>
public sealed class ArticlesViewModel : INotifyPropertyChanged
{
    private const string AllCategories = "הכול";
    private static readonly double[] Sizes = [1.0, 1.15, 1.3];

    private readonly string _readFile;
    private readonly Func<string, Task<ServiceReply>> _ask;
    private readonly Action _opened;
    private readonly HashSet<string> _read;
    private Dictionary<string, ArticleItem> _items = [];
    private ArticleLibrary _library = ArticleLibrary.Empty;
    private DateOnly _day;
    private DateTime _nextLoad = DateTime.MinValue;
    private string _category = AllCategories;
    private int _size;

    public ArticlesViewModel(Action opened)
        : this(opened, command => ServiceClient.SendAsync(command, null, TimeSpan.FromSeconds(30)),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FilterPhone", "articles-read.json"))
    {
    }

    internal ArticlesViewModel(Action opened, Func<string, Task<ServiceReply>> ask, string readFile)
    {
        _opened = opened;
        _ask = ask;
        _readFile = readFile;
        _read = Load(readFile);
        CloseCommand = new RelayCommand(() => { Show(null); return Task.CompletedTask; });
        SizeCommand = new RelayCommand(() => { _size = (_size + 1) % Sizes.Length; Changed(); return Task.CompletedTask; });
        ReadCommand = new RelayCommand(() => { ToggleRead(); return Task.CompletedTask; });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RelayCommand CloseCommand { get; }
    public RelayCommand SizeCommand { get; }
    public RelayCommand ReadCommand { get; }

    public bool HasArticles => _library.All.Count > 0;
    public ArticleItem? Daily { get; private set; }
    public ArticleItem? Weekly => ItemOf(_library.WeeklyFor(_day));
    public IReadOnlyList<ArticleItem> More => [.. _library.MoreFor(_day, 3).Select(a => ItemOf(a)!)];
    public IReadOnlyList<ArticleCategory> Categories { get; private set; } = [];
    public IReadOnlyList<ArticleItem> List => [.. _library.All.Where(a => _category == AllCategories || a.Category == _category).Select(a => ItemOf(a)!)];

    public string Category
    {
        get => _category;
        set
        {
            if (_category == value)
            {
                return;
            }
            _category = value;
            foreach (var c in Categories)
            {
                c.Changed();
            }
            Changed();
        }
    }

    public string ReadLine => $"קראתם {_items.Values.Count(i => i.IsRead)} מתוך {_library.All.Count} מאמרים";

    // ---- the page of one article
    public ArticleItem? Open { get; private set; }
    public bool IsReading => Open is not null;
    public bool IsList => Open is null;
    public double BodySize => 16 * Sizes[_size];
    public double LineHeight => BodySize * 1.7;
    public double TitleSize => 25 * Sizes[_size];
    public bool OpenIsRead => Open?.IsRead == true;
    public bool OpenIsUnread => Open?.IsRead == false;

    /// <summary>Asks the service (which keeps them on the disk); called again and again, works only when it is time.</summary>
    public async Task RefreshAsync()
    {
        var now = DateTime.Now;
        if (_day != DateOnly.FromDateTime(now))
        {
            _day = DateOnly.FromDateTime(now);
            ChooseDaily();
            Changed();
        }
        if (now < _nextLoad)
        {
            return;
        }
        _nextLoad = now + TimeSpan.FromMinutes(HasArticles ? 60 : 2);
        try
        {
            var r = await _ask(IpcProtocol.Commands.Articles);
            if (r is { Ok: true, Data: not null })
            {
                Apply(ArticleLibrary.Parse(r.Data.ToJsonString()), _day);
            }
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException or JsonException)
        {
            // The home page is shown without them.
        }
    }

    internal void Apply(ArticleLibrary library, DateOnly day)
    {
        if (library.All.Count == 0)
        {
            return;
        }
        _library = library;
        _day = day;
        _items = library.All.DistinctBy(a => a.Id).ToDictionary(a => a.Id, a => new ArticleItem(a, _read.Contains(a.Id), i => { Show(i); _opened(); }));
        if (_category != AllCategories && !library.Categories.Contains(_category))
        {
            _category = AllCategories;
        }
        Categories = [.. library.Categories.Prepend(AllCategories).Select(c => new ArticleCategory(c, this))];
        ChooseDaily();
        Changed();
    }

    private void ChooseDaily()
    {
        Daily = ItemOf(_library.DailyFor(_day));
        foreach (var item in _items.Values)
        {
            item.IsOfToday = item == Daily;
        }
    }

    internal void Show(ArticleItem? item)
    {
        Open = item;
        Changed();
    }

    private void ToggleRead()
    {
        if (Open is not { } item)
        {
            return;
        }
        item.IsRead = !item.IsRead;
        if (item.IsRead)
        {
            _read.Add(item.Article.Id);
        }
        else
        {
            _read.Remove(item.Article.Id);
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_readFile)!);
            File.WriteAllText(_readFile, JsonSerializer.Serialize(_read));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only the mark is lost, the next time the program opens.
        }
        Changed();
    }

    private ArticleItem? ItemOf(Article? article) => article is null ? null : _items.GetValueOrDefault(article.Id);

    private static HashSet<string> Load(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
