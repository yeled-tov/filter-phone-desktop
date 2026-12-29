using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using FilterPhone.Core.Ipc;
using FilterPhone.Core.Store;

namespace FilterPhone.App;

public sealed record StoreGroup(string Title, IReadOnlyList<StoreItem> Items);

/// <summary>A card of the store: what the program is, how it is on this PC, and the button that fits.</summary>
public sealed class StoreItem : INotifyPropertyChanged
{
    private readonly StoreApp _app;
    private StoreItemStatus _status;

    internal StoreItem(StoreApp app, StoreItemStatus status, Func<string, string, Task> ask, Action<StoreApp> open)
    {
        _app = app;
        _status = status;
        var (color, icon) = Texts.StoreLook(app.Id);
        Tint = new SolidColorBrush(color);
        Tint.Freeze();
        Icon = (Geometry)Application.Current.Resources[icon];
        InstallCommand = new RelayCommand(() => ask(IpcProtocol.Commands.StoreInstall, app.Id));
        RemoveCommand = new RelayCommand(() => ask(IpcProtocol.Commands.StoreRemove, app.Id));
        OpenCommand = new RelayCommand(() => { open(app); return Task.CompletedTask; });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => _app.Id;
    public string Title => _app.Title;
    public string About => _app.About;
    public string Note => _status.State == StoreState.Available ? _app.Note : string.Empty;
    public bool HasNote => Note.Length > 0;
    public SolidColorBrush Tint { get; }
    public Geometry Icon { get; }

    public RelayCommand InstallCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand OpenCommand { get; }

    public bool CanInstall => _status.State is StoreState.Available or StoreState.UpdateAvailable;
    public string InstallText => _status.State == StoreState.UpdateAvailable ? "עדכון" : "התקנה";
    public string InstallName => $"{InstallText} של {Title}";
    public bool CanOpen => _status.State is StoreState.Installed or StoreState.UpdateAvailable;
    public string OpenName => $"פתיחה של {Title}";
    public bool CanRemove => _app.Address is not null && _status.State == StoreState.Installed;
    public string RemoveName => $"הסרה של {Title}";
    public bool IsBusy => _status.State is StoreState.Waiting or StoreState.Downloading or StoreState.Installing;
    public bool IsEndless => _status.State != StoreState.Downloading || _status.Progress <= 0;
    public double Progress => _status.Progress;
    public string State => Texts.StoreLine(_status);
    public bool HasState => State.Length > 0;
    public Brush StateColor => (Brush)Application.Current.Resources[_status.Problem is not null ? "Bad" : _status.State == StoreState.Installed ? "Ok" : "Muted"];

    internal void Update(StoreItemStatus status)
    {
        if (status == _status)
        {
            return;
        }
        _status = status;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}

/// <summary>FilterPhone's own store, in place of the Microsoft Store that is blocked. The service does the installing.</summary>
public sealed class StoreViewModel : INotifyPropertyChanged
{
    private readonly Func<string, JsonObject?, TimeSpan, Task<ServiceReply>> _send;
    private readonly Action<StoreApp> _open;
    private StoreStatus? _status;
    private bool _following;

    public StoreViewModel()
        : this((command, args, timeout) => ServiceClient.SendAsync(command, args, timeout), Launch)
    {
    }

    internal StoreViewModel(Func<string, JsonObject?, TimeSpan, Task<ServiceReply>> send, Action<StoreApp> open)
    {
        _send = send;
        _open = open;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsOn => _status is { On: true, Items.Count: > 0 };
    public IReadOnlyList<StoreGroup> Groups { get; private set; } = [];
    public string Problem { get; private set; } = string.Empty;
    public bool HasProblem => Problem.Length > 0;

    public Task RefreshAsync() => AskAsync(IpcProtocol.Commands.Store, null);

    internal void Apply(StoreStatus status)
    {
        var known = Groups.SelectMany(g => g.Items).ToDictionary(i => i.Id);
        var changed = _status is null || status.On != _status.On || !status.Items.Select(i => i.Id).SequenceEqual(_status.Items.Select(i => i.Id));
        _status = status;
        if (changed)
        {
            Groups = [.. status.Items.Select(i => (Item: i, App: StoreCatalog.Find(i.Id))).Where(x => x.App is not null).GroupBy(x => x.App!.Group)
                .Select(g => new StoreGroup(Texts.StoreGroup(g.Key), [.. g.Select(x => new StoreItem(x.App!, x.Item,
                    (command, id) => AskAsync(command, new JsonObject { ["id"] = id }), Open))]))];
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            return;
        }
        foreach (var item in status.Items)
        {
            known.GetValueOrDefault(item.Id)?.Update(item);
        }
    }

    private async Task AskAsync(string command, JsonObject? args)
    {
        var problem = string.Empty;
        try
        {
            var r = await _send(command, args, TimeSpan.FromSeconds(20));
            if (r is { Ok: true, Data: not null } && ServiceClient.Parse<StoreStatus>(r.Data) is { } status)
            {
                Apply(status);
                _ = FollowAsync();
            }
            else if (command != IpcProtocol.Commands.Store)
            {
                problem = "הפעולה לא הצליחה. נסו שוב בעוד רגע.";
            }
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException or JsonException)
        {
            problem = command == IpcProtocol.Commands.Store ? string.Empty : Texts.ServiceDown;
        }
        Say(problem);
    }

    /// <summary>While something is being installed: the progress, every second.</summary>
    private async Task FollowAsync()
    {
        if (_following)
        {
            return;
        }
        _following = true;
        try
        {
            while (Groups.Any(g => g.Items.Any(i => i.IsBusy)))
            {
                await Task.Delay(1000);
                await AskAsync(IpcProtocol.Commands.Store, null);
            }
        }
        finally
        {
            _following = false;
        }
    }

    private void Open(StoreApp app)
    {
        try
        {
            _open(app);
            Say(string.Empty);
        }
        catch (Exception e) when (e is Win32Exception or FileNotFoundException)
        {
            Say($"לא הצלחנו לפתוח את {app.Title} מכאן. אפשר לפתוח אותה מתפריט ההתחלה של Windows.");
        }
    }

    private void Say(string problem)
    {
        Problem = problem;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Problem)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasProblem)));
    }

    /// <summary>A site opens in a window of its own; a program through its shortcut in the Start menu.</summary>
    private static void Launch(StoreApp app)
    {
        var start = app.Address is { } address
            ? new ProcessStartInfo("chrome.exe", "--app=" + address.AbsoluteUri)
            : new ProcessStartInfo(Shortcut(app.Program!) ?? throw new FileNotFoundException());
        start.UseShellExecute = true;
        using var p = Process.Start(start);
    }

    private static string? Shortcut(ProgramSource program)
    {
        var all = new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs }.Select(Environment.GetFolderPath)
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            .ToLookup(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase);
        return program.Shortcuts.Select(s => all[s].FirstOrDefault()).FirstOrDefault(f => f is not null);
    }
}
