using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Settings;
using Tpgc.Core.Updates;

namespace Tpgc.App.ViewModels;

/// <summary>
/// Help, Check for Updates: compares this TPGC with the latest GitHub release and, when it is
/// newer, downloads the installer for this computer, checks it against SHA256SUMS and hands it to
/// a helper that installs it and starts the new TPGC once this one has exited.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject, IDisposable
{
    private readonly HttpClient _http = UpdateChecker.CreateHttpClient();
    private readonly UpdateChecker _checker;
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private CancellationTokenSource? _work;
    private UpdateCheckResult? _result;

    public UpdateViewModel(Version current, AppSettings settings, SettingsStore store)
    {
        _checker = new UpdateChecker(_http);
        Current = current;
        _settings = settings;
        _store = store;
        _checkAtStartup = settings.CheckForUpdatesAtStartup;
    }

    public Version Current { get; }

    public string CurrentText => UpdateChecker.Display(Current);

    /// <summary>Whether TPGC may close now (no calibration running); set by the main window.</summary>
    public Func<Task<bool>>? CanExitForInstall { get; set; }

    /// <summary>Closes TPGC so the helper can install (set by the main window).</summary>
    public Action? ExitForInstall { get; set; }

    /// <summary>Opens a web page (set by the window).</summary>
    public Func<string, Task<bool>>? OpenPage { get; set; }

    [ObservableProperty]
    public partial string LatestText { get; set; } = "…";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Checking GitHub for the latest release…";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    public partial string Notes { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(CheckCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial bool CanInstall { get; set; }

    [ObservableProperty]
    public partial bool ShowProgress { get; set; }

    [ObservableProperty]
    public partial double Progress { get; set; }

    public bool HasNotes => Notes.Trim().Length > 0;

    public bool HasError => ErrorText.Length > 0;

    partial void OnNotesChanged(string value) => OnPropertyChanged(nameof(HasNotes));

    partial void OnErrorTextChanged(string value) => OnPropertyChanged(nameof(HasError));

    private bool _checkAtStartup;

    /// <summary>The "Check for updates when TPGC starts" box, saved as it changes.</summary>
    public bool CheckAtStartup
    {
        get => _checkAtStartup;
        set
        {
            if (!SetProperty(ref _checkAtStartup, value)) return;
            _settings.CheckForUpdatesAtStartup = value;
            try
            {
                _store.Save(_settings);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ErrorText = "Couldn't save the preference: " + error.Message;
            }
        }
    }

    private bool CanCheck() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    public async Task CheckAsync()
    {
        ErrorText = "";
        IsBusy = true;
        CanInstall = false;
        StatusText = "Checking GitHub for the latest release…";
        _work = new CancellationTokenSource();
        try
        {
            _result = await _checker.CheckAsync(Current, UpdateChecker.CurrentPlatform, _work.Token);
            var latest = _result.Latest;
            LatestText = UpdateChecker.Display(latest.Version);
            Notes = ReleaseNotesText.ToPlain(latest.Notes);
            if (!_result.IsNewer)
                StatusText = $"TPGC is up to date. {latest.Name} is the latest release.";
            else if (_result.Package is null)
                StatusText = $"TPGC {LatestText} is available. There is no installer for this system in the release; download it from the releases page.";
            else
                StatusText = $"TPGC {LatestText} is available. Download and Install closes TPGC, installs the update and starts TPGC again. Your settings and sessions are kept.";
            CanInstall = _result.CanInstall;
        }
        catch (UpdateException error)
        {
            StatusText = "The check did not finish.";
            ErrorText = error.Message;
        }
        catch (OperationCanceledException)
        {
            StatusText = "The check was stopped.";
        }
        finally
        {
            IsBusy = false;
            _work.Dispose();
            _work = null;
        }
    }

    private bool CanStartInstall() => CanInstall && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStartInstall))]
    private async Task InstallAsync()
    {
        if (_result is not { Package: { } package } result) return;
        ErrorText = "";
        IsBusy = true;
        ShowProgress = true;
        Progress = 0;
        StatusText = $"Downloading {package.Name}…";
        _work = new CancellationTokenSource();
        try
        {
            UpdateInstaller.ClearDownloads();
            var progress = new Progress<double>(value => Progress = value * 100);
            var path = await _checker.DownloadAsync(result.Latest, package, UpdateInstaller.DownloadFolder, progress, _work.Token);
            if (CanExitForInstall is { } ask && !await ask())
            {
                StatusText = "The update is downloaded. Finish or stop the current calibration, then press Download and Install again.";
                return;
            }
            StatusText = "Download checked. Closing TPGC to install the update…";
            UpdateInstaller.Start(path);
            ExitForInstall?.Invoke();
        }
        catch (UpdateException error)
        {
            StatusText = "The update was not installed.";
            ErrorText = error.Message;
        }
        catch (OperationCanceledException)
        {
            StatusText = "The download was stopped. Nothing was installed.";
        }
        finally
        {
            IsBusy = false;
            ShowProgress = false;
            _work?.Dispose();
            _work = null;
        }
    }

    [RelayCommand]
    private async Task OpenReleasesAsync()
    {
        var url = _result?.Latest.PageUrl ?? UpdateChecker.ReleasesPage;
        if (OpenPage is null || !await OpenPage(url)) ErrorText = "Couldn't open the releases page in your browser: " + url;
    }

    /// <summary>Stops a check or download in progress (the window is closing).</summary>
    public void Cancel() => _work?.Cancel();

    public void Dispose()
    {
        Cancel();
        _http.Dispose();
    }

    /// <summary>
    /// The quiet check at startup: returns a one-line notice when a newer release exists, otherwise
    /// null. Failures (no network) are ignored.
    /// </summary>
    public static async Task<string?> QuietCheckAsync(Version current, CancellationToken cancellationToken = default)
    {
        try
        {
            using var http = UpdateChecker.CreateHttpClient();
            http.Timeout = TimeSpan.FromSeconds(20);
            var result = await new UpdateChecker(http).CheckAsync(current, UpdateChecker.CurrentPlatform, cancellationToken);
            return result.IsNewer
                ? $"TPGC {UpdateChecker.Display(result.Latest.Version)} is available. Choose Help > Check for Updates to install it."
                : null;
        }
        catch (Exception error) when (error is UpdateException or OperationCanceledException or HttpRequestException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
