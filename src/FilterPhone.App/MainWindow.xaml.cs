using System.Windows;
using System.Windows.Threading;

namespace FilterPhone.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };

    public MainWindow()
        : this(new MainViewModel(), live: true)
    {
    }

    /// <summary><paramref name="live"/> = false: a preview that never talks to the service (screenshots in CI).</summary>
    internal MainWindow(MainViewModel vm, bool live)
    {
        InitializeComponent();
        Place(SystemParameters.WorkArea);
        _vm = vm;
        DataContext = _vm;
        if (!live)
        {
            return;
        }
        _timer.Tick += async (_, _) => await _vm.RefreshAsync();
        Loaded += async (_, _) =>
        {
            await _vm.RefreshAsync();
            _timer.Start();
            await _vm.Update.CheckAsync(silent: true);
        };
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>
    /// In the middle of the screen's free part (without the taskbar) and never larger than it: on a laptop where Windows
    /// enlarges everything to 125–150% the usual height does not fit, and the title bar with its buttons was cut off.
    /// </summary>
    internal void Place(Rect free)
    {
        const double Gap = 12;
        MinWidth = Math.Min(MinWidth, free.Width);
        MinHeight = Math.Min(MinHeight, free.Height);
        Width = Math.Max(MinWidth, Math.Min(Width, free.Width - (2 * Gap)));
        Height = Math.Max(MinHeight, Math.Min(Height, free.Height - (2 * Gap)));
        Left = free.Left + ((free.Width - Width) / 2);
        Top = free.Top + ((free.Height - Height) / 2);
    }
}
