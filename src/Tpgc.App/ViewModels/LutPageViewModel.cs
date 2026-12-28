using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Controls;
using Tpgc.App.Services;
using Tpgc.Calibration.Lut;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Color;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;
using Tpgc.Core.Settings;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>A drop-down choice of the 3D LUT workspace.</summary>
public sealed record LutChoice(string Label, string Key)
{
    public override string ToString() => Label;
}

/// <summary>
/// The 3D LUT workspace: choose a profiling series, measure it, solve a corrective 3D LUT, and
/// manage the solved and imported LUTs (view, convert, delete, send to madVR, upload to an LG TV).
/// </summary>
public partial class LutPageViewModel : PageViewModel
{
    private readonly GeneratorService _generators;
    private readonly MeterService _meters;
    private readonly AppSettings _settings;
    private readonly LgService? _lg;
    private readonly CustomSeriesStore _customStore;
    private readonly string _prefsPath;
    private CancellationTokenSource? _run;
    private Prefs _prefs = new();

    /// <summary>Creates the workspace.</summary>
    /// <param name="generators">The pattern generators.</param>
    /// <param name="meters">The meter in use (connected on the Calibration tab).</param>
    /// <param name="settings">Application settings: signal mode, targets, patch size and settle time.</param>
    /// <param name="lg">The LG TV connection, for the 3D LUT AutoCal upload; null leaves it out.</param>
    /// <param name="dataDirectory">Data folder: LUTs go to "luts", custom series to "lut-series.json".</param>
    public LutPageViewModel(GeneratorService generators, MeterService meters, AppSettings settings, LgService? lg, string dataDirectory)
    {
        _generators = generators;
        _meters = meters;
        _settings = settings;
        _lg = lg;
        Library = new LutLibrary(Path.Combine(dataDirectory, "luts"));
        _customStore = new CustomSeriesStore(Path.Combine(dataDirectory, "lut-series.json"));
        _prefsPath = Path.Combine(dataDirectory, "lut-workspace.json");
        LoadPrefs();
        foreach (var c in _customStore.Load()) CustomSeries.Add(c);
        MarkerSize = _prefs.MarkerSize is >= 0.2 and <= 5 ? _prefs.MarkerSize : 1;
        RefreshLibrary();
        // Open on the newest solved cube, so the viewer is not an empty cage.
        if (Luts.FirstOrDefault(r => r.IsCube) is { } newest) ViewSolved(newest.Name);
        _generators.Changed += () => Dispatcher.UIThread.Post(RefreshCommands);
        _meters.Changed += () => Dispatcher.UIThread.Post(RefreshCommands);
    }

    public override string Title => "3D LUT";
    public override string Icon => Icons.Cube;

    /// <summary>The LUT folder.</summary>
    public LutLibrary Library { get; }

    /// <summary>Set by the view: asks for a file to open. Arguments: title, patterns. Returns the path or null.</summary>
    public Func<string, string[], Task<string?>>? PickOpenFile { get; set; }

    /// <summary>Loads a profiling series into the Calibration charts and thumbnails; returns an error, or null.</summary>
    public Func<MeasurementSeries, string, string?>? LoadIntoCalibration { get; set; }

    /// <summary>Set by the view: asks where to save. Arguments: suggested name, extension. Returns the path or null.</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BuildCommand), nameof(OpenSelectSeriesCommand), nameof(OpenAutoCalCommand))]
    public partial bool IsBusy { get; set; }

    // ---- Signal from the Calibration targets ----

    private SignalMode Signal => (_settings.CalibrationSignal ?? "sdr") switch
    {
        "hdr10" => SignalMode.Hdr10,
        "hlg" => SignalMode.Hlg,
        "dv" => SignalMode.DolbyVision,
        _ => SignalMode.Sdr,
    };

    private string SignalKey => Signal == SignalMode.Hdr10 ? "hdr10" : "sdr";

    /// <summary>True when the signal is HDR10, where only the matrix profile is offered.</summary>
    public bool HdrMatrixOnly => Signal == SignalMode.Hdr10;

    private TargetGamma Eotf => (_settings.TargetEotf ?? "") switch
    {
        "2.2" => TargetGamma.Gamma22,
        "2.4" => TargetGamma.Gamma24,
        "st2084" => TargetGamma.St2084,
        "srgb" => TargetGamma.Srgb,
        "hlg" => TargetGamma.Hlg,
        "bt1886" => TargetGamma.Bt1886,
        _ => Signal is SignalMode.Hdr10 or SignalMode.DolbyVision ? TargetGamma.St2084 : TargetGamma.Bt1886,
    };

