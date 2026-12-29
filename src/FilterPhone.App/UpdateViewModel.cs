using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using FilterPhone.Core;
using FilterPhone.Core.Status;
using FilterPhone.Core.Update;

namespace FilterPhone.App;

/// <summary>
/// "There is a new version" with one button: downloads the installer inside the program, checks it, and starts it.
/// Windows asks for an administrator once; the installer shows only its progress and the program opens again at the end.
/// </summary>
public sealed class UpdateViewModel : INotifyPropertyChanged
{
    private readonly Func<UpdateDownloader> _downloader;
    private readonly Action<string, string> _start;
    private readonly Action _exit;
    private readonly string _folder;
    private readonly string _current;
    private string? _available;
    private UpdateState _service = UpdateState.Unknown;
    private string? _serviceVersion;
    private string _note = string.Empty;
    private bool _checked;
    private bool _checking;
    private bool _busy;
    private double _progress;

    public UpdateViewModel()
        : this(() => new UpdateDownloader(), StartElevated, () => System.Windows.Application.Current.Shutdown(), DefaultFolder, ProductConfig.Version)
    {
    }

    internal UpdateViewModel(Func<UpdateDownloader> downloader, Action<string, string> start, Action exit, string folder, string current)
    {
        _downloader = downloader;
        _start = start;
        _exit = exit;
        _folder = folder;
        _current = current;
        InstallCommand = new RelayCommand(InstallAsync, () => !_busy);
        CheckCommand = new RelayCommand(() => CheckAsync(silent: false), () => !_busy && !_checking);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FilterPhone", "Update");

    public RelayCommand InstallCommand { get; }
    public RelayCommand CheckCommand { get; }

    /// <summary>Shows the strip with the button, on every page of the program.</summary>
    public bool HasUpdate => _available is not null;
    public bool Downloading => _busy;
    public bool CanInstall => HasUpdate && !_busy;
    public double Progress => _progress;
    public string Title => $"יש גרסה חדשה: \u200E{_available}\u200E";
    public string Note => _note.Length > 0 ? _note : "ההורדה וההתקנה נעשות מכאן. ההרשמה וההגדרות נשמרות.";

    /// <summary>The line on the "about" page.</summary>
    public string Status => _checking ? "בודק אם יש עדכון…"
        : HasUpdate ? Title
        : _note.Length > 0 ? _note
        : _checked ? "מותקנת הגרסה העדכנית."
        : Texts.UpdateStatus(_service, _serviceVersion);

    /// <summary>The protection service looks for a new version by itself every few hours.</summary>
    public void FromService(ProtectionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _service = snapshot.Update;
        _serviceVersion = snapshot.UpdateVersion;
        if (_service == UpdateState.Available && !_busy && Version.TryParse(_serviceVersion, out var version) && IsNewer(version))
        {
            _available = _serviceVersion;
        }
        Changed();
    }

    /// <summary><paramref name="silent"/>: when the program opens; no message when the check fails.</summary>
    public async Task CheckAsync(bool silent)
    {
        _checking = true;
        _note = string.Empty;
        Changed();
        try
        {
            if (silent)
            {
                DeleteOldDownload();
            }
            using var downloader = _downloader();
            var manifest = await downloader.FindAsync(CancellationToken.None);
            _available = manifest is not null && IsNewer(manifest.Version) ? manifest.Version.ToString() : null;
            _checked = manifest is not null;
        }
        catch (Exception e) when (IsNetwork(e))
        {
            _note = silent ? string.Empty : "אי אפשר לבדוק עדכונים כרגע. ודאו שהמחשב מחובר לאינטרנט ונסו שוב.";
        }
        finally
        {
            _checking = false;
            Changed();
        }
    }

    internal async Task InstallAsync()
    {
        _busy = true;
        _progress = 0;
        _note = "מוריד את העדכון…";
        Changed();
        try
        {
            using var downloader = _downloader();
            var manifest = await downloader.FindAsync(CancellationToken.None);
            if (manifest is null || !IsNewer(manifest.Version))
            {
                _available = null;
                _checked = true;
                _note = string.Empty;
                return;
            }
            _available = manifest.Version.ToString();
            var progress = new Progress<double>(p =>
            {
                if (_busy && p > _progress)
                {
                    _progress = p;
                    _note = $"מוריד את העדכון… {(int)(p * 100)}%";
                    Changed();
                }
            });
            // The checked file stays open until the installer runs, so it cannot be replaced in between.
            await using var installer = await downloader.DownloadAsync(manifest, _folder, progress, CancellationToken.None);
            _progress = 1;
            _note = "ההורדה הסתיימה. אשרו את החלון של Windows כדי להתקין.";
            Changed();
            using var self = Process.GetCurrentProcess();
            var arguments = UpdateDownloader.InstallerArguments(self.SessionId);
            await Task.Run(() => _start(installer.Name, arguments));
            _note = "מתקין… התוכנה תיסגר ותיפתח מחדש לבד.";
            Changed();
            _exit();
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            _note = "ההתקנה לא אושרה ב-Windows. אפשר ללחוץ שוב על \"עדכון עכשיו\".";
        }
        catch (Win32Exception)
        {
            _note = "Windows לא הפעיל את ההתקנה. נסו שוב, או פנו לתמיכה.";
        }
        catch (InvalidDataException)
        {
            _note = "הקובץ שהורד לא תקין, ולכן הוא לא הותקן. נסו שוב.";
        }
        catch (Exception e) when (IsNetwork(e))
        {
            _note = "ההורדה לא הסתיימה. ודאו שהמחשב מחובר לאינטרנט ונסו שוב.";
        }
        finally
        {
            _busy = false;
            Changed();
        }
    }

    /// <summary>For the screenshots.</summary>
    internal void Preview(string version, double? progress)
    {
        _available = version;
        _busy = progress is not null;
        _progress = progress ?? 0;
        _note = progress is { } p ? $"מוריד את העדכון… {(int)(p * 100)}%" : string.Empty;
        Changed();
    }

    private bool IsNewer(Version version) => UpdateManifest.IsNewer(version, _current);

    private static bool IsNetwork(Exception e) => e is HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException;

    private static void StartElevated(string installer, string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo(installer, arguments) { UseShellExecute = true, Verb = "runas" });
    }

    private void DeleteOldDownload()
    {
        try
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The installer that just opened this program is still closing; next time.
        }
    }

    private void Changed()
    {
        foreach (var p in new[] { nameof(HasUpdate), nameof(Downloading), nameof(CanInstall), nameof(Progress), nameof(Title), nameof(Note), nameof(Status) })
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        }
        InstallCommand.Raise();
        CheckCommand.Raise();
    }
}
