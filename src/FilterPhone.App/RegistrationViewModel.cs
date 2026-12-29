using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using FilterPhone.Core.Api;
using FilterPhone.Core.Ipc;
using FilterPhone.Core.Status;

namespace FilterPhone.App;

/// <summary>Base for small bindable items.</summary>
public abstract class Bindable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        Changed(name);
        return true;
    }
}

public sealed class LevelItem(CatalogLevel level) : Bindable
{
    private bool _selected;

    public int Level { get; } = level.Level;
    public string Title { get; } = $"רמה {level.Level} · {level.Name}";
    public string Name { get; } = level.Name;
    public string Summary { get; } = level.Summary;
    public string Description { get; } = level.Description;
    public bool HasDescription => Description.Length > 0;

    public bool IsSelected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }
}

/// <summary>One answer of a "pick one" question: a browsing level, or how videos play.</summary>
public sealed class ChoiceItem(CatalogChoice choice) : Bindable
{
    private bool _selected;

    public string Id { get; } = choice.Id;
    public string Title { get; } = choice.Title;
    public string Summary { get; } = choice.Summary;
    public string Description { get; } = choice.Description;
    public bool HasSummary => Summary.Length > 0;

    public bool IsSelected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }
}

/// <summary>A switch of the computer (ad blocking, downloads, the Microsoft Store…).</summary>
public sealed class SettingItem(CatalogSetting setting, bool on) : Bindable
{
    private bool _on = on;

    public string Id { get; } = setting.Id;
    public string Title { get; } = setting.Title;
    public string Description { get; } = setting.Description;
    public bool Default { get; } = setting.Default;

    public bool IsOn
    {
        get => _on;
        set => Set(ref _on, value);
    }
}

public sealed class OptionItem(CatalogOption option) : Bindable
{
    private bool _selected;

    public string Id { get; } = option.Id;
    public string Category { get; } = option.Category;
    public string Title { get; } = option.Title;
    public string Description { get; } = option.Description;
    public string Warning { get; } = option.Warning.Length > 0 ? "⚠ " + option.Warning : string.Empty;
    public bool Popular { get; } = option.Popular;
    public bool HasDescription => Description.Length > 0;
    public bool HasWarning => Warning.Length > 0;

    /// <summary>Raised when the selection changes (the same item is shown both as a chip and in its category).</summary>
    public event EventHandler? SelectionChanged;

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value))
            {
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}

public sealed class CategoryItem : Bindable
{
    private bool _expanded;

    public CategoryItem(CatalogCategory category, IReadOnlyList<OptionItem> options)
    {
        Title = category.Title;
        Description = category.Description;
        Options = options;
        foreach (var o in options)
        {
            o.SelectionChanged += (_, _) => Changed(nameof(CountText));
        }
    }

    public string Title { get; }
    public string Description { get; }
    public IReadOnlyList<OptionItem> Options { get; }

    public string CountText
    {
        get
        {
            var n = Options.Count(o => o.IsSelected);
            return n > 0 ? $"{n} נבחרו מתוך {Options.Count}" : Options.Count == 1 ? "אפשרות אחת" : $"{Options.Count} אפשרויות";
        }
    }

    public bool IsExpanded
    {
        get => _expanded;
        set => Set(ref _expanded, value);
    }
}

public sealed class StepItem(string title) : Bindable
{
    private bool _reached;
    private bool _current;

    public string Title { get; } = title;

    public bool IsReached
    {
        get => _reached;
        set => Set(ref _reached, value);
    }

    public bool IsCurrent
    {
        get => _current;
        set => Set(ref _current, value);
    }
}

/// <summary>Sends one command to the protection service (replaced in tests and previews).</summary>
public delegate Task<ServiceReply> ServiceSender(string command, JsonObject? args, TimeSpan timeout);

/// <summary>
/// The registration form of a computer: details → pictures and videos → which sites Chrome opens → what else to
/// block → summary and send. Everything offered comes from the server's list for computers, and works in Chrome or in
/// Windows. The request goes to the administrator; nothing on this PC changes until it is approved.
/// </summary>
public sealed class RegistrationViewModel : Bindable
{
    private const int DetailsStep = 0, LevelStep = 1, WebStep = 2, BlocksStep = 3, SummaryStep = 4;