    private SeriesOptions SignalOptions()
    {
        var (range, depth) = PatchFormat.For(_generators.Current, Signal);
        double peak = _settings.HdrMasteringPeakNits is >= 100 and <= 10000 ? _settings.HdrMasteringPeakNits : 1000;
        return new SeriesOptions
        {
            Signal = Signal,
            Gamma = Eotf,
            Range = range,
            BitDepth = depth,
            MaxLuminance = peak,
            WindowPercent = Math.Clamp(_settings.PatchWindowPercent, 1, 100),
            AplPercent = _settings.MeasurementAplPercent,
        };
    }

    // ---- Profiling series ----

    /// <summary>Custom lattice series.</summary>
    public ObservableCollection<CustomLatticeSeries> CustomSeries { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WorkspaceStatus), nameof(LoadedSeriesLabel), nameof(HasLoadedSeriesLabel), nameof(SelectedSeriesTip), nameof(BuildBlockedReason))]
    [NotifyCanExecuteChangedFor(nameof(BuildCommand))]
    public partial ProfilingSeries? SelectedSeries { get; set; }

    /// <summary>"Select a profiling series to begin." or "Selected: &lt;name&gt;".</summary>
    public string WorkspaceStatus => SelectedSeries is { } s
        ? $"Selected: {s.Name} ({s.PatchCount.ToString("N0", CultureInfo.InvariantCulture)} patches)"
        : "Select a profiling series to begin.";

    /// <summary>The name of a loaded custom series.</summary>
    public string LoadedSeriesLabel => SelectedSeries?.Custom is { } c ? "Custom series: " + c.Name : "";

    public bool HasLoadedSeriesLabel => LoadedSeriesLabel.Length > 0;

    /// <summary>Tooltip of the Select series button.</summary>
    public string SelectedSeriesTip => SelectedSeries is { } s ? "Selected: " + s.Name : "Choose the profiling series to measure";

    /// <summary>Profiling methods of the Select Series modal.</summary>
    public ObservableCollection<LutChoice> MethodChoices { get; } = [];

    /// <summary>Cube series for the lattice method: built-in cubes and custom lattices.</summary>
    public ObservableCollection<LutChoice> LatticeChoices { get; } = [];

    [ObservableProperty]
    public partial bool IsSelectOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLatticeMethod), nameof(SelectExplanation), nameof(SelectCount))]
    public partial LutChoice? SelectedMethod { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectCount))]
    public partial LutChoice? SelectedLattice { get; set; }

    public bool IsLatticeMethod => SelectedMethod?.Key == "lattice";

    public string SelectExplanation
    {
        get
        {
            var series = ResolveSelect();
            if (series is null) return "";
            if (series.Method == "matrix")
                return (HdrMatrixOnly ? "HDR10 offers the matrix profile only.\n\n" : "")
                    + "Matrix (5-point): white, red, green, blue and black.\n\nLoads a 5-patch series. Use Build 3D LUT to measure the patches and solve a corrective cube for download.";
            return series.Explanation;
        }
    }

    public string SelectCount
    {
        get
        {
            var series = ResolveSelect();
            if (series is null) return "";
            return series.Method == "matrix" ? "Profile measurements: 5 patches (matrix)" : series.PatchCount.ToString("N0", CultureInfo.InvariantCulture) + " patches";
        }
    }

    private IEnumerable<ProfilingSeries> LatticeSeriesList() =>
        ProfilingSeries.BuiltInCubes.Concat(CustomSeries.Select(ProfilingSeries.FromCustom));

    private ProfilingSeries? SeriesForKey(string key, string? latticeKey = null) => key switch
    {
        "matrix" => ProfilingSeries.Matrix,
        "skeleton" => ProfilingSeries.Skeleton,
        "hybrid3" => ProfilingSeries.Hybrid3,
        "hybrid5" => ProfilingSeries.Hybrid5,
        "hybrid9" => ProfilingSeries.Hybrid9,
        "lattice" => LatticeSeriesList().FirstOrDefault(s => s.Key == (latticeKey ?? "cube5")) ?? ProfilingSeries.BuiltInCubes[1],
        _ => null,
    };

    private ProfilingSeries? ResolveSelect() => SelectedMethod is { } m ? SeriesForKey(m.Key, SelectedLattice?.Key) : null;

    private static readonly LutChoice[] AllMethods =
    [
        new("Matrix (5-point): 5 patches, fastest", "matrix"),
        new("Skeleton (multi-level WRGB): 45 patches", "skeleton"),
        new("Hybrid 3³: 63 patches (recommended)", "hybrid3"),
        new("Hybrid 5³: 161 patches", "hybrid5"),
        new("Hybrid 9³: 765 patches", "hybrid9"),
        new("Lattice series: full N³ volume only", "lattice"),
    ];

    private void FillLatticeChoices(ObservableCollection<LutChoice> target)
    {
        var keep = target == LatticeChoices ? SelectedLattice?.Key : null;
        target.Clear();
        foreach (var s in LatticeSeriesList())
            target.Add(new LutChoice($"{s.Name} ({s.PatchCount.ToString("N0", CultureInfo.InvariantCulture)} patches)", s.Key));
        if (target == LatticeChoices)
            SelectedLattice = target.FirstOrDefault(c => c.Key == keep) ?? target.FirstOrDefault(c => c.Key == "cube5");
    }

    private bool CanStartMeterWork() => !IsBusy;

    /// <summary>Opens the Select 3D LUT Series modal.</summary>
    [RelayCommand(CanExecute = nameof(CanStartMeterWork))]
    private void OpenSelectSeries()
    {
        MethodChoices.Clear();
        foreach (var m in AllMethods.Where(m => !HdrMatrixOnly || m.Key == "matrix")) MethodChoices.Add(m);
        FillLatticeChoices(LatticeChoices);
        var last = HdrMatrixOnly ? "matrix" : _prefs.LastMethod ?? "hybrid3";
        SelectedMethod = MethodChoices.FirstOrDefault(m => m.Key == last) ?? MethodChoices.FirstOrDefault(m => m.Key == "hybrid3") ?? MethodChoices[0];
        OnPropertyChanged(nameof(SelectExplanation));
        IsSelectOpen = true;
    }

    [RelayCommand]
    private void CancelSelect() => IsSelectOpen = false;

    /// <summary>Loads the chosen series as the workspace's profiling series (nothing is measured yet).</summary>
    [RelayCommand]
    private void LoadSeries()
    {
        var series = ResolveSelect();
        if (series is null) return;
        _prefs.LastMethod = SelectedMethod?.Key;
        SavePrefs();
        SelectedSeries = series;
        IsSelectOpen = false;
        ErrorText = "";
        if (series.Method == "matrix")
        {
            StatusText = "Matrix 5-point series loaded. Use Build 3D LUT to measure and solve.";
            Tpgc.App.Services.Toasts.Show(StatusText);
            return;
        }
        StatusText = $"{series.Name} loaded ({series.PatchCount.ToString("N0", CultureInfo.InvariantCulture)} patches).";
        // As in the WebUI, the series also goes to the Calibration charts and thumbnails.
        if (LoadIntoCalibration is { } load)
        {
            var error = load(series.Build(SignalOptions()), series.Name);
            StatusText += error is null ? " It is also on the Calibration Color tab." : " Not loaded into Calibration: " + error;
        }
    }

    // ---- Custom series manager and lattice generator ----

    [ObservableProperty]
    public partial bool IsManagerOpen { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseCustomCommand), nameof(EditCustomCommand), nameof(DeleteCustomCommand), nameof(ExportCustomCommand))]
    public partial CustomLatticeSeries? SelectedCustom { get; set; }

    [RelayCommand]
    private void OpenCustomSeries() => IsManagerOpen = true;

    [RelayCommand]
    private void CloseCustomSeries() => IsManagerOpen = false;

    private bool HasSelectedCustom() => SelectedCustom is not null;

    [RelayCommand(CanExecute = nameof(HasSelectedCustom))]
    private void UseCustom()
    {
        if (SelectedCustom is not { } c) return;
        SelectedSeries = ProfilingSeries.FromCustom(c);
        IsManagerOpen = false;
        StatusText = $"{c.Name} loaded.";
    }

    [RelayCommand(CanExecute = nameof(HasSelectedCustom))]
    private void DeleteCustom()
    {
        if (SelectedCustom is not { } c) return;
        CustomSeries.Remove(c);
        if (SelectedSeries?.Custom?.Id == c.Id) SelectedSeries = null;
        SaveCustom();
    }

    /// <summary>Saves the selected custom series to a file that can be imported on another computer.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedCustom))]
    private async Task ExportCustomAsync()
    {
        if (SelectedCustom is not { } c) return;
        var safe = new string(c.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
        await SaveAsAsync(safe + ".json", ".json", path => File.WriteAllTextAsync(path, CustomSeriesStore.Export([c])));
    }

    /// <summary>Adds the series in a file to the custom list, each with a new identifier.</summary>
    [RelayCommand]
    private async Task ImportCustomAsync()
    {
        if (PickOpenFile is null) return;
        var path = await PickOpenFile("Import lattice series", ["*.json"]);
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            var imported = CustomSeriesStore.Import(await File.ReadAllTextAsync(path));
            var next = Math.Max(1001, CustomSeries.Count == 0 ? 1001 : CustomSeries.Max(x => x.Id) + 1);
            CustomLatticeSeries? last = null;
            foreach (var series in imported)
            {
                last = series with { Id = next++ };
                CustomSeries.Add(last);
            }
            SaveCustom();
            SelectedCustom = last;
            StatusText = imported.Count == 1 ? $"Imported {last!.Name}." : $"Imported {imported.Count} lattice series.";
            Tpgc.App.Services.Toasts.Show(StatusText);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ErrorText = "Could not import " + Path.GetFileName(path) + ": " + error.Message;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedCustom))]
    private void EditCustom()
    {
        if (SelectedCustom is not { } c) return;
        _editingId = c.Id;
        GenTitle = "Edit Lattice Series";
        GenName = c.Name;
        GenSize = c.Size;
        GenGreyPoints = c.GreyPoints;
        GenSkipBelow = (decimal)c.SkipBelowPercent;
        GenOrder = OrderChoices.First(o => o.Key == (c.Order == LatticeOrder.Grid ? "grid" : "spread"));
        GenSpacing = SpacingChoices.First(o => o.Key == (c.LightSpacing ? "light" : "signal"));
        GenReverse = c.Reverse;
        IsGeneratorOpen = true;
    }

    [RelayCommand]
    private void NewLattice()
    {
        _editingId = null;
        GenTitle = "Generate Lattice Series";
        GenName = "";
        GenSize = 9;
        GenGreyPoints = 0;
        GenSkipBelow = 0;
        GenOrder = OrderChoices[0];
        GenSpacing = SpacingChoices[0];
        GenReverse = false;
        IsGeneratorOpen = true;
    }

    private int? _editingId;

    public IReadOnlyList<LutChoice> OrderChoices { get; } = [new("Spread (thermal-safe)", "spread"), new("Grid order", "grid")];

    public IReadOnlyList<LutChoice> SpacingChoices { get; } = [new("Signal-uniform", "signal"), new("Light-uniform", "light")];

    [ObservableProperty]
    public partial bool IsGeneratorOpen { get; set; }

    [ObservableProperty]
    public partial string GenTitle { get; set; } = "Generate Lattice Series";

    [ObservableProperty]
    public partial string GenName { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GenCountText))]
    public partial decimal? GenSize { get; set; } = 9;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GenCountText))]
    public partial decimal? GenGreyPoints { get; set; } = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GenCountText))]
    public partial decimal? GenSkipBelow { get; set; } = 0;

    [ObservableProperty]
    public partial LutChoice? GenOrder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GenCountText))]
    public partial LutChoice? GenSpacing { get; set; }

    [ObservableProperty]
    public partial bool GenReverse { get; set; }

    private CustomLatticeSeries GeneratorSeries(int id)
    {
        int size = (int)Math.Clamp(GenSize ?? 9, 3, 50);
        return new CustomLatticeSeries
        {
            Id = id,
            Name = CustomSeriesStore.CleanName(GenName, size),
            Size = size,
            GreyPoints = (int)Math.Clamp(GenGreyPoints ?? 0, 0, 101),
            SkipBelowPercent = (double)Math.Clamp(GenSkipBelow ?? 0, 0, 50),
            Order = GenOrder?.Key == "grid" ? LatticeOrder.Grid : LatticeOrder.Spread,
            Reverse = GenReverse,
            LightSpacing = GenSpacing?.Key == "light",
            SignalMode = _settings.CalibrationSignal ?? "sdr",
        };
    }

    /// <summary>"N patches ≈ duration to measure", at the settle time plus 1.5 s a patch.</summary>
    public string GenCountText
    {
        get
        {
            int count = ProfilingSeries.LatticeCount(GeneratorSeries(0));
            double seconds = count * (Math.Clamp(_settings.SettleMilliseconds, 0, 30000) / 1000.0 + 1.5);
            var span = TimeSpan.FromSeconds(seconds);
            string duration = span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min" : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes} min" : $"{(int)seconds} s";
            return $"{count.ToString("N0", CultureInfo.InvariantCulture)} patches, about {duration} to measure";
        }
    }

    [RelayCommand]
    private void CancelGenerator() => IsGeneratorOpen = false;

    [RelayCommand]
    private void SaveGenerator()
    {
        int id = _editingId ?? Math.Max(1001, CustomSeries.Count == 0 ? 1001 : CustomSeries.Max(c => c.Id) + 1);
        var series = GeneratorSeries(id);
        var existing = CustomSeries.FirstOrDefault(c => c.Id == id);
        if (existing is not null) CustomSeries[CustomSeries.IndexOf(existing)] = series;
        else CustomSeries.Add(series);
        SaveCustom();
        IsGeneratorOpen = false;
        IsManagerOpen = false;
        SelectedSeries = ProfilingSeries.FromCustom(series);
        StatusText = "Lattice series saved.";
    }

    private void SaveCustom()
    {
        try
        {
            _customStore.Save(CustomSeries);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = "The custom series could not be saved: " + error.Message;
        }
    }

    // ---- Build 3D LUT ----

    [ObservableProperty]
    public partial bool IsBuildConfirmOpen { get; set; }

    [ObservableProperty]
    public partial string BuildConfirmText { get; set; } = "";


    /// <summary>Opens the Pattern Generator window (set by the main view model), as on the Calibration tab.</summary>
    public Action? OpenGeneratorWindow { get; set; }

    [RelayCommand]
    private void ChangePatchGenerator() => OpenGeneratorWindow?.Invoke();

    /// <summary>The running pattern generator, as the Calibration tab shows it.</summary>
    public string PatchGeneratorText => _generators.Current?.Info.DisplayName ?? "None running";

    public bool PatchGeneratorMissing => _generators.Current is null;

    [ObservableProperty]
    public partial bool CubeSize17 { get; set; }

    [ObservableProperty]
    public partial bool CubeSize33 { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeGreyscale { get; set; } = true;

    [ObservableProperty]
    public partial bool IsMeasuring { get; set; }

    partial void OnIsMeasuringChanged(bool value) =>
        MeasurementActivity.Shared.Set("lut", value, "3D LUT", () => _run?.Cancel());

    [ObservableProperty]
    public partial string MeasureCounter { get; set; } = "Starting meter...";

    [ObservableProperty]
    public partial double MeasurePercent { get; set; }

    [ObservableProperty]
    public partial CieChartData? MeasureCie { get; set; }

    /// <summary>The live cube of an Auto Cal's 3D LUT.</summary>
    public LutBuild LiveCube { get; } = new();

    [ObservableProperty]
    public partial bool IsSolving { get; set; }

    [ObservableProperty]
    public partial string SolveMessage { get; set; } = "Starting solve...";

    [ObservableProperty]
    public partial double SolvePercent { get; set; } = 8;

    [ObservableProperty]
    public partial string SolveDetail { get; set; } = "";

    [ObservableProperty]
    public partial bool IsSolvedOpen { get; set; }

    [ObservableProperty]
    public partial string SolvedTitle { get; set; } = "3D LUT Solved";

    [ObservableProperty]
    public partial string SolvedName { get; set; } = "";

    [ObservableProperty]
    public partial string SolvedSummary { get; set; } = "";

    /// <summary>Why Build 3D LUT is unavailable, or empty.</summary>
    public string BuildBlockedReason =>
        SelectedSeries is null ? "Select a profiling series first."
        : _meters.Current is null ? "Connect the meter on the Calibration tab first."
        : _generators.Current is null ? "Start a pattern generator in Devices, Pattern Generator first."
        : _generators.Current is Tpgc.Generators.Manual.ManualPatternGenerator ? "Manual mode is for short checks. A 3D LUT needs hundreds of patches: choose a generator TPGC drives in Devices, Pattern Generator."
        : "";

    [ObservableProperty]
    public partial string BuildButtonText { get; set; } = "Build 3D LUT";

    private bool CanBuild() => !IsBusy && SelectedSeries is not null;

    private void RefreshCommands()
    {
        BuildCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(BuildBlockedReason));
        OnPropertyChanged(nameof(PatchGeneratorText));
        OnPropertyChanged(nameof(PatchGeneratorMissing));
        OnPropertyChanged(nameof(CanSendToMadVr));
        foreach (var row in Luts) row.Refresh();
    }

    /// <summary>Asks to confirm the build: patch source, export cube size and grey handling.</summary>
    [RelayCommand(CanExecute = nameof(CanBuild))]
    private void Build()
    {
        ErrorText = "";
        RefreshCommands();
        if (BuildBlockedReason is { Length: > 0 } reason)
        {
            ErrorText = reason;
            return;
        }
        var series = SelectedSeries!;
        int n = series.PatchCount;
        BuildConfirmText = $"Measure {n.ToString("N0", CultureInfo.InvariantCulture)} patches for \"{series.Name}\" ({SignalKey.ToUpperInvariant()}), then solve a corrective 3D LUT for download.\n\n"
            + "Nothing is uploaded to the display. When the solve finishes you can save a .cube or .3dl for host applications (Resolve, madVR and others). The LUT is also kept in the LUT library below.\n\n"
            + "Cube size only affects the export file, not the number of measurements. Larger cubes take longer to build after the readings finish.";
        int pref = _prefs.SolveCubeSize is 17 or 33 ? _prefs.SolveCubeSize : 33;
        CubeSize17 = pref == 17;
        CubeSize33 = pref != 17;
        IncludeGreyscale = true;
        IsBuildConfirmOpen = true;
    }

    [RelayCommand]
    private void CancelBuild() => IsBuildConfirmOpen = false;

    [RelayCommand]
    private void StopMeasure() => _run?.Cancel();

    /// <summary>Measures the series, then solves and saves the LUT.</summary>
    [RelayCommand]
    private async Task StartMeasurementAsync()
    {
        IsBuildConfirmOpen = false;
        int cubeSize = CubeSize17 ? 17 : 33;
        _prefs.SolveCubeSize = cubeSize;
        SavePrefs();
        if (BuildBlockedReason is { Length: > 0 } reason)
        {
            ErrorText = reason;
            return;
        }
        if (ConfirmTvPictureModeAsync is { } mode && !await mode(Signal, null)) return;
        var readings = await MeasureAsync(SelectedSeries!);
        if (readings is null) return;
        await SolveAndSaveAsync(readings, SelectedSeries!, cubeSize, IncludeGreyscale);
    }

    /// <summary>What the drift anchors of the last AutoCal measurement corrected, or null.</summary>
    private DriftSummary? _lastDrift;

    /// <summary>
    /// Measures a profiling series. Returns the readings, or null when the run did not complete.
    /// With <paramref name="driftAnchors"/> a volume profile also reads white/red/green/blue
    /// anchors (start, every 180 s or 40 patches, end) and the readings are drift corrected,
    /// as the PGenerator+ 3D LUT AutoCal worker does.
    /// </summary>
    private async Task<List<LutReading>?> MeasureAsync(ProfilingSeries profile, bool driftAnchors = false,
        Action<MeasurementSeries, SeriesProgress?>? live = null, CancellationToken cancellationToken = default, bool autoCal = false)
    {
        _lastDrift = null;
        if (_meters.Current is not { } meter || _generators.Current is null)
        {
            ErrorText = BuildBlockedReason;
            return null;
        }
        MeasurementSeries series;
        try
        {
            series = profile.Build(SignalOptions());
        }
        catch (ArgumentException error)
        {
            ErrorText = error.Message;
            return null;
        }
        IsBusy = true;
        BuildButtonText = "Building...";
        IsMeasuring = true;
        MeasurePercent = 0;
        MeasureCounter = $"Connecting to meter · patch 0 of {series.Steps.Count}";
        var space = RgbColorSpace.FromKey(LutSolveRequest.SanitizeTargetGamut(_settings.TargetGamut, SignalKey)) ?? RgbColorSpace.Bt709;
        if (_settings.SelectedWhite is { } white && space.Key != "p3dci")
            space = space.WithWhite(white);
        var points = new List<CiePoint>();
        MeasureCie = CieFor(space, points);
        _run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        live?.Invoke(series, null);
        if (autoCal)
        {
            LiveCube.Begin("Measuring the colours of the panel");
            LiveCube.Expect(series.Steps.Where(s => LutSolveRequest.TryParseTriplet(s.Name, out _, out _, out _)).DistinctBy(s => s.Name).Select(s =>
            {
                LutSolveRequest.TryParseTriplet(s.Name, out var r, out var g, out var b);
                return new LutBuildPoint(s.Name, r, g, b, false, false, null);
            }));
        }
        var progress = new Progress<SeriesProgress>(update =>
        {
            if (autoCal && update.Phase is SeriesPhase.ShowingPatch) LiveCube.Reading(update.Step.Name);
            if (autoCal && update.Reading is { } read) LiveCube.Done(read.Step.Name, null);
            int current = update.Index + (update.Phase == SeriesPhase.StepDone ? 1 : 0);
            MeasurePercent = 100.0 * current / update.Count;
            MeasureCounter = update.Phase == SeriesPhase.Inserting
                ? $"Pattern insertion before {update.Step.Name}"
                : $"{update.Step.Name} · patch {Math.Max(1, current)} of {update.Count}";
            live?.Invoke(series, update);
            if (update.Reading is { } reading)
            {
                var m = reading.Measurement;
                double sum = m.X + m.Y + m.Z;
                if (sum > 0 && m.Y > 0)
                {
                    LutSolveRequest.TryParseTriplet(reading.Step.Name, out var r, out var g, out var b);
                    var color = Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
                    points.Add(new CiePoint(reading.Step.Name, m.X / sum, m.Y / sum, m.X / sum, m.Y / sum, color));
                    MeasureCie = CieFor(space, points);
                }
            }
        });
        try
        {
            using var cover = _generators.Cover.Begin(PatchCoverage.Cover, () => _run?.Cancel());
            var runner = new SeriesRunner(_generators.Selected, meter);
            var schedule = driftAnchors && VolumeDrift.AppliesTo(profile.Method) ? AnchorSchedule() : null;
            // The Measurement Options apply here too: pattern delay, insertion rests, low-light averaging.
            var options = MeasurementRunOptions.From(_settings, Signal != SignalMode.Sdr, _meters.CurrentSettings?.CorrectionFile);
            if (autoCal) options = ForAutoCal(options);
            options = options with { Anchors = schedule };
            var result = await Task.Run(() => runner.RunAsync(series, options, progress, _run.Token));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (!result.Completed)
            {
                ErrorText = result.Error ?? (result.Cancelled ? $"Stopped after {result.Readings.Count} of {series.Steps.Count} patches." : "The measurement did not complete.");
                return null;
            }
            var readings = result.Readings.Select(r => new LutReading(r.Step.Name, r.Measurement.X, r.Measurement.Y, r.Measurement.Z)).ToList();
            if (schedule is null) return readings;
            var anchors = result.Anchors
                .Where(a => a.Readings.Count == 4)
                .Select(a => new DriftAnchor(a.At.TotalSeconds, Xyz(a.Readings[0]), Xyz(a.Readings[1]), Xyz(a.Readings[2]), Xyz(a.Readings[3])))
                .ToList();
            var (corrected, summary) = VolumeDrift.CorrectAll(
                readings.Select((r, i) => (r, result.Readings[i].At.TotalSeconds)).ToList(), anchors);
            _lastDrift = summary;
            return corrected;
        }
        catch (Exception error)
        {
            ErrorText = error.Message;
            return null;
        }
        finally
        {
            _run?.Dispose();
            _run = null;
            IsMeasuring = false;
            IsBusy = false;
            BuildButtonText = "Build 3D LUT";
        }
    }

    private static double[] Xyz(Measurement m) => [m.X, m.Y, m.Z];

    /// <summary>
    /// Drift anchors: 100% white, red, green and blue patches in the signal settings of the series,
    /// built on their own (as the reference reads separate anchor patches), whatever the series holds.
    /// </summary>
    private DriftAnchorSchedule AnchorSchedule()
    {
        var anchors = SeriesBuilder.BuildPoints(SignalOptions(), [(1, 1, 1), (1, 0, 0), (0, 1, 0), (0, 0, 1)], "Drift anchors");
        string[] names = ["Drift anchor W", "Drift anchor R", "Drift anchor G", "Drift anchor B"];
        return new DriftAnchorSchedule(
            anchors.Steps.Select((s, i) => s with { Name = names[i], IsWhiteReference = false, IsBlackReference = false }).ToList(),
            TimeSpan.FromSeconds(VolumeDrift.IntervalSeconds), VolumeDrift.IntervalPatches) { VerifyWrgb = true };
    }

    private static CieChartData CieFor(RgbColorSpace space, List<CiePoint> points) => new()
    {
        Gamut = [new Point(space.Red.X, space.Red.Y), new Point(space.Green.X, space.Green.Y), new Point(space.Blue.X, space.Blue.Y)],
        GamutName = space.Label,
        WhitePoint = new Point(space.White.X, space.White.Y),
        Points = points.ToList(),
    };

    /// <summary>The solve request for readings of a profiling series with the current targets.</summary>
    internal LutSolveRequest RequestFor(IReadOnlyList<LutReading> readings, ProfilingSeries profile, int cubeSize, bool includeGreyscale, bool solveOnly = true)
    {
        bool hdr = SignalKey == "hdr10";
        return new LutSolveRequest
        {
            Readings = readings,
            SignalMode = SignalKey,
            TargetWhite = _settings.SelectedWhite,
            TargetGamut = _settings.TargetGamut ?? "auto",
            TargetGamma = _settings.TargetEotf ?? "",
            DisplayType = _settings.MeterDisplayType ?? "",
            Method = hdr ? "matrix" : profile.Method,
            CubeSize = cubeSize,
            IncludeGreyscale = solveOnly ? includeGreyscale : false,
            // As PGenerator+: a LUT built on its own asks for the blend, an Auto Cal leaves it to the solver.
            MidSatMatrixBlend = solveOnly ? !hdr : null,
            MatrixOnly = hdr,
            SolveOnly = solveOnly,
            // An AutoCal for an older LG set leaves the near-neutral nodes to the greyscale stage.
            NeutralNeighborhoodIdentity = !solveOnly && _lg?.Session?.Generation.LegacyNeutralGuard == true,
            // The Targets card's manual white and black levels (null follows the measurement), as the greyscale stage uses.
            TargetWhiteLuminance = _settings.TargetWhiteNits is > 0 ? _settings.TargetWhiteNits : null,
            TargetBlackLuminance = _settings.TargetBlackNits is >= 0 ? _settings.TargetBlackNits : null,
        };
    }

    private async Task<LutSolveResult?> RunSolveAsync(LutSolveRequest request, int profileCount)
    {
        IsBusy = true;
        IsSolving = true;
        SolveMessage = $"Building {request.NormalizedCubeSize}³ export cube...";
        SolvePercent = 8;
        SolveDetail = $"{request.NormalizedCubeSize}³ export · {profileCount} profile patches";
        var progress = new Progress<LutSolveProgress>(p =>
        {
            SolveMessage = p.Message;
            SolvePercent = Math.Max(8, Math.Min(100, p.Percent));
            SolveDetail = $"{request.NormalizedCubeSize}³ export · {profileCount} profile nodes · {Math.Round(Math.Min(100, p.Percent))}%";
        });
        try
        {
            return await Task.Run(() => LutSolver.Solve(request, progress));
        }
        catch (LutSolveException error)
        {
            ErrorText = error.Message;
            return null;
        }
        catch (Exception error)
        {
            ErrorText = "LUT solve failed: " + error.Message;
            return null;
        }
        finally
        {
            IsSolving = false;
            IsBusy = false;
        }
    }

    /// <summary>Solves the readings, saves the LUT to the library and shows the solved modal.</summary>
    internal async Task<string?> SolveAndSaveAsync(IReadOnlyList<LutReading> readings, ProfilingSeries profile, int cubeSize, bool includeGreyscale)
    {
        var usable = readings.Where(r => LutSolveRequest.TryParseTriplet(r.Name, out _, out _, out _) && double.IsFinite(r.Y)).ToList();
        if (usable.Count < 5)
        {
            ErrorText = "Measure the series first (the W/R/G/B/K corners at minimum).";
            return null;
        }
        var request = RequestFor(usable, profile, cubeSize, includeGreyscale);
        var result = await RunSolveAsync(request, usable.Count);
        if (result is null) return null;
        try
        {
            var export = Library.Export(result);
            var how = result.Report.Describe();
            StatusText = "3D LUT solved: " + how;
            RefreshLibrary();
            ViewSolved(export.CubeName);
            int size = result.CubeSize;
            SolvedName = export.CubeName;
            SolvedSummary = $"{size}³ export ({(size * size * size).ToString("N0", CultureInfo.InvariantCulture)} nodes) · {how}\n\nChoose a download format. The LUT also stays under Solved LUTs in the LUT Tools.";
            SolvedTitle = "3D LUT Solved";
            IsSolvedOpen = true;
            return export.CubeName;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = "The LUT could not be saved: " + error.Message;
            return null;
        }
    }

    [RelayCommand]
    private void CloseSolved() => IsSolvedOpen = false;

    [RelayCommand]
    private Task SolvedDownloadCubeAsync() => DownloadCubeAsync(SolvedName);

    [RelayCommand]
    private Task SolvedDownload3dlAsync() => Download3dlAsync(SolvedName);

    [RelayCommand]
    private void SolvedView3d()
    {
        ViewSolved(SolvedName);
        IsSolvedOpen = false;
    }

    // ---- Preferences ----

    private sealed class Prefs
    {
        public int SolveCubeSize { get; set; } = 33;
        public int AutoCalCubeSize { get; set; } = 17;
        public double MarkerSize { get; set; } = 1;
        public string? LastMethod { get; set; }
        public string? LastAutoCalMethod { get; set; }
    }

    private void LoadPrefs()
    {
        try
        {
            if (File.Exists(_prefsPath)) _prefs = JsonSerializer.Deserialize<Prefs>(File.ReadAllText(_prefsPath)) ?? new Prefs();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            _prefs = new Prefs();
        }
    }

    private void SavePrefs()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_prefsPath)!);
            File.WriteAllText(_prefsPath, JsonSerializer.Serialize(_prefs));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Preferences are a convenience; the workspace works without them.
        }
    }
}
