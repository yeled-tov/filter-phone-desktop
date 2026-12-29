using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FilterPhone.Core;
using FilterPhone.Core.Ipc;
using FilterPhone.Core.Status;
using FilterPhone.Core.Support;

namespace FilterPhone.App;

public sealed class LayerRow(string name, string state, string detail, Brush color)
{
    public string Name { get; } = name;
    public string State { get; } = state;
    public string Detail { get; } = detail;
    public Brush Color { get; } = color;
    public bool HasDetail => Detail.Length > 0;
    public string Accessible => $"{Name}: {State}. {Detail}";
}

public sealed class RelayCommand(Func<Task> run, Func<bool>? can = null) : ICommand
{
    private bool _running;

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_running && (can?.Invoke() ?? true);

    public async void Execute(object? parameter)
    {
        _running = true;
        Raise();
        try
        {
            await run();
        }
        finally
        {
            _running = false;
            Raise();
        }
    }

    public void Raise() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Which page the window shows.</summary>
public enum AppScreen
{
    Loading,
    Welcome,
    Register,
    Activation,
    Pending,
    Status,
}

/// <summary>The pages of an activated PC.</summary>
public enum HomePage
{
    Home,
    Protection,
    Apps,
    Articles,
    Support,
    About,
}

/// <summary>A page in the bar on the side.</summary>
public sealed class RailItem(HomePage page, string title, string icon, MainViewModel owner) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public HomePage Page { get; } = page;
    public string Title { get; } = title;
    public Geometry Icon { get; } = (Geometry)Application.Current.Resources[icon];

    public bool IsSelected
    {
        get => owner.Page == Page;
        set
        {
            if (value)
            {
                owner.Page = Page;
            }
        }
    }

    public bool IsShown => Page switch
    {
        HomePage.Apps => owner.Store.IsOn,
        HomePage.Articles => owner.Articles.HasArticles,
        _ => true,
    };

    internal void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>A shortcut on the home page.</summary>
public sealed record QuickTile(string Title, string Hint, Geometry Icon, ICommand Command);

public sealed class MainViewModel : INotifyPropertyChanged
{
    // Status colours of the phone app (StatusColors) and its primary blue.
    private static readonly Brush Green = Brush("#1A7F37");
    private static readonly Brush Amber = Brush("#9C6500");
    private static readonly Brush Blue = Brush("#0B78BD");
    private static readonly Brush Red = Brush("#C62828");
    private static readonly Brush Gray = Brush("#5F6B7A");

    private AppScreen _localScreen = AppScreen.Welcome;
    private bool _gotSnapshot;

    private ProtectionSnapshot? _snapshot;
    private string _code = string.Empty;
    private string _deviceName = string.Empty;
    private string _message = string.Empty;
    private string _supportMessage = string.Empty;
    private bool _attachReport;
    private bool _busy;
    private bool _serviceReachable = true;
    private bool _supportEdited;
    private HomePage _page = HomePage.Home;
    private DateTime _nextStore = DateTime.MinValue;
    private readonly ChromeOpener _chrome = new();

    public MainViewModel()
        : this(new StoreViewModel(), opened => new ArticlesViewModel(opened))
    {
    }

