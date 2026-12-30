using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Lg.Calibration;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Settings;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The main window: the work sections on its tabs (Calibration, 3D LUT, Display Profiling,
/// Meter Profiling, Patterns) and the device and settings pages, which open in their own
/// windows from the menus.
/// </summary>
public partial class MainViewModel : ViewModelBase
{
    private bool _autoCalWelcomeOpen;

    public Func<Task<bool>>? ShowAutoCalWelcome { get; set; }

    private async Task<bool> ContinueToAutoCalAsync()
    {
        if (Settings.HasSeenAutoCalWelcome || ShowAutoCalWelcome is not { } show) return true;
        if (_autoCalWelcomeOpen) return false;

        _autoCalWelcomeOpen = true;
        try
        {
            var shouldContinue = await show();
            Settings.HasSeenAutoCalWelcome = true;
            try
            {
                Store.Save(Settings);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Toasts.Show("Couldn't save the AutoCal welcome preference.", error: true);
            }
            return shouldContinue;
        }
        finally
        {
            _autoCalWelcomeOpen = false;
        }
    }

    public MainViewModel() : this(new GeneratorService(), new SettingsStore(AppPaths.DataDirectory)) { }

    public MainViewModel(GeneratorService generators, SettingsStore store)
    {
        Generators = generators;
        Store = store;
        Settings = store.Load();
        UiPreferences.SetZoom(Settings.InterfaceZoom);
        ThemeService.Apply(Settings.Theme);
        HookToasts();
        // A damaged settings file was set aside and the backup or defaults loaded: say so once.
        if (store.LoadProblem is { } settingsProblem) Toasts.Show(settingsProblem, error: true);
        Meters = new MeterService(generators) { CurrentSettle = () => TimeSpan.FromMilliseconds(Settings.SettleMilliseconds) };
        MeterPrompt = new MeterPromptViewModel(generators, Settings);
        Meters.PromptHandler = MeterPrompt;
        Lg = new LgService(AppPaths.DataDirectory) { VisitOtherResolution = generators.VisitOtherResolutionAsync };
        Sessions = new SessionStore(System.IO.Path.Combine(AppPaths.DataDirectory, "sessions"));

        SessionsPage = new SessionPageViewModel(Sessions);
        SessionsPage.OpenInCalibration = record =>
        {
            if (!Calibration.OpenSavedSession(record)) return false;
            SelectedSection = Calibration;
            return true;
        };
        MeasurementOptionsPage = new MeasurementOptionsViewModel(store, Settings);
        GeneratorPage = new GeneratorPageViewModel(generators, store, Settings, Lg) { ManualPrompt = ManualPatchPrompt, PatchTiming = MeasurementOptionsPage };
        OutputPage = new OutputPageViewModel(generators, Settings, store);
        LgPage = new LgPageViewModel(Lg, store, Settings);
        GeneratorPage.OpenLgSettings = () => OpenWindow(LgPage.Title);
        GeneratorPage.LgConnection = LgPage;
        GeneratorPage.OpenPGeneratorOutputSettings = () => OpenWindow(OutputPage.Title);
        LgPage.RestartRenderer = async () =>
        {
            if (generators.Current is Tpgc.Generators.PGenerator.PGeneratorRemoteGenerator { IsConnected: true } device)
                await device.RestartRendererAsync();
        };
        PreferencesPage = new SettingsPageViewModel(store, Settings);
        Calibration = new CalibrationPageViewModel(generators, Meters, Settings, Sessions, SessionsPage.Refresh, store, Lg);
        Calibration.SessionOpened = SessionsPage.MarkCurrent;
        // A connected meter restarts when its refresh rate, observer or AIO option changes (once nothing measures);
        // with Match Display the refresh follows the PGenerator's mode, so an applied output is checked too.
        MeasurementOptionsPage.MeterSessionOptionsChanged += () => _ = Calibration.ReopenMeterIfOptionsChangedAsync();
        OutputPage.Applied += () =>
        {
            Calibration.RefreshThumbnailFormat();
            _ = Calibration.ReopenMeterIfOptionsChangedAsync();
        };
        SessionsPage.CurrentRunInCalibration = () => Calibration.CurrentRunId;
        SessionsPage.RunDeleted = Calibration.ForgetDeletedRun;
        Calibration.LgConnection = LgPage;
        Calibration.ConfirmFirstAutoCalAsync = ContinueToAutoCalAsync;
        Calibration.ConfirmTvPictureModeAsync = ConfirmTvPictureModeAsync;
        SessionsPage.NewSessionInCalibration = name =>
        {
            if (!Calibration.StartNewSession(name)) return false;
            SelectedSection = Calibration;
            return true;
        };
        SessionsPage.CurrentSessionInCalibration = () => Calibration.CurrentSessionId;
        SessionsPage.DefaultSessionName = Calibration.DefaultSessionName;
        SessionsPage.SessionRenamed = Calibration.SessionRenamed;
        SessionsPage.Refresh();
        Patterns = new PatternsPageViewModel(generators, Settings, Lg);

        var lutPage = new LutPageViewModel(generators, Meters, Settings, Lg, AppPaths.DataDirectory);
        lutPage.ConfirmFirstAutoCalAsync = ContinueToAutoCalAsync;
        lutPage.ConfirmTvPictureModeAsync = ConfirmTvPictureModeAsync;
        lutPage.OpenGeneratorWindow = () => OpenWindow(GeneratorPage.Title);
        Calibration.Open3dLutAutoCal = async () =>
        {
            SelectedSection = lutPage;
            if (lutPage.OpenAutoCalCommand.CanExecute(null)) await lutPage.OpenAutoCalCommand.ExecuteAsync(null);
        };
        var archive = new LgCalibrationArchive(AppPaths.DataDirectory);
        Calibration.LgArchive = archive;
        LgPage.Archive = archive;
        LgPage.ReadGeneratorState = async () =>
        {
            if (generators.Current is not Tpgc.Generators.PGenerator.PGeneratorRemoteGenerator device || !device.IsConnected) return null;
            var output = await device.GetConfigAsync();
            int? map = output.Raw.TryGetValue("dv_map_mode", out var text) && int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
            return new LgRestoreGeneratorState(Tpgc.Generators.PGenerator.PGeneratorRemoteGenerator.SignalModeToken(output.Signal), map);
        };
        lutPage.ConfirmedManualMode = signal => Calibration.RunningAutoCalMode(signal) is { Length: > 0 } running ? running : LgPage.ConfirmedMode(signal);
        LgPage.TuneHistory = lutPage.TuneHistoryAsync;
        LgPage.StopTune = () => lutPage.StopMeasureCommand.Execute(null);
        Calibration.TuneFullLut = (payload, thorough, status, ct) => lutPage.TuneAsync(payload, status, ct, thorough: thorough);
        lutPage.Lut3dUploaded = (payload, signal, label, pictureMode, white, gamut, gamma) =>
        {
            try
            {
                archive.Save(new LgCalibrationRecord
                {
                    Model = Lg.Session?.ModelName ?? "",
                    PictureMode = pictureMode.Length > 0 ? pictureMode : Lg.CalibrationPictureMode,
                    Signal = signal,
                    Kind = "3d_lut",
                    TargetWhite = white, Gamut = gamut, Gamma = gamma,
                    Lut3d = payload,
                    Note = label,
                });
                    Tpgc.App.Services.Toasts.Show("3D LUT uploaded to the TV and kept in the LG calibration history.");
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            {
                // History is best effort; the TV already holds the LUT.
            }
        };
        Calibration.OpenGeneratorWindow = () => OpenWindow(GeneratorPage.Title);
        Calibration.MeasurementSettingsWritten = MeasurementOptionsPage.Reload;
        Calibration.RunFull3dLut = lutPage.RunWorkflowAutoCalAsync;
        Calibration.LutBuild = lutPage.LiveCube;
        Calibration.RetryFull3dUpload = lutPage.UploadWorkflowPayloadAsync;
        Calibration.FullLatticeSeries = lutPage.WorkflowLatticeChoices;
        lutPage.LoadIntoCalibration = Calibration.LoadLutSeries;
        Calibration.OpenLatticeEditor = () =>
        {
            SelectedSection = lutPage;
            if (lutPage.OpenCustomSeriesCommand.CanExecute(null)) lutPage.OpenCustomSeriesCommand.Execute(null);
            if (lutPage.NewLatticeCommand.CanExecute(null)) lutPage.NewLatticeCommand.Execute(null);
        };
        var displayProfiling = new DisplayProfilingPageViewModel(generators, Meters, Settings, AppPaths.DataDirectory, store) { Calibration = Calibration, OpenGeneratorWindow = () => OpenWindow(GeneratorPage.Title), PatchTiming = MeasurementOptionsPage };
        var meterProfiling = new MeterProfilingPageViewModel(generators, Meters, Settings);
        displayProfiling.ViewInLutWorkspace = name =>
        {
            SelectedSection = lutPage;
            lutPage.RefreshLibraryCommand.Execute(null);
            lutPage.ViewSolved(name);
        };
        Calibration.OpenMeterProfiler = () => SelectedSection = meterProfiling;
        Calibration.OpenWhiteProfiler = () =>
        {
            meterProfiling.SelectedProfileType = meterProfiling.ProfileTypes[0];
            SelectedSection = meterProfiling;
            meterProfiling.WhiteDisplayCreated = token =>
            {
                Calibration.SelectWhiteDisplay(token);
                SelectedSection = Calibration;
            };
        };
        Sections =
        [
            Calibration,
            lutPage,
            displayProfiling,
            meterProfiling,
            Patterns,
        ];
        Automation = new AutomationPageViewModel(Calibration, Lg, AppPaths.DataDirectory);
        Automation.LiveChanged += RefreshAutomation;
        Calibration.OpenAutomation = () =>
        {
            if (Sections.Contains(Automation)) SelectedSection = Automation;
        };
        Lg.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            Automation.TvChanged();
            RefreshAutomation();
        });

        Generators.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshStatus);
        Meters.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshStatus);
        Meters.Link.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshStatus);
        HookStatusExtras();
        Lg.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshStatus);
        Lg.CommandChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshStatus);
        RefreshStatus();
        RefreshAutomation();

        // A development run can open on another section or window: TPGC_START_PAGE names its title.
        var start = Environment.GetEnvironmentVariable("TPGC_START_PAGE");
        SelectedSection = Sections.FirstOrDefault(page => page.Title == start) ?? Sections[0];
        StartWindow = WindowPages.FirstOrDefault(page => page.Title == start);
        LiveInfoOpen = Settings.LiveInfoOpen;

        // A development run can show a notification (TPGC_DEMO_TOAST holds its text) to check the corner box.
        if (Environment.GetEnvironmentVariable("TPGC_DEMO_TOAST") is { Length: > 0 } toast) Toasts.Show(toast);

        // A development run can show the fine-tune progress or report with sample values (TPGC_DEMO_FINETUNE=progress|report|mode|closedloop).
        if (Environment.GetEnvironmentVariable("TPGC_DEMO_FINETUNE") is { Length: > 0 } fineTuneDemo)
            displayProfiling.DemoFineTune(fineTuneDemo);
        // A development run can open the Adding files dialog (TPGC_DEMO_PATTERN_FILES: paths separated by the path separator).
        if (Environment.GetEnvironmentVariable("TPGC_DEMO_PATTERN_FILES") is { Length: > 0 } patternFiles)
            Patterns.AddFiles(patternFiles.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));

        // A development run can show the USB warning (TPGC_DEMO_USB_DROPS dropped links) to check the badge.
        if (int.TryParse(Environment.GetEnvironmentVariable("TPGC_DEMO_USB_DROPS"), out var drops))
            for (int d = 0; d < drops; d++) Meters.Link.Record("The measurement tool stopped accepting input while reading", DateTimeOffset.Now);

        // A development run can show a meter setup step (TPGC_DEMO_METER_PROMPT names the kind) to check the strip.
        if (Enum.TryParse<Tpgc.Meters.MeterPromptKind>(Environment.GetEnvironmentVariable("TPGC_DEMO_METER_PROMPT"), out var demo))
            _ = MeterPrompt.AskAsync(new Tpgc.Meters.MeterPrompt(demo, ""), System.Threading.CancellationToken.None);
        // A development run can show a patch request of manual mode (TPGC_DEMO_MANUAL_PATCH: r,g,b in 8-bit codes) to check the strip.
        if (Environment.GetEnvironmentVariable("TPGC_DEMO_MANUAL_PATCH") is { Length: > 0 } manualDemo && manualDemo.Split(',') is [var mr, var mg, var mb])
            _ = ManualPatchPrompt.AskAsync(Tpgc.Generators.Manual.ManualPatchText.Describe(new Tpgc.Core.Patterns.PatchRequest
            {
                R = double.Parse(mr, System.Globalization.CultureInfo.InvariantCulture),
                G = double.Parse(mg, System.Globalization.CultureInfo.InvariantCulture),
                B = double.Parse(mb, System.Globalization.CultureInfo.InvariantCulture),
                WindowPercent = Settings.PatchWindowPercent,
            }), System.Threading.CancellationToken.None);
    }

    public GeneratorService Generators { get; }
    public SettingsStore Store { get; }
    public AppSettings Settings { get; }
    public MeterService Meters { get; }

    /// <summary>The meter setup steps, shown in a strip under the menu.</summary>
    public MeterPromptViewModel MeterPrompt { get; }

    /// <summary>The patch requests of manual mode, shown in a strip under the menu.</summary>
    public ManualPatchPromptViewModel ManualPatchPrompt { get; } = new();
    public LgService Lg { get; }
    public SessionStore Sessions { get; }

    public CalibrationPageViewModel Calibration { get; }
    public AutomationPageViewModel Automation { get; }
    public PatternsPageViewModel Patterns { get; }
    public SessionPageViewModel SessionsPage { get; }
    public GeneratorPageViewModel GeneratorPage { get; }
    public OutputPageViewModel OutputPage { get; }
    public LgPageViewModel LgPage { get; }
    public SettingsPageViewModel PreferencesPage { get; }
    public MeasurementOptionsViewModel MeasurementOptionsPage { get; }

    /// <summary>The work sections on the main window's tabs.</summary>
    public ObservableCollection<PageViewModel> Sections { get; }

    /// <summary>The pages that open in their own windows.</summary>
    public PageViewModel[] WindowPages => [GeneratorPage, OutputPage, LgPage, SessionsPage, PreferencesPage, MeasurementOptionsPage];

    /// <summary>A window to open when the application starts, for development runs.</summary>
    public PageViewModel? StartWindow { get; }

    [ObservableProperty]
    public partial PageViewModel SelectedSection { get; set; }

    partial void OnSelectedSectionChanged(PageViewModel oldValue, PageViewModel newValue)
    {
        if (oldValue is MeterProfilingPageViewModel profiler) profiler.WhiteDisplayCreated = null;
    }

    [ObservableProperty]
    public partial string GeneratorStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool GeneratorReady { get; set; }

    [ObservableProperty]
    public partial string MeterStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool MeterReady { get; set; }

    /// <summary>The meter link has dropped repeatedly: the status bar shows a USB warning.</summary>
    [ObservableProperty]
    public partial bool MeterUnstable { get; set; }

    [ObservableProperty]
    public partial string MeterUnstableTip { get; set; } = "";

    [ObservableProperty]
    public partial string DisplayStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool DisplayReady { get; set; }

    public string Version => AppPaths.DisplayVersion;

    /// <summary>This build's version, for the update check.</summary>
    public Version CurrentVersion => typeof(MainViewModel).Assembly.GetName().Version ?? new Version(0, 0, 0);

    /// <summary>Asks the main window to open a page in its own window.</summary>
    public event Action<PageViewModel>? OpenWindowRequested;

    [RelayCommand]
    private void OpenWindow(string title)
    {
        if (WindowPages.FirstOrDefault(p => p.Title == title) is not { } page) return;
        if (page == GeneratorPage || page == MeasurementOptionsPage) MeasurementOptionsPage.Reload();
        OpenWindowRequested?.Invoke(page);
    }

    [RelayCommand]
    private void ShowSection(string title)
    {
        if (Sections.FirstOrDefault(p => p.Title == title) is { } page) SelectedSection = page;
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        System.IO.Directory.CreateDirectory(AppPaths.DataDirectory);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = AppPaths.DataDirectory, UseShellExecute = true });
    }

    // Automation and Auto Cal work on an LG TV only, so they come and go with it. A batch that is
    // running keeps its page, so it can be stopped or resumed after the TV dropped out.
    private void RefreshAutomation()
    {
        Calibration.RefreshAutoCalAvailability();
        foreach (var lut in Sections.OfType<LutPageViewModel>()) lut.AutoCalAvailable = Calibration.AutoCalAvailable;
        bool live = Automation.IsLive, shown = Sections.Contains(Automation);
        if ((Calibration.AutoCalAvailable || live) != shown)
        {
            if (!shown) Sections.Insert(1, Automation);
            else
            {
                if (SelectedSection == Automation) SelectedSection = Calibration;
                Sections.Remove(Automation);
            }
        }
        // The other pages would take the meter or the screen from the batch.
        if (live && SelectedSection != Automation && SelectedSection != Calibration) SelectedSection = Automation;
        foreach (var page in Sections) page.IsAvailable = !live || page == Automation || page == Calibration;
    }

    private void RefreshStatus()
    {
        var generator = Generators.Current;
        GeneratorReady = generator?.IsConnected == true;
        GeneratorStatus = generator is null ? "No pattern generator" : generator.Info.DisplayName;
        MeterReady = Meters.Current is not null;
        MeterStatus = Meters.CurrentChoice?.Label ?? "No meter";
        MeterUnstable = Meters.Link.IsUnstable(DateTimeOffset.Now);
        MeterUnstableTip = Meters.Link.Describe(DateTimeOffset.Now);
        DisplayReady = Lg.IsConnected;
        DisplayStatus = Lg.Session is { } tv
            ? (tv.Name.Length > 0 ? tv.Name : tv.ModelName.Length > 0 ? tv.ModelName : "LG TV")
              + (tv.ModelName.Length > 0 && tv.Name.Length > 0 && tv.Name != tv.ModelName ? " (" + tv.ModelName + ")" : "")
              + (Lg.CalibrationModeActive ? " · calibration mode" : "")
            : "No TV control";
    }
}