    // Asked as "how do videos play" and not as separate switches.
    private const string VideoOff = "video_off", VideoOpen = "video_open";
    private const string YouTubeOff = "youtube", YouTubeFiltered = "youtube_filtered";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
    private readonly ServiceSender _send;
    private Catalog? _catalog;
    private int _step;
    private string _name = string.Empty;
    private string _phone = string.Empty;
    private string _email = string.Empty;
    private string _deviceName = string.Empty;
    private string _note = string.Empty;
    private string _error = string.Empty;
    private bool _busy;
    private bool _loading;
    private bool _catalogFailed;
    private int _prefillLevel = 1;
    private HashSet<string> _prefillOptions = [];
    private string _prefillWeb = string.Empty;
    private IReadOnlyDictionary<string, bool> _prefillDesktop = new Dictionary<string, bool>();

    public RegistrationViewModel(ServiceSender? send = null)
    {
        _send = send ?? ((c, a, t) => ServiceClient.SendAsync(c, a, t));
        NextCommand = new RelayCommand(NextAsync, () => !Busy && CatalogReady);
        BackCommand = new RelayCommand(() => { Back(); return Task.CompletedTask; }, () => !Busy);
        RetryCommand = new RelayCommand(LoadCatalogAsync, () => !Loading);
        EditDetailsCommand = new RelayCommand(() => { Step = DetailsStep; return Task.CompletedTask; });
        EditLevelCommand = new RelayCommand(() => { Step = LevelStep; return Task.CompletedTask; });
        EditWebCommand = new RelayCommand(() => { Step = WebStep; return Task.CompletedTask; });
        EditBlocksCommand = new RelayCommand(() => { Step = BlocksStep; return Task.CompletedTask; });
        Refresh();
    }

    /// <summary>Raised with the service's new snapshot when the request was sent.</summary>
    public event EventHandler<ProtectionSnapshot?>? Submitted;

    /// <summary>Raised when "back" is pressed on the first step.</summary>
    public event EventHandler? Left;

    public RelayCommand NextCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand RetryCommand { get; }
    public RelayCommand EditDetailsCommand { get; }
    public RelayCommand EditLevelCommand { get; }
    public RelayCommand EditWebCommand { get; }
    public RelayCommand EditBlocksCommand { get; }

    public ObservableCollection<StepItem> Steps { get; } =
        [new("פרטים"), new("תמונות"), new("אתרים"), new("חסימות"), new("שליחה")];
    public ObservableCollection<LevelItem> Levels { get; } = [];
    public ObservableCollection<ChoiceItem> Video { get; } = [];

    public ObservableCollection<ChoiceItem> YouTube { get; } = [];
    public ObservableCollection<ChoiceItem> WebLevels { get; } = [];
    public ObservableCollection<SettingItem> ChromeSettings { get; } = [];
    public ObservableCollection<SettingItem> WindowsSettings { get; } = [];
    public ObservableCollection<OptionItem> Popular { get; } = [];
    public ObservableCollection<CategoryItem> Categories { get; } = [];
    public ObservableCollection<string> SelectedTitles { get; } = [];

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Phone { get => _phone; set => Set(ref _phone, value); }
    public string Email { get => _email; set => Set(ref _email, value); }
    public string DeviceName { get => _deviceName; set => Set(ref _deviceName, value); }
    public string Note { get => _note; set => Set(ref _note, value); }

    public int Step
    {
        get => _step;
        set
        {
            if (Set(ref _step, Math.Clamp(value, 0, Steps.Count - 1)))
            {
                Error = string.Empty;
                Refresh();
            }
        }
    }

    public bool IsDetails => Step == DetailsStep;
    public bool IsLevel => Step == LevelStep && CatalogReady;
    public bool IsWeb => Step == WebStep && CatalogReady;
    public bool IsBlocks => Step == BlocksStep && CatalogReady;
    public bool IsSummary => Step == SummaryStep && CatalogReady;
    public bool ShowCatalogWait => Step > DetailsStep && !CatalogReady;
    public bool HasVideo => Video.Count > 0;
    public bool HasYouTube => YouTube.Count > 0;
    public bool HasWeb => WebLevels.Count > 0;
    public bool HasChromeSettings => ChromeSettings.Count > 0;
    public bool HasWindowsSettings => WindowsSettings.Count > 0;
    public bool ShowPrevious => Step > 0;
    public string NextLabel => Step == Steps.Count - 1 ? "שליחת הבקשה" : "המשך";

    public bool CatalogReady => _catalog is not null;

    public bool Loading
    {
        get => _loading;
        private set { _loading = value; Changed(); Changed(nameof(CatalogWaitText)); RetryCommand.Raise(); }
    }