    internal MainViewModel(StoreViewModel store, Func<Action, ArticlesViewModel> articles)
    {
        Store = store;
        Articles = articles(() => Page = HomePage.Articles);
        ActivateCommand = new RelayCommand(ActivateAsync, () => !Busy && Code.Trim().Length >= 6);
        VerifyCommand = new RelayCommand(VerifyAsync, () => !Busy);
        ExportCommand = new RelayCommand(ExportAsync, () => !Busy);
        WhatsAppCommand = new RelayCommand(OpenSupportAsync);
        EmailCommand = new RelayCommand(OpenEmailAsync, () => EmailConfigured);
        StartRegisterCommand = new RelayCommand(StartRegisterAsync);
        StartActivationCommand = new RelayCommand(() => { Show(AppScreen.Activation); return Task.CompletedTask; });
        BackToWelcomeCommand = new RelayCommand(() => { Show(AppScreen.Welcome); return Task.CompletedTask; });
        CheckNowCommand = new RelayCommand(CheckNowAsync, () => !Busy);
        CancelRequestCommand = new RelayCommand(CancelRequestAsync, () => !Busy);
        NewRequestCommand = new RelayCommand(NewRequestAsync, () => !Busy);
        Registration = new RegistrationViewModel();
        Registration.Submitted += (_, snapshot) =>
        {
            Message = string.Empty;
            Apply(snapshot);
        };
        Registration.Left += (_, _) => Show(AppScreen.Welcome);
        GoProtectionCommand = Go(HomePage.Protection);
        AskForProgramCommand = new RelayCommand(() =>
        {
            SupportMessage = "שלום, אשמח שתוסיפו לחנות התוכנות את התוכנה: ";
            Page = HomePage.Support;
            return Task.CompletedTask;
        });
        Store.PropertyChanged += (_, e) => PagesChanged(string.IsNullOrEmpty(e.PropertyName));
        Articles.PropertyChanged += (_, _) => PagesChanged(true);
        Rail =
        [
            new(HomePage.Home, "בית", "IconHome", this),
            new(HomePage.Protection, "הגנה", "IconShieldCheck", this),
            new(HomePage.Apps, "תוכנות", "IconApps", this),
            new(HomePage.Articles, "מאמרים", "IconBook", this),
            new(HomePage.Support, "תמיכה", "IconChat", this),
            new(HomePage.About, "אודות", "IconInfo", this),
        ];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public RelayCommand ActivateCommand { get; }
    public RelayCommand VerifyCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand WhatsAppCommand { get; }
    public RelayCommand EmailCommand { get; }
    public RelayCommand StartRegisterCommand { get; }
    public RelayCommand StartActivationCommand { get; }
    public RelayCommand BackToWelcomeCommand { get; }
    public RelayCommand CheckNowCommand { get; }
    public RelayCommand CancelRequestCommand { get; }
    public RelayCommand NewRequestCommand { get; }

    public RelayCommand GoProtectionCommand { get; }
    public RelayCommand AskForProgramCommand { get; }

    public RegistrationViewModel Registration { get; }

    public StoreViewModel Store { get; }

    public ArticlesViewModel Articles { get; }

    // ---- the pages of an activated PC
    public IReadOnlyList<RailItem> Rail { get; }

    public HomePage Page
    {
        get => _page;
        set
        {
            if (_page == value)
            {
                return;
            }
            _page = value;
            Message = string.Empty;
            if (value != HomePage.Articles)
            {
                Articles.Show(null);
            }
            if (value is HomePage.Apps or HomePage.Home)
            {
                _ = Store.RefreshAsync();
            }
            PagesChanged(true);
        }
    }

    public bool IsHome => ShowStatus && Page == HomePage.Home;
    public bool IsProtection => ShowStatus && Page == HomePage.Protection;
    public bool IsApps => ShowStatus && Page == HomePage.Apps;
    public bool IsArticles => ShowStatus && Page == HomePage.Articles;
    public bool IsSupport => ShowStatus && Page == HomePage.Support;
    public bool IsAbout => ShowStatus && Page == HomePage.About;
    public bool ShowBar => !ShowStatus;

    // ---- the home page
    public string Greeting => Texts.Greeting(DateTime.Now.Hour);
    public string Today => Texts.Date(DateTime.Now);
    public string HomeNotice => HasSetupNote ? SetupNote : HasServerMessage ? ServerMessage
        : _snapshot?.Overall is OverallState.Protected or OverallState.ProtectedWithLimitations ? string.Empty : StateExplanation;
    public bool HasHomeNotice => HomeNotice.Length > 0;
    public double RingValue => _snapshot is not { Checks.Count: > 0 } s ? 0
        : s.Overall is OverallState.Protected or OverallState.ProtectedWithLimitations ? 1
        : s.Checks.Values.Count(c => c.State is CheckState.Ok or CheckState.Unsupported) / (double)s.Checks.Count;
    public Color RingColor => ((SolidColorBrush)StateColor).Color;
    public string RingAccessible => $"{StateTitle}. {LevelBadge}. לפירוט ההגנה";
    public bool HasLevel => LevelBadge.Length > 0;
    public string LevelBadge => _snapshot?.LevelName is { Length: > 0 } l ? "רמת סינון: " + l : string.Empty;
    public string Checked => "נבדק: " + Texts.Ago(_snapshot?.LastVerified);

    /// <summary>Until the articles arrive the ring takes the whole width.</summary>
    public int HeroSpan => Articles.HasArticles ? 1 : 3;

    public IReadOnlyList<QuickTile> QuickTiles
    {
        get
        {
            var tiles = new List<QuickTile> { new("גלישה בכרום", "עם הסינון של FilterPhone", Icon("IconGlobe"), OpenChromeCommand) };
            if (Store.IsOn)
            {
                tiles.Add(new("חנות התוכנות", "Office, ChatGPT ועוד", Icon("IconApps"), Go(HomePage.Apps)));
            }
            if (Articles.HasArticles)
            {
                tiles.Add(new("כל המאמרים", Articles.ReadLine, Icon("IconBook"), Go(HomePage.Articles)));
            }
            tiles.Add(new("תמיכה", "פנייה בוואטסאפ", Icon("IconChat"), Go(HomePage.Support)));
            return tiles;
        }
    }

    private static RelayCommand OpenChromeCommand { get; } = new(() => { ChromeOpener.Open(); return Task.CompletedTask; });

    private RelayCommand Go(HomePage page) => new(() => { Page = page; return Task.CompletedTask; });

    private static Geometry Icon(string name) => (Geometry)Application.Current.Resources[name];

    private void PagesChanged(bool content)
    {
        if (Page == HomePage.Apps && !Store.IsOn)
        {
            _page = HomePage.Home;              // the store was turned off while it was open
        }
        foreach (var item in Rail)
        {
            item.Changed();
        }
        foreach (var p in new[] { nameof(Page), nameof(IsHome), nameof(IsProtection), nameof(IsApps), nameof(IsArticles), nameof(IsSupport), nameof(IsAbout), nameof(ShowBar), nameof(HeroSpan) })
        {
            Changed(p);
        }
        if (content)
        {
            Changed(nameof(QuickTiles));
        }
    }

    public UpdateViewModel Update { get; } = new();

    public ObservableCollection<LayerRow> Rows { get; } = [];

    public bool IsEnrolled => _snapshot is { Overall: not (OverallState.NotEnrolled or OverallState.AwaitingApproval or OverallState.RegistrationRejected) };

    /// <summary>The page: the service decides once the PC is registered or activated; before that the user navigates.</summary>
    public AppScreen Screen => !_gotSnapshot ? AppScreen.Loading
        : _snapshot!.Overall is OverallState.AwaitingApproval or OverallState.RegistrationRejected ? AppScreen.Pending
        : IsEnrolled ? AppScreen.Status
        : _localScreen;

    public bool ShowLoading => _serviceReachable && Screen == AppScreen.Loading;
    public bool ShowWelcome => _serviceReachable && Screen == AppScreen.Welcome;
    public bool ShowRegister => _serviceReachable && Screen == AppScreen.Register;
    public bool ShowActivation => _serviceReachable && Screen == AppScreen.Activation;
    public bool ShowPending => _serviceReachable && Screen == AppScreen.Pending;
    public bool ShowStatus => _serviceReachable && Screen == AppScreen.Status;

    // ---- waiting for approval
    public bool IsRejected => _snapshot?.Overall == OverallState.RegistrationRejected;
    public bool IsWaiting => !IsRejected;
    public string PendingTitle => IsRejected ? "הבקשה לא אושרה" : "הבקשה נשלחה!";
    public string PendingMessage => _snapshot?.Registration?.Message is { Length: > 0 } m ? m
        : IsRejected ? "הבקשה לא אושרה. אפשר לשלוח בקשה חדשה." : "הבקשה התקבלה ומחכה לאישור. נעדכן ברגע שהיא תאושר.";
    public string PendingWho => _snapshot?.Registration is { } r ? $"{r.Name} · {r.Phone}" : string.Empty;
    public string PendingLevel => _snapshot?.Registration is { Level: > 0 } r ? "רמת סינון: " + Registration.LevelName(r.Level) : string.Empty;
    public IReadOnlyList<string> PendingOptions => _snapshot?.Registration is { } r
        ? [.. Registration.ChoicesOf(r), .. Registration.TitlesOf(r)] : [];
    public bool HasPendingOptions => PendingOptions.Count > 0;
    public string PendingNote => _snapshot?.Registration?.Note is { Length: > 0 } n ? "הערה: " + n : string.Empty;
    public bool HasPendingNote => PendingNote.Length > 0;
    public string PendingChecked => _snapshot?.Registration?.LastChecked is { } t
        ? "נבדק מול השרת: " + Texts.Ago(t) + ". התוכנה בודקת לבד כל חצי דקה — אפשר לסגור את החלון."
        : "התוכנה בודקת לבד כל חצי דקה — אפשר לסגור את החלון.";

    // ---- status hero
    public Geometry StateIcon => (Geometry)Application.Current.Resources[
        _snapshot?.Overall is OverallState.Protected or OverallState.ProtectedWithLimitations ? "IconShieldCheck" : "IconShieldAlert"];
    public Brush StateTint
    {
        get
        {
            var c = ((SolidColorBrush)StateColor).Color;
            var b = new SolidColorBrush(Color.FromArgb(0x1C, c.R, c.G, c.B));
            b.Freeze();
            return b;
        }
    }
    public string LevelLine => _snapshot?.LevelName is { Length: > 0 } l ? "רמת סינון: " + l : string.Empty;
    public bool ServiceUnreachable => !_serviceReachable;
    public string ServiceProblem { get; private set; } = Texts.ServiceDown;

    public string StateTitle => _snapshot is null ? "מתחבר לשירות ההגנה…" : Texts.StateTitle(_snapshot.Overall);
    public string StateExplanation => _snapshot is not { } s ? string.Empty
        : s.Overall == OverallState.Connecting && s.Checks.Values.All(c => c.State == CheckState.Unknown) ? "בודק את שכבות ההגנה. זה לוקח כמה שניות."
        : Texts.StateExplanation(s.Overall);
    public string ServerMessage => _snapshot?.ServerMessage ?? string.Empty;
    public bool HasServerMessage => ServerMessage.Length > 0 && _snapshot?.Overall == OverallState.DeviceInactive;

    /// <summary>What the program is still downloading by itself (nothing for the user to do).</summary>
    public string SetupNote => _snapshot is not { } s ? string.Empty
        : s.InstallingChrome ? "מוריד ומתקין את Google Chrome. זה קורה לבד ולוקח כמה דקות."
        : s.ChromeMustOpen ? "כרום מוריד את רכיב סינון התמונות . השאירו את כרום פתוח כמה דקות — אין צורך ללחוץ על כלום. בסיום הוא ייסגר וייפתח מחדש לבד."
        : string.Empty;
    public bool HasSetupNote => SetupNote.Length > 0;
    public Brush StateColor => _snapshot?.Overall switch
    {
        OverallState.Protected => Green,
        OverallState.ProtectedWithLimitations or OverallState.Paused => Amber,
        OverallState.Connecting => Blue,
        OverallState.NotEnrolled or null => Gray,
        _ => Red,
    };
    public string LastVerified => (_snapshot?.DeviceId is int id ? $"מכשיר #{id} · " : string.Empty)
        + "בדיקה מלאה אחרונה שעברה: " + Texts.Ago(_snapshot?.LastVerified);

    public string Code
    {
        get => _code;
        set { _code = value; Changed(); ActivateCommand.Raise(); }
    }

    public string DeviceName
    {
        get => _deviceName;
        set { _deviceName = value; Changed(); }
    }

    public string Message
    {
        get => _message;
        private set { _message = value; Changed(); Changed(nameof(HasMessage)); }
    }

    public bool HasMessage => Message.Length > 0;

    public bool Busy
    {
        get => _busy;
        private set
        {
            _busy = value;
            Changed();
            ActivateCommand.Raise();
            VerifyCommand.Raise();
            ExportCommand.Raise();
            CheckNowCommand.Raise();
            CancelRequestCommand.Raise();
            NewRequestCommand.Raise();
        }
    }

    public string SupportMessage
    {
        get => _supportMessage;
        set { _supportMessage = value; _supportEdited = true; Changed(); }
    }

    public bool AttachReport
    {
        get => _attachReport;
        set { _attachReport = value; Changed(); }
    }

    public string SupportNumber => SupportLauncher.Number(_snapshot?.SupportWhatsApp ?? string.Empty);
    public string SupportNumberDisplay => SupportNumber.StartsWith("972", StringComparison.Ordinal) ? "0" + SupportNumber[3..] : SupportNumber;
    public bool EmailConfigured => ProductConfig.Current.SupportEmail.Length > 0;
    public string EmailNote => EmailConfigured
        ? "אם WhatsApp לא מותקן במחשב, תיפתח הודעת מייל מוכנה לתמיכה."
        : "כתובת מייל לתמיכה לא הוגדרה בגרסה זו. אם WhatsApp לא מותקן, ייפתח WhatsApp באתר דרך Chrome.";
    public string WhatsAppState => SupportLauncher.WhatsAppDesktopInstalled()
        ? "WhatsApp מותקן במחשב — ההודעה תיפתח בו."
        : "WhatsApp לא מותקן במחשב.";

    // Wrapped in left-to-right marks, so the number is not reordered inside the Hebrew line.
    public string Version => "גרסה \u200E" + ProductConfig.Version + "\u200E";
    public string WindowsLine => _snapshot is null ? string.Empty : $"Windows {_snapshot.WindowsEdition} · build {_snapshot.WindowsBuild}";

    // ------------------------------------------------------------------ actions

    public async Task RefreshAsync()
    {
        try
        {
            var r = await ServiceClient.SendAsync(IpcProtocol.Commands.Status, null, TimeSpan.FromSeconds(10));
            if (r.Ok)
            {
                Apply(ServiceClient.ParseSnapshot(r.Data));
                _chrome.Ensure(_snapshot?.ChromeMustOpen == true);
            }
            SetReachable(true, Texts.ServiceDown);
            if (IsEnrolled)
            {
                await RefreshPagesAsync();
            }
        }
        catch (ServiceUnavailableException e)
        {
            SetReachable(false, e.Message == "server_not_trusted" ? Texts.ServiceNotTrusted : Texts.ServiceDown);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {
            SetReachable(false, Texts.ServiceDown);
        }
    }

    /// <summary>The store and the articles change rarely: the store is asked again every minute, the articles by the hour.</summary>
    private async Task RefreshPagesAsync()
    {
        if (DateTime.UtcNow >= _nextStore)
        {
            _nextStore = DateTime.UtcNow.AddMinutes(1);
            await Store.RefreshAsync();
        }
        await Articles.RefreshAsync();
    }

    private async Task ActivateAsync()
    {
        Busy = true;
        Message = "מפעיל… (עד דקה)";
        try
        {
            var args = new JsonObject { ["code"] = Code.Trim(), ["deviceName"] = DeviceName.Trim() };
            var r = await ServiceClient.SendAsync(IpcProtocol.Commands.Enroll, args, TimeSpan.FromMinutes(2));
            if (r.Ok)
            {
                Code = string.Empty;
                Message = "ההפעלה הצליחה. מכין את הסינון בכרום…";
                Apply(ServiceClient.ParseSnapshot(r.Data));
            }
            else
            {
                Message = Texts.EnrollError(r.Error, r.Message);
            }
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException)
        {
            Message = Texts.ServiceDown;
        }
        finally
        {
            Busy = false;
        }
    }

    private void Show(AppScreen screen)
    {
        _localScreen = screen;
        Message = string.Empty;
        RaiseScreen();
    }

    private async Task StartRegisterAsync()
    {
        Show(AppScreen.Register);
        if (!Registration.CatalogReady)
        {
            await Registration.LoadCatalogAsync();
        }
    }

    private async Task CheckNowAsync()
    {
        Busy = true;
        try
        {
            var r = await ServiceClient.SendAsync(IpcProtocol.Commands.Verify, null, TimeSpan.FromMinutes(1));
            if (r.Ok)
            {
                Apply(ServiceClient.ParseSnapshot(r.Data));
            }
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException)
        {
            Message = Texts.ServiceDown;
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task CancelRequestAsync()
    {
        if (MessageBox.Show("הבקשה תימחק, ותוכלו להירשם מחדש בכל עת.", "לבטל את הבקשה?", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No, MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign)
            != MessageBoxResult.Yes)
        {
            return;
        }
        await WithdrawAsync();
        Show(AppScreen.Welcome);
    }

    private async Task NewRequestAsync()
    {
        var previous = _snapshot?.Registration;
        await WithdrawAsync();
        if (previous is not null)
        {
            Registration.Prefill(previous);
        }
        await StartRegisterAsync();
    }

    private async Task WithdrawAsync()
    {
        Busy = true;
        try
        {
            var r = await ServiceClient.SendAsync(IpcProtocol.Commands.CancelRegistration, null, TimeSpan.FromSeconds(30));
            if (r.Ok)
            {
                Apply(ServiceClient.ParseSnapshot(r.Data));
            }
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException)
        {
            Message = Texts.ServiceDown;
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task VerifyAsync()
    {
        Busy = true;
        Message = "בודק את כל שכבות ההגנה…";
        try
        {
            var r = await ServiceClient.SendAsync(IpcProtocol.Commands.Verify, null, TimeSpan.FromMinutes(2));
            if (r.Ok)
            {
                Apply(ServiceClient.ParseSnapshot(r.Data));
                Message = _snapshot?.Overall == OverallState.Protected
                    ? "הבדיקה הסתיימה: כל שכבות ההגנה תקינות."
                    : "הבדיקה הסתיימה. ראו בפירוט למטה מה עוד לא תקין.";
            }
            else
            {
                Message = r.Error == IpcProtocol.Errors.RateLimited ? "בדיקה כבר רצה לאחרונה. נסו שוב בעוד דקה." : "הבדיקה לא הושלמה.";
            }
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException)
        {
            Message = Texts.ServiceDown;
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task<string?> DiagnosticsAsync()
    {
        var r = await ServiceClient.SendAsync(IpcProtocol.Commands.Diagnostics, null, TimeSpan.FromSeconds(20));
        return r.Ok ? r.Data?["report"]?.GetValue<string>() : null;
    }

    private async Task ExportAsync()
    {
        try
        {
            var report = await DiagnosticsAsync();
            if (report is null)
            {
                Message = "לא ניתן היה להפיק דוח אבחון.";
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"FilterPhone-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.txt",
                Filter = "קובץ טקסט|*.txt",
            };
            if (dialog.ShowDialog() == true)
            {
                await File.WriteAllTextAsync(dialog.FileName, report, System.Text.Encoding.UTF8);
                Message = "דוח האבחון נשמר. הוא לא כולל קוד הפעלה, מפתחות או היסטוריית גלישה.";
            }
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException
                                      or UnauthorizedAccessException)
        {
            Message = "לא ניתן היה לשמור את דוח האבחון.";
        }
    }

    private async Task PrepareAttachmentAsync()
    {
        if (!AttachReport)
        {
            return;
        }
        var report = await DiagnosticsAsync();
        if (report is not null)
        {
            var path = SupportLauncher.SaveReportForAttachment(report);
            Message = $"דוח האבחון נשמר ב-{path}. אפשר לגרור אותו לשיחה או למייל.";
        }
    }

    private async Task OpenSupportAsync()
    {
        try
        {
            await PrepareAttachmentAsync();
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException)
        {
        }
        var channel = SupportLauncher.Open(SupportNumber, SupportMessage, ProductConfig.Current.SupportEmail);
        if (!AttachReport)
        {
            Message = channel switch
            {
                SupportLauncher.Channel.WhatsAppDesktop => "WhatsApp נפתח עם ההודעה. אפשר לערוך אותה ולשלוח.",
                SupportLauncher.Channel.Email => "נפתחה הודעת מייל מוכנה. אפשר לערוך אותה ולשלוח.",
                SupportLauncher.Channel.WhatsAppWeb => "WhatsApp נפתח בדפדפן עם ההודעה.",
                _ => $"לא ניתן היה לפתוח WhatsApp או מייל. אפשר לפנות בוואטסאפ למספר {SupportNumberDisplay}.",
            };
        }
    }

    private async Task OpenEmailAsync()
    {
        try
        {
            await PrepareAttachmentAsync();
        }
        catch (Exception e) when (e is ServiceUnavailableException or IOException or OperationCanceledException or InvalidDataException)
        {
        }
        if (!SupportLauncher.OpenEmail(ProductConfig.Current.SupportEmail, SupportMessage))
        {
            Message = "לא נמצאה תוכנת דואר במחשב.";
        }
    }

    // ------------------------------------------------------------------ helpers

    private void Apply(ProtectionSnapshot? s)
    {
        if (s is null)
        {
            return;
        }
        _snapshot = s;
        _gotSnapshot = true;
        Update.FromService(s);
        Rows.Clear();
        foreach (var layer in Layers.All)
        {
            if (!s.Checks.TryGetValue(layer, out var c))
            {
                continue;
            }
            var paused = c.Code == "paused";
            var color = c.State switch
            {
                _ when paused => Amber,
                CheckState.Ok => Green,
                CheckState.Unsupported => Amber,
                CheckState.Failed => Red,
                CheckState.Pending => Blue,
                _ => Gray,
            };
            Rows.Add(new LayerRow(Texts.LayerName(layer), paused ? "מושהה" : Texts.StateWord(c.State), Texts.CodeExplanation(c.Code), color));
        }
        if (!_supportEdited)
        {
            _supportMessage = Core.Support.SupportMessage.Compose(s);
            Changed(nameof(SupportMessage));
        }
        foreach (var p in new[]
                 {
                     nameof(IsEnrolled), nameof(ShowActivation), nameof(ShowStatus), nameof(StateTitle), nameof(StateExplanation),
                     nameof(StateColor), nameof(LastVerified), nameof(SupportNumber), nameof(SupportNumberDisplay),
                     nameof(WindowsLine), nameof(ServerMessage), nameof(HasServerMessage), nameof(StateIcon), nameof(StateTint),
                     nameof(LevelLine), nameof(IsRejected), nameof(IsWaiting), nameof(PendingTitle), nameof(PendingMessage),
                     nameof(PendingWho), nameof(PendingLevel), nameof(PendingOptions), nameof(HasPendingOptions),
                     nameof(PendingNote), nameof(HasPendingNote), nameof(PendingChecked),
                     nameof(SetupNote), nameof(HasSetupNote), nameof(HomeNotice), nameof(HasHomeNotice), nameof(RingValue), nameof(RingColor),
                     nameof(RingAccessible), nameof(HasLevel), nameof(LevelBadge), nameof(Checked), nameof(Greeting), nameof(Today),
                 })
        {
            Changed(p);
        }
        RaiseScreen();
        if (s.Registration is not null && !Registration.CatalogReady && !Registration.Loading)
        {
            // Option titles for the "what you asked for" card.
            _ = Registration.LoadCatalogAsync().ContinueWith(_ => Application.Current?.Dispatcher.Invoke(() =>
            {
                Changed(nameof(PendingOptions));
                Changed(nameof(PendingLevel));
            }), TaskScheduler.Default);
        }
    }

    /// <summary>For previews and tests: show a snapshot without the service.</summary>
    internal void ApplyForPreview(ProtectionSnapshot snapshot) => Apply(snapshot);

    /// <summary>For previews and tests: open a page before activation.</summary>
    internal void ShowForPreview(AppScreen screen)
    {
        _gotSnapshot = true;
        _snapshot ??= new ProtectionSnapshot { Overall = OverallState.NotEnrolled, Checks = new Dictionary<string, LayerCheck>() };
        Show(screen);
    }

    private void RaiseScreen()
    {
        foreach (var p in new[]
                 {
                     nameof(Screen), nameof(ShowLoading), nameof(ShowWelcome), nameof(ShowRegister), nameof(ShowActivation),
                     nameof(ShowPending), nameof(ShowStatus),
                 })
        {
            Changed(p);
        }
        PagesChanged(false);
    }

    private void SetReachable(bool reachable, string problem)
    {
        if (_serviceReachable == reachable && ServiceProblem == problem)
        {
            return;
        }
        _serviceReachable = reachable;
        ServiceProblem = problem;
        foreach (var p in new[] { nameof(ServiceUnreachable), nameof(ServiceProblem) })
        {
            Changed(p);
        }
        RaiseScreen();
    }

    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}