internal static class Icons
{
    public const string Monitor = "M3 4h18v12H3z M8 20h8 M12 16v4";
    public const string Grid = "M4 4h7v7H4z M13 4h7v7h-7z M4 13h7v7H4z M13 13h7v7h-7z";
    public const string Target = "M12 3a9 9 0 1 0 0 18a9 9 0 0 0 0-18z M12 8a4 4 0 1 0 0 8a4 4 0 0 0 0-8z M12 1v4 M12 19v4 M1 12h4 M19 12h4";
    public const string Cube = "M12 2l9 5v10l-9 5l-9-5V7z M12 12l9-5 M12 12v10 M12 12L3 7";
    public const string Document = "M6 2h9l5 5v15H6z M15 2v5h5 M9 13h8 M9 17h8";
    public const string Probe = "M9 2h6v8a3 3 0 0 1-6 0z M12 13v5 M8 22h8 M12 18v4";
    public const string Tv = "M2 5h20v12H2z M8 21h8 M7 9h6 M7 12h4";
    public const string Folder = "M3 6h7l2 2h9v11H3z";
    public const string Gear = "M12 8a4 4 0 1 0 0 8a4 4 0 0 0 0-8z M12 2v3 M12 19v3 M2 12h3 M19 12h3 M4.9 4.9l2.1 2.1 M17 17l2.1 2.1 M4.9 19.1L7 17 M17 7l2.1-2.1";
}