    public bool CatalogFailed
    {
        get => _catalogFailed;
        private set { _catalogFailed = value; Changed(); Changed(nameof(CatalogWaitText)); }
    }

    public string CatalogWaitText => CatalogFailed
        ? "לא ניתן היה לטעון את אפשרויות הסינון מהשרת. בדקו את החיבור לאינטרנט ונסו שוב."
        : "טוען את אפשרויות הסינון…";

    public bool Busy
    {
        get => _busy;
        private set { _busy = value; Changed(); NextCommand.Raise(); BackCommand.Raise(); }
    }

    public string Error
    {
        get => _error;
        private set { _error = value; Changed(); Changed(nameof(HasError)); }
    }

    public bool HasError => Error.Length > 0;

    public LevelItem? SelectedLevel => Levels.FirstOrDefault(l => l.IsSelected);
    public string LevelSummary => SelectedLevel is { } l ? $"{l.Title} — {l.Summary}" : "—";
    public string VideoSummary => Video.FirstOrDefault(v => v.IsSelected) is { } v ? "סרטונים: " + v.Title : string.Empty;
    public string YouTubeSummary => YouTube.FirstOrDefault(v => v.IsSelected) is { } y ? "יוטיוב: " + y.Title : string.Empty;
    public string WebSummary => WebLevels.FirstOrDefault(w => w.IsSelected) is { } w ? w.Title + (w.HasSummary ? " — " + w.Summary : "") : "—";
    public bool HasNoBlocks => SelectedTitles.Count == 0;
    public bool HasEmail => Email.Trim().Length > 0;
    public bool HasNote => Note.Trim().Length > 0;
    public string DeviceNameShown => DeviceName.Trim().Length > 0 ? DeviceName.Trim() : "מחשב Windows";

    /// <summary>Fills the form again (after a refused request, "send a new request").</summary>
    public void Prefill(RegistrationInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        Name = info.Name;
        Phone = info.Phone;
        Email = info.Email;
        Note = info.Note;
        _prefillLevel = info.Level;
        _prefillOptions = [.. info.Options];
        _prefillWeb = info.WebLevel;
        _prefillDesktop = info.Desktop;
        if (_catalog is { } catalog)
        {
            _catalog = null;        // the answers of the earlier request replace what is marked now
            Apply(catalog);
        }
        Step = DetailsStep;
    }

    public async Task LoadCatalogAsync()
    {
        if (Loading)
        {
            return;
        }
        Loading = true;
        CatalogFailed = false;
        try
        {
            var r = await _send(IpcProtocol.Commands.Catalog, null, TimeSpan.FromSeconds(30));
            var catalog = r.Ok && r.Data is not null ? r.Data.Deserialize<Catalog>(Options) : null;
            if (catalog is null || catalog.Levels.Count == 0)
            {
                CatalogFailed = true;
                return;
            }
            Apply(catalog);
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException
                                      or JsonException or TimeoutException)
        {
            CatalogFailed = true;
        }
        finally
        {
            Loading = false;
        }
    }

