using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FilterPhone.Core.Api;
using FilterPhone.Core.Articles;
using FilterPhone.Core.Status;
using FilterPhone.Core.Store;

namespace FilterPhone.App.Tests;

/// <summary>
/// Renders each page of the app with realistic sample data (the server's real catalog) to PNG files, so the
/// design can be reviewed from the CI artifact, and fails if any binding in the XAML is broken.
/// </summary>
public sealed class ScreenshotTests
{
    private static readonly string OutDir = Environment.GetEnvironmentVariable("FP_SCREENS_DIR")
        ?? Path.Combine(AppContext.BaseDirectory, "screens");

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                Messages.Add(message);
            }
        }
    }

    private static Catalog SampleCatalog()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "catalog.json")));
        return Catalog.Parse(doc.RootElement);
    }

    private static Dictionary<string, LayerCheck> Checks(CheckState state, params (string Layer, CheckState State, string Code)[] overrides)
    {
        var now = DateTimeOffset.UtcNow;
        var d = Layers.All.ToDictionary(l => l, l => new LayerCheck(l, state, "applied", now));
        foreach (var (layer, s, code) in overrides)
        {
            d[layer] = new LayerCheck(layer, s, code, now);
        }
        return d;
    }

    /// <summary>One thread for all tests: WPF allows one application in a process, and it belongs to the thread that made it.</summary>
    private static readonly System.Collections.Concurrent.BlockingCollection<Action> Work = StartSta();

    private static System.Collections.Concurrent.BlockingCollection<Action> StartSta()
    {
        var work = new System.Collections.Concurrent.BlockingCollection<Action>();
        var t = new Thread(() =>
        {
            foreach (var action in work.GetConsumingEnumerable())
            {
                action();
            }
        })
        { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return work;
    }

    private static void RunSta(Action action)
    {
        var done = new TaskCompletionSource();
        Work.Add(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception e)
            {
                done.SetException(new InvalidOperationException("Failed: " + e.Message, e));
            }
        });
        done.Task.GetAwaiter().GetResult();
    }

    /// <summary>The styles and colours of the program.</summary>
    private static void Load()
    {
        if (Application.Current is null)
        {
            var app = new App();
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;    // closing a preview window must not end the app
        }
    }

    /// <summary>1920x1080 at 150%, less the taskbar, the gap around the window and its title bar.</summary>
    private const double SmallScreen = 720 - 48 - 24 - 32;

    [Theory]
    [InlineData(0, 0, 1280, 672)]            // 1920x1080 at 150%
    [InlineData(0, 0, 1366, 728)]
    [InlineData(0, 40, 1097, 577)]           // 1920x1080 at 175%, taskbar at the top
    [InlineData(0, 0, 1920, 1032)]
    public void The_window_opens_inside_the_screen_with_its_title_bar_and_buttons(double left, double top, double width, double height)
    {
        RunSta(() =>
        {
            Load();
            var free = new Rect(left, top, width, height);
            var window = new MainWindow(Preview(), live: false);
            window.Place(free);
            Assert.True(free.Contains(new Rect(window.Left, window.Top, window.Width, window.Height)),
                $"{window.Left},{window.Top} {window.Width}x{window.Height} is not inside {free}");
            Assert.Equal(WindowStartupLocation.Manual, window.WindowStartupLocation);
            window.Close();

            var vm = Preview();
            vm.ApplyForPreview(new ProtectionSnapshot { Overall = OverallState.Paused, DeviceId = 59, Checks = Checks(CheckState.Pending) });
            vm.Page = HomePage.Protection;
            var root = Arrange(vm, window.Width, window.Height - 32);
            var verify = Buttons(root).Single(b => b.Command == vm.VerifyCommand);
            var bottom = verify.TransformToAncestor(root).Transform(new Point(0, verify.ActualHeight)).Y;
            Assert.True(verify.ActualHeight > 0 && bottom <= window.Height - 32, $"The button ends at {bottom} of {window.Height - 32}");
        });

        static IEnumerable<Button> Buttons(DependencyObject o) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(o))
            .Select(i => VisualTreeHelper.GetChild(o, i)).SelectMany(c => c is Button b ? [b] : Buttons(c));
    }

    [Fact]
    public void Update_now_downloads_checks_and_starts_the_installer_then_closes_the_program()
    {
        RunSta(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "fp-app-update-" + Guid.NewGuid().ToString("N"));
            var installer = new byte[300_000];
            var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(installer));
            var started = new List<string>();
            var closed = 0;
            var refuse = true;
            var update = new UpdateViewModel(
                () => new Core.Update.UpdateDownloader(new Feed($"{{\"version\":\"1.0.2\",\"url\":\"{Feed.Setup}\",\"sha256\":\"{sha}\"}}", installer),
                    new Uri(Core.ProductConfig.DefaultUpdateManifestUrl)),
                (file, arguments) =>
                {
                    Assert.Equal(installer, File.ReadAllBytes(file));
                    Assert.Throws<IOException>(() => File.WriteAllBytes(file, [1]));             // cannot be replaced after the check
                    if (refuse)
                    {
                        throw new System.ComponentModel.Win32Exception(1223);                    // "No" in Windows' question
                    }
                    started.Add(arguments);
                },
                () => closed++, folder, "1.0.1");
            try
            {
                update.CheckAsync(silent: false).GetAwaiter().GetResult();
                Assert.True(update.HasUpdate && update.CanInstall);
                update.InstallAsync().GetAwaiter().GetResult();
                Assert.True(update.CanInstall && closed == 0);
                Assert.Contains("לא אושרה", update.Note, StringComparison.Ordinal);
                refuse = false;
                update.InstallAsync().GetAwaiter().GetResult();
                using var self = Process.GetCurrentProcess();
                Assert.Equal($"/SILENT /SUPPRESSMSGBOXES /NORESTART /REOPEN={self.SessionId}", Assert.Single(started));
                Assert.Equal(1, closed);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        });
    }

    private sealed class Feed(string json, byte[] file) : System.Net.Http.HttpMessageHandler
    {
        public const string Setup = "https://github.com/yeled-tov/filter-phone-desktop/releases/download/v1.0.2/FilterPhone-Desktop-Setup.exe";

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new System.Net.Http.HttpResponseMessage
            {
                Content = request.RequestUri!.ToString() == Setup ? new System.Net.Http.ByteArrayContent(file) : new System.Net.Http.StringContent(json),
            });
    }

    private static Border Arrange(MainViewModel vm, double width, double height)
    {
        var window = new MainWindow(vm, live: false);
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        var host = new Border
        {
            Child = root,
            DataContext = vm,
            FlowDirection = FlowDirection.RightToLeft,
            Background = (Brush)Application.Current!.Resources["Page"],
            Width = width,
            Height = height,
        };
        TextElement.SetForeground(host, (Brush)Application.Current!.Resources["Ink"]);
        TextElement.SetFontFamily(host, new FontFamily("Segoe UI"));
        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        host.UpdateLayout();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        host.UpdateLayout();
        window.Close();
        return host;
    }

    /// <summary>As the service writes its answers.</summary>
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The program without a service: the store and the articles are what the test gives it.</summary>
    private static MainViewModel Preview() => new(
        new StoreViewModel((_, _, _) => Task.FromResult(new ServiceReply(false, "none", null, null)), _ => { }),
        opened => new ArticlesViewModel(opened, _ => Task.FromResult(new ServiceReply(false, "none", null, null)),
            Path.Combine(Path.GetTempPath(), "fp-articles-" + Guid.NewGuid().ToString("N") + ".json")));

    private static ArticleLibrary SampleArticles() => new(
    [
        New("d1", "daily", "מידות", "הכוח של מילה טובה", "איך משפט אחד משנה יום שלם"),
        New("d2", "daily", "אמונה", "להתחיל מחדש בכל בוקר", "על \"מודה אני\" ועל ההזדמנות שיש בכל יום"),
        New("d3", "daily", "זמן ומסכים", "עשר דקות בלי מסך", "תרגיל קטן שמחזיר את השקט הביתה, גם בימים עמוסים במיוחד"),
        New("d4", "daily", "לימוד", "קביעת עיתים לתורה", "למה דווקא הקביעות היא מה שמחזיק"),
        New("d5", "daily", "משפחה", "ארוחה אחת ביחד", "מה קורה כשכולם יושבים לשולחן"),
        New("w1", "weekly", "לעומק", "שמירת העיניים בעידן המסכים", "מאמר שבועי על גדרים שנותנים חירות"),
    ]);

    private static Article New(string id, string kind, string category, string title, string subtitle) => new(id, kind, category, title, subtitle,
        "\"מוות וחיים ביד לשון\" (משלי יח, כא)", 3,
        [.. Enumerable.Repeat("כל אדם פוגש בכל יום עשרות אנשים, ולכל אחד מהם הוא יכול לומר מילה אחת טובה. זה לא עולה כסף ולא לוקח זמן, ובכל זאת אנחנו שוכחים. חכמינו לימדו שהמילה היא כלי בנייה: היא יכולה להרים אדם שנפל, ולתת לו כוח להמשיך.", 4)]);

    private static StoreStatus SampleStore() => new(true, [.. StoreCatalog.All.Select(a => a.Id switch
    {
        "office" => new StoreItemStatus(a.Id, StoreState.Downloading, 0.43),
        "libreoffice" => new StoreItemStatus(a.Id, StoreState.UpdateAvailable, Version: "26.8.3.2"),
        "zoom" => new StoreItemStatus(a.Id, StoreState.Available, Problem: StoreProblems.Download),
        "drive" => new StoreItemStatus(a.Id, StoreState.Installing),
        "chatgpt" or "gmail" => new StoreItemStatus(a.Id, StoreState.Installed),
        _ => new StoreItemStatus(a.Id, StoreState.Available),
    })]);

    private static void Render(MainViewModel vm, string name, double height = 860, double width = 1060)
    {
        var host = Arrange(vm, width, height);
        const double scale = 1.5;
        var bmp = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(host);
        host.DataContext = null;            // the next picture of the same page must not be changed by this one's radio buttons
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(OutDir);
        using var file = File.Create(Path.Combine(OutDir, name + ".png"));
        encoder.Save(file);
    }

    [Fact]
    public void Every_page_renders_without_binding_errors()
    {
        var errors = new BindingErrors();
        RunSta(() =>
        {
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            Load();
            var catalog = SampleCatalog();

            var vm = Preview();
            vm.ShowForPreview(AppScreen.Welcome);
            Render(vm, "01-welcome");

            vm = Preview();
            vm.Registration.Apply(catalog);
            vm.ShowForPreview(AppScreen.Register);
            Render(vm, "02-register-details");
            vm.Registration.Name = "משה כהן";
            vm.Registration.Phone = "050-1234567";
            vm.Registration.DeviceName = "המחשב בסלון";
            vm.Registration.Step = 1;
            Render(vm, "03-register-level", 1100);
            vm.Registration.Step = 2;
            Render(vm, "03b-register-sites");
            vm.Registration.Step = 3;
            foreach (var o in vm.Registration.Popular.Take(3))
            {
                o.IsSelected = true;
            }
            vm.Registration.Categories[2].IsExpanded = true;
            Render(vm, "04-register-blocks", 2600);
            vm.Registration.Note = "בבקשה לחסום גם את אתר החדשות שאני רגיל לקרוא";
            vm.Registration.Step = 4;
            Render(vm, "05-register-summary", 1100);

            vm = Preview();
            vm.ShowForPreview(AppScreen.Activation);
            Render(vm, "06-activation");

            var registration = new RegistrationInfo
            {
                Status = "pending",
                Message = "הבקשה התקבלה ומחכה לאישור. נעדכן ברגע שהחיבור ייפתח.",
                Name = "משה כהן",
                Phone = "050-1234567",
                Level = 1,
                Options = [.. catalog.ForPc.Where(o => o.Popular).Take(3).Select(o => o.Id)],
                Note = "גם יוטיוב",
                SubmittedAt = DateTimeOffset.UtcNow.AddMinutes(-3),
                LastChecked = DateTimeOffset.UtcNow.AddSeconds(-20),
            };
            vm = Preview();
            vm.Registration.Apply(catalog);
            vm.ApplyForPreview(new ProtectionSnapshot
            {
                Overall = OverallState.AwaitingApproval,
                Checks = Checks(CheckState.Unknown),
                Registration = registration,
            });
            Render(vm, "07-pending", 960);

            vm = Preview();
            vm.Registration.Apply(catalog);
            vm.ApplyForPreview(new ProtectionSnapshot
            {
                Overall = OverallState.RegistrationRejected,
                Checks = Checks(CheckState.Unknown),
                Registration = registration with { Status = "rejected", Message = "הבקשה לא אושרה. חסר מספר טלפון נוסף." },
            });
            Render(vm, "08-rejected");

            vm = Preview();
            vm.ApplyForPreview(new ProtectionSnapshot
            {
                Overall = OverallState.Protected,
                Checks = Checks(CheckState.Ok),
                DeviceId = 42,
                LevelName = "מחמיר",
                LastVerified = DateTimeOffset.UtcNow.AddMinutes(-4),
                WindowsEdition = "Professional",
                WindowsBuild = "22631",
            });
            Render(vm, "20-home-without-articles", 760);
            vm.Page = HomePage.Protection;
            Render(vm, "09-status-protected", 900);
            vm.Store.Apply(SampleStore());
            vm.Articles.Apply(SampleArticles(), new DateOnly(2026, 12, 29));
            vm.Page = HomePage.Home;
            Assert.Equal(6, vm.Rail.Count(r => r.IsShown));
            Render(vm, "21-home", 760);
            Render(vm, "22-home-small-screen", SmallScreen, 900);
            Render(vm, "23-home-narrow", 900, 680);
            vm.Page = HomePage.Apps;
            Render(vm, "24-store", 1500);
            Render(vm, "25-store-window", 760);
            vm.Page = HomePage.Articles;
            Render(vm, "26-articles", 900);
            Assert.True(vm.Articles.Categories[0].IsSelected);
            vm.Articles.Daily!.OpenCommand.Execute(null);
            Assert.True(vm.Articles.IsReading);
            Render(vm, "27-article", 900);
            vm.Page = HomePage.Support;
            Assert.False(vm.Articles.IsReading);
            Render(vm, "28-support", 760);
            vm.Page = HomePage.About;
            Render(vm, "29-about", 760);

            vm = Preview();
            vm.ApplyForPreview(new ProtectionSnapshot
            {
                Overall = OverallState.ProtectedWithLimitations,
                Checks = Checks(CheckState.Ok, (Layers.ChromeOnly, CheckState.Unsupported, "edition_unsupported"),
                    (Layers.StoreBlock, CheckState.Unsupported, "store_closed_on_open")),
                DeviceId = 43,
                LevelName = "בינוני",
                LastVerified = DateTimeOffset.UtcNow.AddMinutes(-12),
                WindowsEdition = "Core",
                WindowsBuild = "19045",
            });
            vm.Page = HomePage.Protection;
            Render(vm, "10-status-limited", 1000);

            // Right after activation: Chrome is open and downloads the picture filter by itself.
            vm = Preview();
            vm.ApplyForPreview(new ProtectionSnapshot
            {
                Overall = OverallState.Connecting,
                Checks = Checks(CheckState.Ok, (Layers.ChromeExtension, CheckState.Pending, "not_installed_yet")),
                DeviceId = 44,
                LevelName = "מחמיר",
                LastVerified = DateTimeOffset.UtcNow.AddMinutes(-1),
                WindowsEdition = "Professional",
                WindowsBuild = "22631",
            });
            Assert.True(vm.HasSetupNote);
            Render(vm, "12-status-chrome-downloads-filter", 760);

            // The free height of a 1920x1080 laptop at 150% (as on the customer's PC), paused, with a new version to install.
            vm = Preview();
            vm.ApplyForPreview(new ProtectionSnapshot
            {
                Overall = OverallState.Paused,
                PausedUntil = DateTimeOffset.UtcNow.AddHours(1),
                Checks = Checks(CheckState.Ok, (Layers.SecureDns, CheckState.Pending, "paused"), (Layers.ChromeExtension, CheckState.Pending, "paused"),
                    (Layers.ChromeOnly, CheckState.Pending, "paused"), (Layers.StoreBlock, CheckState.Pending, "paused"), (Layers.ChromePolicy, CheckState.Pending, "paused")),
                DeviceId = 59,
                LevelName = "מחמיר",
                LastVerified = DateTimeOffset.UtcNow.AddMinutes(-40),
                WindowsEdition = "Professional",
                WindowsBuild = "26200",
            });
            vm.Page = HomePage.Protection;
            Render(vm, "13-status-paused-small-screen", SmallScreen);
            vm.Page = HomePage.Home;
            vm.Update.Preview("1.0.2", progress: null);
            Render(vm, "14-update-available-small-screen", SmallScreen);
            vm.Update.Preview("1.0.2", progress: 0.43);
            Render(vm, "15-update-downloading-small-screen", SmallScreen);

            var removal = new RemovalWindow();
            var content = (FrameworkElement)removal.Content!;
            removal.Content = null;
            var host = new Border
            {
                Child = content,
                Width = 500,
                FlowDirection = FlowDirection.RightToLeft,
                Background = (Brush)Application.Current!.Resources["Page"]
            };
            TextElement.SetForeground(host, (Brush)Application.Current!.Resources["Ink"]);
            host.Measure(new Size(500, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            var bmp = new RenderTargetBitmap((int)(500 * 1.5), (int)(host.DesiredSize.Height * 1.5), 144, 144, PixelFormats.Pbgra32);
            bmp.Render(host);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(OutDir, "11-removal-code.png"));
            encoder.Save(file);
        });
        Assert.True(errors.Messages.Count == 0, "Binding errors:\n" + string.Join("\n", errors.Messages.Take(20)));
        Assert.True(File.Exists(Path.Combine(OutDir, "05-register-summary.png")));
    }

    [Fact]
    public void The_store_sends_the_id_and_follows_the_installation_to_its_end()
    {
        RunSta(() =>
        {
            Load();
            var sent = new List<string>();
            var state = StoreState.Available;
            var opened = new List<string>();
            var store = new StoreViewModel((command, args, _) =>
            {
                sent.Add(command + " " + (string?)args?["id"]);
                state = command == "store_install" ? StoreState.Downloading : command == "store" && state == StoreState.Downloading ? StoreState.Installed : state;
                var status = new StoreStatus(true, [new StoreItemStatus("zoom", state, 0.5), new StoreItemStatus("chatgpt", StoreState.Installed)]);
                return Task.FromResult(new ServiceReply(true, null, null, JsonSerializer.SerializeToNode(status, Wire)));
            }, app => opened.Add(app.Id));
            store.RefreshAsync().GetAwaiter().GetResult();
            Assert.Equal(["zoom", "chatgpt"], store.Groups.SelectMany(g => g.Items).Select(i => i.Id));
            var zoom = store.Groups.SelectMany(g => g.Items).Single(i => i.Id == "zoom");
            Assert.True(zoom is { CanInstall: true, CanOpen: false, CanRemove: false, IsBusy: false });
            zoom.InstallCommand.Execute(null);
            Assert.True(zoom is { CanInstall: false, IsBusy: true, State: "מוריד… 50%" });
            Assert.True(SpinWait.SpinUntil(() => zoom.CanOpen, TimeSpan.FromSeconds(10)));          // asked again every second
            Assert.Equal(["store ", "store_install zoom", "store "], sent);
            zoom.OpenCommand.Execute(null);
            Assert.Equal(["zoom"], opened);
            Assert.True(store.Groups.SelectMany(g => g.Items).Single(i => i.Id == "chatgpt").CanRemove);

            store.Apply(new StoreStatus(false, []));
            Assert.False(store.IsOn);
        });
    }

    [Fact]
    public void An_article_that_was_read_stays_marked_the_next_time()
    {
        RunSta(() =>
        {
            Load();
            var file = Path.Combine(Path.GetTempPath(), "fp-read-" + Guid.NewGuid().ToString("N"), "read.json");
            ArticlesViewModel Open()
            {
                var vm = new ArticlesViewModel(() => { }, _ => Task.FromResult(new ServiceReply(false, null, null, null)), file);
                vm.Apply(SampleArticles(), new DateOnly(2026, 12, 29));
                return vm;
            }

            var articles = Open();
            articles.Categories.Single(c => c.Name == "לימוד").IsSelected = true;
            Assert.Equal("d4", Assert.Single(articles.List).Article.Id);
            Assert.Single(articles.Categories, c => c.IsSelected);
            articles.List[0].OpenCommand.Execute(null);
            Assert.True(articles.IsReading && articles.OpenIsUnread);
            articles.ReadCommand.Execute(null);
            Assert.True(articles.OpenIsRead);
            articles = Open();
            Assert.Equal(["d4"], articles.List.Where(a => a.IsRead).Select(a => a.Article.Id));
            Assert.Equal("קראתם 1 מתוך 6 מאמרים", articles.ReadLine);
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        });
    }

    [Fact]
    public void Chrome_is_opened_once_and_only_when_it_must_download_the_filter()
    {
        var opened = 0;
        var running = false;
        var chrome = new ChromeOpener(() => running, () => opened++);
        chrome.Ensure(needed: false);
        Assert.Equal(0, opened);
        chrome.Ensure(needed: true);
        chrome.Ensure(needed: true);                                 // closed by the user: not opened again
        Assert.Equal(1, opened);

        running = true;                                              // already open: nothing to do
        new ChromeOpener(() => running, () => opened++).Ensure(needed: true);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void The_registration_form_offers_only_what_a_pc_can_block()
    {
        RunSta(() =>
        {
            var catalog = SampleCatalog();
            var reg = new RegistrationViewModel((_, _, _) => throw new InvalidOperationException("no service in tests"));
            reg.Apply(catalog);
            var offered = reg.Categories.SelectMany(c => c.Options).Select(o => o.Id).ToHashSet();
            Assert.Equal(catalog.ForPc.Select(o => o.Id).Where(id => id is not ("video_off" or "youtube" or "youtube_filtered")).ToHashSet(), offered);   // each a question of its own
            Assert.DoesNotContain("גוגל פליי", string.Join(' ', catalog.Options.Select(o => o.Title + o.Description)), StringComparison.Ordinal);
            Assert.DoesNotContain(catalog.Options.Where(o => o.AppliesToPc == false).Select(o => o.Id), offered.Contains);
            Assert.Equal(1, reg.SelectedLevel?.Level);              // like the phone app: level 1 by default
            reg.Popular[0].IsSelected = true;                        // a chip and its category row are the same item
            Assert.Contains(reg.Popular[0].Title, reg.SelectedTitles);
            Assert.Contains(reg.Categories, c => c.Options.Contains(reg.Popular[0]) && c.CountText.StartsWith("1 נבחרו", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void The_registration_sends_the_browsing_level_the_videos_and_the_switches()
    {
        RunSta(() =>
        {
            var sent = new List<System.Text.Json.Nodes.JsonObject>();
            var reg = new RegistrationViewModel((_, args, _) =>
            {
                sent.Add(args!);
                return Task.FromResult(new ServiceReply(false, "network", null, null));
            })
            { Name = "משה כהן", Phone = "050-1234567" };
            reg.Apply(SampleCatalog());
            Assert.Equal("מסוננים", reg.Video.Single(v => v.IsSelected).Title);        // the default: videos play, filtered
            Assert.Equal("רגיל", reg.YouTube.Single(v => v.IsSelected).Title);
            Pick(reg.Video, "block");
            Pick(reg.YouTube, "filtered");
            Pick(reg.WebLevels, "clean");
            reg.ChromeSettings.Single(s => s.Id == "block_downloads").IsOn = true;
            reg.ChromeSettings.Single(s => s.Id == "block_ads").IsOn = false;
            reg.Apply(SampleCatalog());                                                // the list arrives again: nothing is lost
            reg.Step = 4;
            reg.NextCommand.Execute(null);
            var args = Assert.Single(sent);
            Assert.Equal("clean", (string?)args["webLevel"]);
            Assert.Equal(["video_off", "youtube_filtered"], args["options"]!.AsArray().Select(o => (string)o!));
            Assert.Equal("{\"block_ads\":false,\"block_downloads\":true}", args["desktop"]!.ToJsonString());

            reg.Prefill(new RegistrationInfo
            {
                Status = "rejected",
                Name = "משה כהן",
                Phone = "050-1234567",
                Level = 2,
                WebLevel = "essential",
                Desktop = new Dictionary<string, bool> { ["video_open"] = true },
            });
            Assert.Equal((2, "essential", "allow"), (reg.SelectedLevel!.Level, reg.WebLevels.Single(w => w.IsSelected).Id, reg.Video.Single(v => v.IsSelected).Id));
            Assert.True(reg.ChromeSettings.Single(s => s.Id == "block_ads").IsOn);
        });

        static void Pick(IEnumerable<ChoiceItem> items, string id)
        {
            foreach (var i in items)
            {
                i.IsSelected = i.Id == id;              // the radio buttons do this on the screen
            }
        }
    }
}