    /// <summary>Shows a catalog (also used directly by previews and tests).</summary>
    public void Apply(Catalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        // A list that arrives again keeps what the customer already marked.
        var again = _catalog is not null;
        var selectedLevel = again && SelectedLevel is { } level ? level.Level : _prefillLevel;
        var selected = again ? SelectedOptions().ToHashSet(StringComparer.Ordinal) : _prefillOptions;
        var web = again ? SelectedWeb : _prefillWeb;
        var desktop = again ? DesktopChoices() : _prefillDesktop;
        var video = selected.Contains(VideoOff) ? "block" : desktop.GetValueOrDefault(VideoOpen) ? "allow" : "filter";
        var youtube = YouTubeOf(selected);
        _catalog = catalog;

        Levels.Clear();
        foreach (var l in catalog.Levels.OrderBy(l => l.Level))
        {
            var item = new LevelItem(l) { IsSelected = l.Level == selectedLevel };
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(LevelItem.IsSelected))
                {
                    Changed(nameof(SelectedLevel));
                    Changed(nameof(LevelSummary));
                }
            };
            Levels.Add(item);
        }
        if (SelectedLevel is null && Levels.Count > 0)
        {
            Levels[0].IsSelected = true;
        }

        Fill(Video, catalog.Video, video, nameof(VideoSummary));
        Fill(YouTube, catalog.YouTube, youtube, nameof(YouTubeSummary));
        Fill(WebLevels, catalog.WebLevels, web, nameof(WebSummary));
        ChromeSettings.Clear();
        WindowsSettings.Clear();
        foreach (var s in catalog.Settings.Where(s => s.Id != VideoOpen || !HasVideo))
        {
            var item = new SettingItem(s, desktop.TryGetValue(s.Id, out var on) ? on : s.Default);
            item.PropertyChanged += (_, _) => UpdateSelectedTitles();
            (s.Group == "windows" ? WindowsSettings : ChromeSettings).Add(item);
        }

        var options = catalog.ForPc.Where(o => !IsQuestion(o.Id)).Select(o => new OptionItem(o) { IsSelected = selected.Contains(o.Id) }).ToList();
        foreach (var o in options)
        {
            o.SelectionChanged += (_, _) => UpdateSelectedTitles();
        }
        Popular.Clear();
        foreach (var o in options.Where(o => o.Popular))
        {
            Popular.Add(o);
        }
        Categories.Clear();
        foreach (var c in catalog.Categories)
        {
            var inCategory = options.Where(o => o.Category == c.Id).ToList();
            if (inCategory.Count > 0)
            {
                Categories.Add(new CategoryItem(c, inCategory) { IsExpanded = inCategory.Any(o => o.IsSelected) });
            }
        }
        UpdateSelectedTitles();
        Refresh();
    }

    private void Fill(ObservableCollection<ChoiceItem> items, IReadOnlyList<CatalogChoice> choices, string selected, string summary)
    {
        items.Clear();
        foreach (var c in choices)
        {
            var item = new ChoiceItem(c) { IsSelected = c.Id == selected };
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ChoiceItem.IsSelected))
                {
                    Changed(summary);
                }
            };
            items.Add(item);
        }
        if (items.Count > 0 && items.All(i => !i.IsSelected))
        {
            items[0].IsSelected = true;
        }
    }

    /// <summary>The titles of what a registration asked to block (for the waiting screen).</summary>
    public IReadOnlyList<string> TitlesOf(RegistrationInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var options = _catalog?.Options.ToDictionary(o => o.Id, o => o.Title, StringComparer.Ordinal) ?? [];
        return
        [
            .. info.Options.Where(id => !IsQuestion(id)).Select(id => options.TryGetValue(id, out var t) ? t : id),
            .. (_catalog?.Settings ?? []).Where(s => s.Id != VideoOpen && info.Desktop.GetValueOrDefault(s.Id)).Select(s => s.Title),
        ];
    }

    public string LevelName(int level) => _catalog?.Levels.FirstOrDefault(l => l.Level == level)?.Name ?? level.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>What a registration asked for besides the picture level: the sites and the videos (for the waiting screen).</summary>
    public IReadOnlyList<string> ChoicesOf(RegistrationInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var video = info.Options.Contains(VideoOff) ? "block" : info.Desktop.GetValueOrDefault(VideoOpen) ? "allow" : "filter";
        var list = new List<string>();
        if (_catalog?.WebLevels.FirstOrDefault(w => w.Id == info.WebLevel) is { } web)
        {
            list.Add("אתרים: " + web.Title);
        }
        if (_catalog?.Video.FirstOrDefault(v => v.Id == video) is { } how)
        {
            list.Add("סרטונים: " + how.Title);
        }
        if (_catalog?.YouTube.FirstOrDefault(v => v.Id == YouTubeOf(info.Options)) is { } channels)
        {
            list.Add("יוטיוב: " + channels.Title);
        }
        return list;
    }

    private static string YouTubeOf(IEnumerable<string> options)
    {
        var set = options.ToHashSet(StringComparer.Ordinal);
        return set.Contains(YouTubeOff) ? "block" : set.Contains(YouTubeFiltered) ? "filtered" : "allow";
    }

    /// <summary>Asked as a question of its own, and so not in the list of what to block.</summary>
    private bool IsQuestion(string option) => (HasVideo && option == VideoOff) || (HasYouTube && option is (YouTubeOff or YouTubeFiltered));

    private string SelectedWeb => WebLevels.FirstOrDefault(w => w.IsSelected)?.Id ?? string.Empty;

    private string SelectedVideo => Video.FirstOrDefault(v => v.IsSelected)?.Id ?? "filter";

    private List<string> SelectedOptions()
    {
        var list = Categories.SelectMany(c => c.Options).Where(o => o.IsSelected).Select(o => o.Id).Distinct(StringComparer.Ordinal).ToList();
        if (HasVideo && SelectedVideo == "block")
        {
            list.Add(VideoOff);
        }
        if (HasYouTube && YouTube.FirstOrDefault(v => v.IsSelected)?.Id is "block" or "filtered")
        {
            list.Add(YouTube.First(v => v.IsSelected).Id == "block" ? YouTubeOff : YouTubeFiltered);
        }
        return list;
    }

    /// <summary>The switches that differ from the server's default.</summary>
    private Dictionary<string, bool> DesktopChoices()
    {
        var d = ChromeSettings.Concat(WindowsSettings).Where(s => s.IsOn != s.Default)
            .ToDictionary(s => s.Id, s => s.IsOn, StringComparer.Ordinal);
        if (HasVideo && SelectedVideo == "allow")
        {
            d[VideoOpen] = true;
        }
        return d;
    }

    private RegistrationForm Form() => new(Name.Trim(), Phone.Trim(), Email.Trim(), SelectedLevel?.Level ?? 0,
        SelectedOptions(), Note.Trim(), DeviceName.Trim())
    {
        WebLevel = SelectedWeb,
        Desktop = DesktopChoices(),
    };

    private async Task NextAsync()
    {
        Error = string.Empty;
        if (Step == DetailsStep && Form() is { } details && (details with { Level = 1 }).Problem() is { } problem)
        {
            Error = problem;
            return;
        }
        if (Step == LevelStep && SelectedLevel is null)
        {
            Error = "נא לבחור רמת סינון.";
            return;
        }
        if (Step < SummaryStep)
        {
            Step += Skips(Step + 1) ? 2 : 1;
            return;
        }
        await SubmitAsync();
    }

    private void Back()
    {
        if (Step == DetailsStep)
        {
            Left?.Invoke(this, EventArgs.Empty);
            return;
        }
        Step -= Skips(Step - 1) ? 2 : 1;
    }

    /// <summary>A server without browsing levels: nothing to ask in that step.</summary>
    private bool Skips(int step) => step == WebStep && CatalogReady && !HasWeb;

    private async Task SubmitAsync()
    {
        var form = Form();
        if (form.Problem() is { } problem)
        {
            Error = problem;
            return;
        }
        Busy = true;
        try
        {
            var args = new JsonObject
            {
                ["name"] = form.Name,
                ["phone"] = form.Phone,
                ["email"] = form.Email,
                ["level"] = form.Level,
                ["options"] = new JsonArray([.. form.Options.Select(o => (JsonNode)o)]),
                ["webLevel"] = form.WebLevel,
                ["desktop"] = new JsonObject(form.Desktop.Select(d => KeyValuePair.Create(d.Key, (JsonNode?)JsonValue.Create(d.Value)))),
                ["note"] = form.Note,
                ["deviceName"] = form.DeviceName,
            };
            var r = await _send(IpcProtocol.Commands.Register, args, TimeSpan.FromMinutes(1));
            if (r.Ok)
            {
                Submitted?.Invoke(this, ServiceClient.ParseSnapshot(r.Data));
                return;
            }
            Error = Texts.RegisterError(r.Error, r.Message);
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException
                                      or TimeoutException)
        {
            Error = Texts.ServiceDown;
        }
        finally
        {
            Busy = false;
        }
    }

    private void UpdateSelectedTitles()
    {
        SelectedTitles.Clear();
        foreach (var o in Categories.SelectMany(c => c.Options).Where(o => o.IsSelected))
        {
            SelectedTitles.Add(o.Title);
        }
        foreach (var s in ChromeSettings.Concat(WindowsSettings).Where(s => s.IsOn))
        {
            SelectedTitles.Add(s.Title);
        }
        Changed(nameof(HasNoBlocks));
    }

    private void Refresh()
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            Steps[i].IsReached = i <= Step;
            Steps[i].IsCurrent = i == Step;
        }
        foreach (var p in new[]
                 {
                     nameof(IsDetails), nameof(IsLevel), nameof(IsWeb), nameof(IsBlocks), nameof(IsSummary), nameof(ShowCatalogWait),
                     nameof(ShowPrevious), nameof(NextLabel), nameof(CatalogReady), nameof(LevelSummary), nameof(HasEmail),
                     nameof(HasNote), nameof(DeviceNameShown), nameof(HasVideo), nameof(HasWeb), nameof(HasChromeSettings),
                     nameof(HasWindowsSettings), nameof(VideoSummary), nameof(WebSummary), nameof(HasYouTube), nameof(YouTubeSummary),
                 })
        {
            Changed(p);
        }
        NextCommand.Raise();
    }
}
