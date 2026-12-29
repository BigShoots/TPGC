using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Profiling;
using Tpgc.Calibration.Runner;
using Tpgc.Core.Meters;
using Tpgc.Core.Settings;
using Tpgc.Generators.PGenerator;
using Tpgc.Meters;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The Display Profiling workspace: generate a targen patch set, measure it through the pattern
/// generator and meter, build an ICC profile with ArgyllCMS colprof (with VCGT, applycal or MHC2
/// calibration), self-check it with profcheck, and manage the profile history.
/// </summary>
public partial class DisplayProfilingPageViewModel : PageViewModel
{
    private readonly GeneratorService _generators;
    private readonly MeterService _meters;
    private readonly AppSettings _settings;
    private readonly SettingsStore? _store;
    private readonly string _prefsPath;
    private readonly string _lutDirectory;
    private Prefs _prefs = new();
    private CancellationTokenSource? _run;
    private IDisposable? _corrections;
    private bool _loading;
    private bool _applyingPreset;

    /// <summary>Creates the workspace.</summary>
    /// <param name="generators">The pattern generators: patches are shown on the selected one.</param>
    /// <param name="meters">The meter in use (connected on the Calibration tab).</param>
    /// <param name="settings">Application settings: patch size, settle time, display type, correction and HDR peak.</param>
    /// <param name="dataDirectory">Data folder: profiles go to "icc-profiles", converted LUTs to "luts", preferences to "display-profiler.json".</param>
    /// <param name="store">Saves the settings when the patch size is changed here; null leaves them unsaved.</param>
    public DisplayProfilingPageViewModel(GeneratorService generators, MeterService meters, AppSettings settings, string dataDirectory, SettingsStore? store = null)
    {
        _generators = generators;
        _meters = meters;
        _settings = settings;
        _store = store;
        Library = new IccProfileLibrary(Path.Combine(dataDirectory, "icc-profiles"));
        _lutDirectory = Path.Combine(dataDirectory, "luts");
        _prefsPath = Path.Combine(dataDirectory, "display-profiler.json");

        _loading = true;
        LoadPrefs();
        ApplyPrefs();
        _loading = false;
        RefreshProfiles();
        RefreshReuse();
        _generators.Changed += () => Dispatcher.UIThread.Post(OnServicesChanged);
        _meters.Changed += () => Dispatcher.UIThread.Post(OnServicesChanged);
    }

    public override string Title => "Display Profiling";
    public override string Icon => Icons.Document;

    /// <summary>The profile folder.</summary>
    public IccProfileLibrary Library { get; }

    /// <summary>Set by the view: asks where to save. Arguments: suggested name, extension. Returns the path or null.</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    /// <summary>Opens a folder in the system file manager. Replaceable for tests.</summary>
    public Action<string> OpenFolderAction { get; set; } = folder =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = folder, UseShellExecute = true });

    /// <summary>Runs the ArgyllCMS tools; null when they are not installed. Replaceable for tests.</summary>
    public Func<IArgyllRunner?> RunnerFactory { get; set; } = () => AppPaths.ArgyllDirectory is { } folder ? new ProcessArgyllRunner(folder) : null;

    /// <summary>Opens the Pattern Generator window (set by the main view model), as on the Calibration tab.</summary>
    public Action? OpenGeneratorWindow { get; set; }

    [RelayCommand]
    private void ChangePatchGenerator() => OpenGeneratorWindow?.Invoke();

    /// <summary>The running pattern generator, as the Calibration tab shows it.</summary>
    public string PatchGeneratorText => _generators.Current?.Info.DisplayName ?? "None running";

    public bool PatchGeneratorMissing => _generators.Current is null;

    /// <summary>The Calibration tab, whose display type and meter profile apply to profiling readings too.</summary>
    public CalibrationPageViewModel? Calibration { get; set; }

    private void OnServicesChanged()
    {
        OnPropertyChanged(nameof(PatchGeneratorText));
        OnPropertyChanged(nameof(PatchGeneratorMissing));
        OnPropertyChanged(nameof(GeneratorStatus));
        OnPropertyChanged(nameof(MeterStatus));
        OnPropertyChanged(nameof(RunSummary));
        RefreshReuse();
        RefreshCommands();
    }

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(StartBlockedReason));
        OnPropertyChanged(nameof(HasStartBlockedReason));
        StartCommand.NotifyCanExecuteChanged();
        RebuildCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        SelfCheckCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
        MakeCubeCommand.NotifyCanExecuteChanged();
        DeleteProfileCommand.NotifyCanExecuteChanged();
        InstallProfileCommand.NotifyCanExecuteChanged();
        InstallReportCommand.NotifyCanExecuteChanged();
        FineTuneCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(InstallTip));
        OnPropertyChanged(nameof(FineTuneTip));
    }

    // ---- 1 Profile ----

    [ObservableProperty]
    public partial string ProfileName { get; set; } = "";

    public IReadOnlyList<IccCategory> Categories => IccCatalog.Categories;

    [ObservableProperty]
    public partial IccCategory SelectedCategory { get; set; } = IccCatalog.Categories[0];

    /// <summary>The category explanation for the help tooltip and text.</summary>
    public string CategoryHelp => SelectedCategory.Help;

    public string CategoryDescription => SelectedCategory.Description;

    /// <summary>Models offered for the category: MHC2 categories need matrix and tone-curve tags.</summary>
    public ObservableCollection<IccModel> ModelChoices { get; } = [];

    [ObservableProperty]
    public partial IccModel SelectedModel { get; set; } = IccCatalog.Models[0];

    public string ModelNote => ModelOrDefault.Note;

    /// <summary>The selected model; a drop-down briefly clears it while its list is refilled.</summary>
    private IccModel ModelOrDefault => SelectedModel ?? IccCatalog.Models[0];

    private IccChoice CalibrationOrDefault => SelectedCalibration ?? IccCatalog.CalibrationModes[2];

    public IReadOnlyList<IccChoice> TransferChoices => IccCatalog.TargetTransfers;

    [ObservableProperty]
    public partial IccChoice SelectedTransfer { get; set; } = IccCatalog.TargetTransfers[0];

    public string TransferNote => SelectedTransfer.Note;

    /// <summary>The target curve is shown for SDR categories that calibrate.</summary>
    public bool ShowTransfer => !SelectedCategory.Hdr && CalibrationOrDefault.Key != "none";

    public IReadOnlyList<IccChoice> B2aChoices => IccCatalog.B2aGrids;

    [ObservableProperty]
    public partial IccChoice SelectedB2a { get; set; } = IccCatalog.B2aGrids[1];

    /// <summary>The B2A grid is shown for HDR categories with a cLUT model.</summary>
    public bool ShowB2a => SelectedCategory.Hdr && ModelOrDefault.IsClut;

    public IReadOnlyList<IccChoice> ResolutionChoices => IccCatalog.TableResolutions;

    [ObservableProperty]
    public partial IccChoice SelectedResolution { get; set; } = IccCatalog.TableResolutions[2];

    /// <summary>colprof -r in percent; null uses the ArgyllCMS default.</summary>
    [ObservableProperty]
    public partial decimal? Deviation { get; set; }

    /// <summary>Calibration modes offered: all three for every category.</summary>
    public ObservableCollection<IccChoice> CalibrationChoices { get; } = [];

    [ObservableProperty]
    public partial IccChoice SelectedCalibration { get; set; } = IccCatalog.CalibrationModes[0];

    public string CalibrationNote => SelectedCategory.Key == "windows-hdr"
        ? CalibrationOrDefault.Key switch
        {
            "vcgt" => "The MHC2 tag corrects primaries, white and the PQ response measured through the Windows HDR path; the curves are also stored as a VCGT.",
            "profile" => "The MHC2 tag corrects primaries, white and the PQ response measured through the Windows HDR path; no VCGT is written.",
            _ => "No calibration: the MHC2 transform stays identity with the measured luminance metadata.",
        } + (ModelOrDefault.IsClut ? $" A cLUT profile measures {Mhc2TailCount.ToString(CultureInfo.InvariantCulture)} active-path patches after the characterization." : "")
        : SelectedCategory.Hdr
        ? CalibrationOrDefault.Key switch
        {
            "vcgt" => "PQ calibration curves (white point and PQ tracking) are stored in the profile's VCGT tag, which KWin applies"
                + (ModelOrDefault.IsClut ? "; the BToA table gets PQ input shapers." : "."),
            "profile" => ModelOrDefault.IsClut
                ? "The PQ calibration curves are carried in the PQ-shaped BToA output shapers of a calibrated cLUT model; no VCGT is written."
                : "The PQ calibration curves are folded into the profile with ArgyllCMS applycal; no VCGT is written.",
            _ => "No calibration: the profile describes the display as measured.",
        }
        : CalibrationOrDefault.Key switch
        {
            "vcgt" => SelectedCategory.Mhc2
                ? "The MHC2 tag corrects primaries, white and response; the curves are also stored as a VCGT for software that loads it."
                : "Calibration curves are stored in the profile's VCGT tag and loaded into the video card by the OS or a loader.",
            "profile" => SelectedCategory.Mhc2
                ? "The MHC2 tag corrects primaries, white and response; no VCGT is written."
                : "The calibration curves are folded into the profile with ArgyllCMS applycal; no VCGT is written.",
            _ => "No calibration: the profile describes the display as measured.",
        };

    [ObservableProperty]
    public partial bool IsIccFormatOpen { get; set; }

    public IReadOnlyList<IccChoice> VersionChoices => IccCatalog.IccVersions;

    [ObservableProperty]
    public partial IccChoice SelectedVersion { get; set; } = IccCatalog.IccVersions[0];

    private string EffectiveVersion => IccCatalog.EffectiveIccVersion(SelectedVersion.Key, SelectedCategory.Key);

    public string VersionNote => EffectiveVersion == "4.4"
        ? "This profile will be written as ICC v4.4 with a CICP tag."
        : "This profile will be written as ICC v2.2.";

    /// <summary>The CICP fields are shown when the profile is ICC v4.4.</summary>
    public bool ShowCicp => EffectiveVersion == "4.4";

    public IReadOnlyList<IccChoice> CicpPrimaryChoices => IccCatalog.CicpPrimaries;
    public IReadOnlyList<IccChoice> CicpTransferChoices => IccCatalog.CicpTransfers;
    public IReadOnlyList<IccChoice> CicpMatrixChoices => IccCatalog.CicpMatrices;
    public IReadOnlyList<IccChoice> CicpRangeChoices => IccCatalog.CicpRanges;

    [ObservableProperty]
    public partial IccChoice SelectedCicpPrimaries { get; set; } = IccCatalog.CicpPrimaries[0];

    [ObservableProperty]
    public partial IccChoice SelectedCicpTransfer { get; set; } = IccCatalog.CicpTransfers[4];

    [ObservableProperty]
    public partial IccChoice SelectedCicpMatrix { get; set; } = IccCatalog.CicpMatrices[0];

    [ObservableProperty]
    public partial IccChoice SelectedCicpRange { get; set; } = IccCatalog.CicpRanges[0];

    private static IccChoice Pick(IReadOnlyList<IccChoice> list, string? key) => list.FirstOrDefault(c => c.Key == key) ?? list[0];

    private Cicp CurrentCicp() => new(
        int.Parse(SelectedCicpPrimaries.Key, CultureInfo.InvariantCulture),
        int.Parse(SelectedCicpTransfer.Key, CultureInfo.InvariantCulture),
        int.Parse(SelectedCicpMatrix.Key, CultureInfo.InvariantCulture),
        int.Parse(SelectedCicpRange.Key, CultureInfo.InvariantCulture));

    private void SetCicp(Cicp cicp)
    {
        string S(int v) => v.ToString(CultureInfo.InvariantCulture);
        SelectedCicpPrimaries = Pick(CicpPrimaryChoices, S(cicp.ColourPrimaries));
        SelectedCicpTransfer = Pick(CicpTransferChoices, S(cicp.TransferCharacteristics));
        SelectedCicpMatrix = Pick(CicpMatrixChoices, S(cicp.MatrixCoefficients));
        SelectedCicpRange = Pick(CicpRangeChoices, S(cicp.FullRange));
    }

    partial void OnSelectedCategoryChanged(IccCategory value)
    {
        var model = SelectedModel;
        FillModels();
        SelectedModel = ModelChoices.FirstOrDefault(m => m.Key == model.Key) ?? ModelChoices.First(m => m.Key == "clut");
        var calibration = SelectedCalibration?.Key;
        FillCalibrationModes();
        if (!_loading)
        {
            // MHC2 categories calibrate through the MHC2 tag by default; the others through a VCGT.
            calibration = value.Mhc2 ? "profile" : calibration == "none" ? "none" : "vcgt";
            SetCicp(Cicp.DefaultFor(value.Key));
        }
        SelectedCalibration = Pick(CalibrationChoices, calibration);
        OnPropertyChanged(nameof(CategoryHelp));
        OnPropertyChanged(nameof(CategoryDescription));
        NotifyProfileShape();
        RefreshReuse();
    }

    private void FillModels()
    {
        ModelChoices.Clear();
        foreach (var m in IccCatalog.Models.Where(m => !SelectedCategory.Mhc2 || m.Mhc2)) ModelChoices.Add(m);
    }

    private void FillCalibrationModes()
    {
        CalibrationChoices.Clear();
        foreach (var c in IccCatalog.CalibrationModes) CalibrationChoices.Add(c);
    }

    partial void OnSelectedModelChanged(IccModel value)
    {
        if (value is null) return;
        OnPropertyChanged(nameof(ModelNote));
        OnPropertyChanged(nameof(CalibrationNote));
        // A model of the other family switches the patch presets.
        FillPresets();
        if (!_loading && SelectedPreset?.Key is { } preset && preset != "custom") ApplyPreset(preset);
        else SelectMatchingPreset();
        NotifyProfileShape();
    }

    partial void OnSelectedCalibrationChanged(IccChoice value)
    {
        if (value is null) return;
        OnPropertyChanged(nameof(CalibrationNote));
        NotifyProfileShape();
    }

    partial void OnSelectedTransferChanged(IccChoice value) => OnPropertyChanged(nameof(TransferNote));

    partial void OnSelectedVersionChanged(IccChoice value) => NotifyProfileShape();

    partial void OnSelectedResolutionChanged(IccChoice value) => NotifyProfileShape();

    private void NotifyProfileShape()
    {
        OnPropertyChanged(nameof(GeneratorStatus));
        OnPropertyChanged(nameof(ShowTransfer));
        OnPropertyChanged(nameof(ShowB2a));
        OnPropertyChanged(nameof(ShowCicp));
        OnPropertyChanged(nameof(VersionNote));
        OnPropertyChanged(nameof(CalibrationNote));
        OnPropertyChanged(nameof(RunSummary));
        OnPropertyChanged(nameof(RebuildText));
        RefreshCommands();
    }

    // ---- 2 Patch generator ----

    /// <summary>The generator the patches are shown on.</summary>
    public string GeneratorStatus => _generators.Current is not null
        ? $"The {(SelectedCategory.Hdr ? "HDR10" : "SDR")} signal is sent with each patch at full range."
        : "No pattern generator is running. Start one in Devices, Pattern Generator (Change...).";

    public bool HasGenerator => _generators.Current is not null;

    public string CorrectionNote =>
        "Profile builds measure the uncorrected display path: for the run, TPGC sets the Correction LUT aside and the built-in generator stops applying the display's colour profile, then both are restored. Turn off any MHC2 calibration or 3D LUT outside TPGC (on a PGenerator, madVR or the TV) yourself.";

    /// <summary>
    /// The measurement patch size every workspace shares (set in the Patches and timing panel), as the
    /// profiling key: a window percentage ("10") or an APL preset ("apl_18").
    /// </summary>
    public IccChoice SelectedPatchSize
    {
        get
        {
            var key = _settings.PatchAplPreset > 0
                ? "apl_" + _settings.PatchAplPreset.ToString(CultureInfo.InvariantCulture)
                : Math.Clamp(_settings.PatchWindowPercent, 1, 100).ToString(CultureInfo.InvariantCulture);
            return IccCatalog.PatchSizes.FirstOrDefault(c => c.Key == key) ?? new IccChoice(key, key + "% Window");
        }
    }

    /// <summary>The shared patch size, pattern delay and meter delay, shown in this workspace's side pane.</summary>
    public MeasurementOptionsViewModel? PatchTiming
    {
        get => _patchTiming;
        set
        {
            if (_patchTiming is not null) _patchTiming.PropertyChanged -= OnPatchTimingChanged;
            _patchTiming = value;
            if (_patchTiming is not null) _patchTiming.PropertyChanged += OnPatchTimingChanged;
        }
    }

    private MeasurementOptionsViewModel? _patchTiming;

    private void OnPatchTimingChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(SelectedPatchSize));
        OnPropertyChanged(nameof(RunSummary));
        RefreshReuse();
    }

    /// <summary>Seconds to wait before the first patch, for switching the display input.</summary>
    [ObservableProperty]
    public partial decimal InputDelaySeconds { get; set; }

    // ---- 3 Profiling test targets ----

    public ObservableCollection<IccChoice> PresetChoices { get; } = [];

    [ObservableProperty]
    public partial IccChoice? SelectedPreset { get; set; }

    [ObservableProperty]
    public partial bool IsTargetOptionsOpen { get; set; }

    [ObservableProperty]
    public partial decimal PatchCount { get; set; } = 425;

    [ObservableProperty]
    public partial decimal WhitePatches { get; set; } = 4;

    [ObservableProperty]
    public partial decimal BlackPatches { get; set; } = 4;

    [ObservableProperty]
    public partial decimal GreySteps { get; set; } = 49;

    [ObservableProperty]
    public partial decimal SingleChannelSteps { get; set; } = 17;

    [ObservableProperty]
    public partial decimal CubeSteps { get; set; }

    [ObservableProperty]
    public partial decimal CubeSurfaceSteps { get; set; }

    [ObservableProperty]
    public partial decimal BccSteps { get; set; }

    [ObservableProperty]
    public partial double NeutralEmphasisPercent { get; set; } = 50;

    [ObservableProperty]
    public partial double DarkEmphasisPercent { get; set; } = 20;

    [ObservableProperty]
    public partial bool GoodOptimization { get; set; } = true;

    /// <summary>"None" plus every stored profile, for targen -c.</summary>
    public ObservableCollection<IccChoice> PreconditionChoices { get; } = [];

    [ObservableProperty]
    public partial IccChoice? SelectedPrecondition { get; set; }

    [ObservableProperty]
    public partial bool AutoPrecondition { get; set; } = true;

    /// <summary>The auto pre-read applies only without a chosen pre-conditioning profile.</summary>
    public bool AutoPreconditionEnabled => string.IsNullOrEmpty(SelectedPrecondition?.Key);

    public string PatchCountLabel => "Total patches: " + ((int)PatchCount).ToString(CultureInfo.InvariantCulture);

    public string GreyStepsNote => $"({CurrentPatchSettings().NeutralPatchCount.ToString(CultureInfo.InvariantCulture)} final patches)";

    public string NeutralEmphasisLabel => string.Create(CultureInfo.InvariantCulture, $"Neutral axis concentration: {NeutralEmphasisPercent:0}%");

    public string DarkEmphasisLabel => string.Create(CultureInfo.InvariantCulture, $"Dark region concentration: {DarkEmphasisPercent:0}%");

    private string Family => ModelOrDefault.IsClut ? "clut" : "matrix";

    private static readonly int Mhc2TailCount = Mhc2ActivePath.BaseTailSteps().Count;

    /// <summary>Patches added to the targen set: the HDR metadata white and, for a Windows HDR cLUT, the active-path MHC2 tail.</summary>
    private int ExtraPatches => (SelectedCategory.Key == "windows-hdr" ? 1 : 0)
        + (Mhc2ActivePath.WantsBaseTail(SelectedCategory, ModelOrDefault) ? Mhc2TailCount : 0);

    /// <summary>The targen settings of the form.</summary>
    public PatchSetSettings CurrentPatchSettings() => new PatchSetSettings
    {
        PatchCount = (int)PatchCount,
        WhitePatches = (int)WhitePatches,
        BlackPatches = (int)BlackPatches,
        GreySteps = (int)GreySteps,
        SingleChannelSteps = (int)SingleChannelSteps,
        CubeSteps = (int)CubeSteps,
        CubeSurfaceSteps = (int)CubeSurfaceSteps,
        BccSteps = (int)BccSteps,
        NeutralEmphasis = Math.Round(NeutralEmphasisPercent) / 100,
        DarkEmphasis = Math.Round(DarkEmphasisPercent) / 100,
        GoodOptimization = GoodOptimization,
        PreconditionProfile = SelectedPrecondition?.Key ?? "",
        AutoPrecondition = AutoPrecondition,
    }.Clamped();

    private void FillPresets()
    {
        var keep = SelectedPreset?.Key;
        _applyingPreset = true;
        PresetChoices.Clear();
        foreach (var name in PatchSetSettings.PresetNames)
            PresetChoices.Add(new IccChoice(name, PatchSetSettings.PresetLabel(Family, name, ExtraPatches, (int)PatchCount + ExtraPatches)));
        SelectedPreset = PresetChoices.FirstOrDefault(c => c.Key == keep) ?? PresetChoices[1];
        _applyingPreset = false;
    }

    partial void OnSelectedPresetChanged(IccChoice? value)
    {
        if (_applyingPreset || _loading || value is null || value.Key == "custom") return;
        ApplyPreset(value.Key);
    }

    private void ApplyPreset(string name)
    {
        if (PatchSetSettings.Preset(Family, name) is not { } p) return;
        _applyingPreset = true;
        PatchCount = p.PatchCount;
        WhitePatches = p.WhitePatches;
        BlackPatches = p.BlackPatches;
        GreySteps = p.GreySteps;
        SingleChannelSteps = p.SingleChannelSteps;
        CubeSteps = p.CubeSteps;
        CubeSurfaceSteps = p.CubeSurfaceSteps;
        BccSteps = p.BccSteps;
        NeutralEmphasisPercent = p.NeutralEmphasis * 100;
        DarkEmphasisPercent = p.DarkEmphasis * 100;
        GoodOptimization = p.GoodOptimization;
        AutoPrecondition = p.AutoPrecondition;
        SelectedResolution = Pick(ResolutionChoices, PatchSetSettings.PresetTableResolution(Family, name));
        _applyingPreset = false;
        SelectMatchingPreset();
    }

    /// <summary>Selects the preset the fields match, or Custom, and refreshes the live labels.</summary>
    private void SelectMatchingPreset()
    {
        if (PresetChoices.Count == 0) return;
        var match = CurrentPatchSettings().MatchingPreset(Family);
        bool was = _applyingPreset;
        _applyingPreset = true;
        for (int i = 0; i < PresetChoices.Count; i++)
        {
            var name = PresetChoices[i].Key;
            var label = PatchSetSettings.PresetLabel(Family, name, ExtraPatches, (int)PatchCount + ExtraPatches);
            if (PresetChoices[i].Label != label) PresetChoices[i] = new IccChoice(name, label);
        }
        SelectedPreset = PresetChoices.FirstOrDefault(c => c.Key == match) ?? PresetChoices[^1];
        _applyingPreset = was;
        OnPropertyChanged(nameof(PatchCountLabel));
        OnPropertyChanged(nameof(GreyStepsNote));
        OnPropertyChanged(nameof(NeutralEmphasisLabel));
        OnPropertyChanged(nameof(DarkEmphasisLabel));
        OnPropertyChanged(nameof(RunSummary));
        RefreshCommands();
    }

    private void TargetsEdited()
    {
        if (_applyingPreset || _loading) return;
        SelectMatchingPreset();
    }

    partial void OnPatchCountChanged(decimal value)
    {
        OnPropertyChanged(nameof(PatchCountSlider));
        TargetsEdited();
    }

    /// <summary>The total patch count for the slider, which works in doubles.</summary>
    public double PatchCountSlider
    {
        get => (double)PatchCount;
        set => PatchCount = (decimal)Math.Round(value);
    }
    partial void OnWhitePatchesChanged(decimal value) => TargetsEdited();
    partial void OnBlackPatchesChanged(decimal value) => TargetsEdited();
    partial void OnGreyStepsChanged(decimal value) => TargetsEdited();
    partial void OnSingleChannelStepsChanged(decimal value) => TargetsEdited();
    partial void OnCubeStepsChanged(decimal value) => TargetsEdited();
    partial void OnCubeSurfaceStepsChanged(decimal value) => TargetsEdited();
    partial void OnBccStepsChanged(decimal value) => TargetsEdited();
    partial void OnNeutralEmphasisPercentChanged(double value) => TargetsEdited();
    partial void OnDarkEmphasisPercentChanged(double value) => TargetsEdited();
    partial void OnGoodOptimizationChanged(bool value) => TargetsEdited();
    partial void OnAutoPreconditionChanged(bool value)
    {
        TargetsEdited();
        OnPropertyChanged(nameof(RunSummary));
    }

    partial void OnSelectedPreconditionChanged(IccChoice? value)
    {
        OnPropertyChanged(nameof(AutoPreconditionEnabled));
        OnPropertyChanged(nameof(RunSummary));
    }

    private void FillPreconditionChoices()
    {
        var keep = SelectedPrecondition?.Key ?? _prefs.Precondition ?? "";
        PreconditionChoices.Clear();
        PreconditionChoices.Add(new IccChoice("", "None"));
        foreach (var entry in Profiles.Select(p => p.Entry).OrderBy(e => e.FineTuned))
            PreconditionChoices.Add(new IccChoice(entry.Name, entry.FineTuned ? entry.Name + " - fine-tuned" : entry.Name));
        SelectedPrecondition = PreconditionChoices.FirstOrDefault(c => c.Key == keep) ?? PreconditionChoices[0];
    }

    // ---- 4 Meter ----

    /// <summary>The meter, display type and correction from the Calibration tab.</summary>
    public string MeterStatus
    {
        get
        {
            var meter = _meters.CurrentChoice?.Label ?? "No meter connected";
            return _meters.Current is null
                ? meter + ". Connect it on the Calibration tab."
                : meter + ". The display type and meter profile are shared with the Calibration tab and change while the meter is disconnected.";
        }
    }

    /// <summary>Turns on the Measurement Options grey insertions for profiling reads (the timing is shared).</summary>
    [ObservableProperty]
    public partial bool PatternInsertion { get; set; }

    partial void OnPatternInsertionChanged(bool value) => RefreshReuse();

    // ---- 5 Review and build ----

    /// <summary>The run summary, or why the patch count is too low.</summary>
    public string RunSummary
    {
        get
        {
            var s = CurrentPatchSettings();
            if (s.IsBelowMinimum) return $"Increase total patches to at least {s.StructuredMinimum.ToString(CultureInfo.InvariantCulture)} for the selected structured patch coverage.";
            var category = SelectedCategory;
            var parts = new List<string>
            {
                $"{(_generators.Current?.Info.DisplayName ?? "Pattern generator")} output: {(category.Hdr ? "HDR10" : "SDR")}.",
                $"Algorithm: {ModelOrDefault.ShortLabel} at {SelectedResolution.Label.ToLowerInvariant()} table resolution.",
            };
            if (ShowB2a) parts.Add($"B2A cLUT: {SelectedB2a.Label}.");
            parts.Add(EffectiveVersion == "4.4" ? $"ICC v4.4, CICP {CurrentCicp()}." : "ICC v2.2.");
            parts.Add($"Calibration: {CalibrationOrDefault.Label}{(CalibrationOrDefault.Key != "none" ? " to " + (category.Hdr ? "PQ" : IccCatalog.TransferShortLabel(SelectedTransfer.Key)) : "")}.");
            int total = s.PatchCount + ExtraPatches;
            parts.Add(s.UsesPreRead
                ? $"{PatchSetSettings.PreRead.PatchCount} pre-read patches, then {total.ToString(CultureInfo.InvariantCulture)} optimized patches."
                : $"{total.ToString(CultureInfo.InvariantCulture)} patches{(s.PreconditionProfile.Length > 0 ? " distributed with " + s.PreconditionProfile : "")}.");
            parts.Add($"Patch size: {SelectedPatchSize.Label}.");
            return string.Join(" ", parts);
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(RebuildCommand), nameof(StopCommand), nameof(DeleteProfileCommand), nameof(MakeCubeCommand))]
    [NotifyPropertyChangedFor(nameof(StartBlockedReason), nameof(HasStartBlockedReason), nameof(StartButtonText))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartButtonText))]
    public partial bool IsBuilding { get; set; }

    public string StartButtonText => IsBuilding ? "Building profile..." : IsRunning ? "Profiling..." : "Start profiling";

    [ObservableProperty]
    public partial string ProgressLabel { get; set; } = "";

    [ObservableProperty]
    public partial string ProgressCount { get; set; } = "";

    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial bool ProgressIndeterminate { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    /// <summary>Why Start profiling is unavailable, or empty.</summary>
    public string StartBlockedReason =>
        IsRunning ? "A profiling run is in progress."
        : _generators.Current is null ? "Start a pattern generator in Devices, Pattern Generator first."
        : _generators.Current is Tpgc.Generators.Manual.ManualPatternGenerator ? "Manual mode is for short checks. A profile needs hundreds of patches: choose a generator TPGC drives in Devices, Pattern Generator."
        : _meters.Current is null ? "Connect the meter on the Calibration tab first."
        : ObserverProblem() is { } observer ? observer
        : CurrentPatchSettings().IsBelowMinimum ? $"Increase total patches to at least {CurrentPatchSettings().StructuredMinimum.ToString(CultureInfo.InvariantCulture)}."
        : IccProfileBuilder.Unsupported(CurrentConfig()) is { } problem ? problem
        : "";

    public bool HasStartBlockedReason => StartBlockedReason.Length > 0;

    /// <summary>
    /// An ICC profile is built in CIE 1931 2° XYZ, so a spectrometer session opened with another observer
    /// cannot profile; colorimeters always read the standard observer.
    /// </summary>
    private string? ObserverProblem() =>
        _meters.CurrentChoice?.Instrument?.Kind == MeterKind.Spectrometer && SpotreadCommandLine.NormalizeObserver(_meters.CurrentSettings?.Observer) is not null
            ? "Profiles are built with the CIE 1931 2° observer. Choose it in Measurement Options and reconnect the meter on the Calibration tab."
            : null;

    private bool CanStart() => StartBlockedReason.Length == 0;

    private bool CanStop() => IsRunning;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _run?.Cancel();

    /// <summary>An HDR cLUT chart with its neutral probes, as the device builds it.</summary>
    private static List<ProfilePatch> WithProbes(IReadOnlyList<ProfilePatch> chart, IccBuildConfig config) =>
        IccMeasurement.WithHdrNeutralProbes(chart, config.ProfileType, config.ProfileModel, config.PatchSettings.Clamped().PatchCount);

    /// <summary>The build configuration of the form.</summary>
    public IccBuildConfig CurrentConfig()
    {
        var s = CurrentPatchSettings();
        var preset = SelectedPreset?.Key ?? "custom";
        return new IccBuildConfig
        {
            TargetWhite = _settings.SelectedWhite,
            Name = ProfileName.Trim(),
            ProfileType = SelectedCategory.Key,
            ProfileModel = ModelOrDefault.Key,
            ProfileQuality = SelectedResolution.Key,
            Quality = preset,
            CalibrationMode = CalibrationOrDefault.Key,
            TargetTransfer = SelectedTransfer.Key,
            IccVersion = SelectedVersion.Key,
            Cicp = EffectiveVersion == "4.4" ? CurrentCicp() : null,
            B2aGrid = int.Parse(SelectedB2a.Key, CultureInfo.InvariantCulture),
            AvgDeviation = Deviation is { } d ? (double)d : null,
            PatchSettings = s,
            MeterName = _meters.CurrentChoice?.Label ?? "",
            PatternProvider = _generators.Current?.Info.DisplayName ?? "",
            ReuseSignature = ReuseSignature(),
        };
    }

    /// <summary>The setup readings depend on: equal signatures can share readings.</summary>
    private string ReuseSignature() => new ReuseContext
    {
        ProfileType = SelectedCategory.Key,
        SignalMode = SelectedCategory.SignalMode,
        MeterName = _meters.CurrentChoice?.Label ?? "",
        DisplayType = _settings.MeterDisplayType ?? "",
        Correction = _settings.MeterCorrection ?? "",
        PatternProvider = _generators.Current?.Info.Id ?? "",
        PatchSize = SelectedPatchSize.Key,
        SettleMilliseconds = Math.Clamp(_settings.SettleMilliseconds, 0, 30000),
        PatternDelayMilliseconds = Math.Clamp(_settings.PatternDelayMilliseconds, 0, AppSettings.MaxPatternDelayMilliseconds),
        Insertion = InsertionSignature(),
        LowLight = _settings.LowLightEnabled
            ? string.Create(CultureInfo.InvariantCulture, $"{_settings.LowLightSamples}@{_settings.LowLightTrigger}")
            : "",
        Observer = SpotreadCommandLine.NormalizeObserver(_meters.CurrentSettings?.Observer) ?? "1931_2",
        RefreshRate = _settings.MeterRefreshRate ?? "",
        MeterDevice = _meters.CurrentChoice?.Instrument is { } instrument ? instrument.UsbId + "|" + instrument.DevicePath : "",
        Output = _generators.Current is PGeneratorRemoteGenerator { CurrentConfig: { } output }
            ? string.Create(CultureInfo.InvariantCulture, $"{output.ColorFormat}|{output.Colorimetry}|{output.BitDepth}|{output.Range}")
            : "",
        MaxLuminance = SelectedCategory.Hdr ? ProfilingPeak : 0,
        MinLuminance = SelectedCategory.Hdr ? 0.005 : 0, // the patch default the chart is shown with
        MaxCll = SelectedCategory.Hdr ? (int)Math.Round(ProfilingPeak) : 0,
    }.Signature();

    /// <summary>The time and patch insertion a run uses, as text for the reuse signature.</summary>
    private string InsertionSignature()
    {
        var run = ProfilingRunOptions(SelectedCategory.Hdr);
        static string Of(PatchInsertion? p) => p is null ? "-" : string.Create(CultureInfo.InvariantCulture, $"{p.Every.TotalSeconds}/{p.EveryPatches}/{p.Duration.TotalSeconds}/{p.LevelPercent}");
        if (run.TimeInsertion is null && run.PatchInsertion is null) return "";
        // An existing full-field measurement already had full-field insertions.
        string field = SelectedPatchSize.Key == "100" ? "" : "full-field;";
        return field + Of(run.TimeInsertion) + ";" + Of(run.PatchInsertion);
    }

    /// <summary>
    /// The HDR mastering peak profiling patches carry: the built-in generator always signals 1000 cd/m²
    /// (as fine-tune does), a device generator the configured peak.
    /// </summary>
    private double ProfilingPeak => _generators.Current is BuiltInPatchGenerator ? 1000 : HdrPeak;

    /// <summary>
    /// How profiling and fine-tune patches are read: the shared Measurement Options (settle, pattern delay,
    /// low light, stabilisation, and the insertion timing under this page's own switch). The chart carries its
    /// own black and white, so no target luminance is assumed.
    /// </summary>
    private SeriesRunOptions ProfilingRunOptions(bool hdr) =>
        MeasurementRunOptions.From(_settings, hdr, _meters.CurrentSettings?.CorrectionFile, PatternInsertion) with
        {
            ExpectMeasuredWhite = false,
            ExpectedWhiteLuminance = null,
            ExpectedBlackLuminance = null,
        };

    private double HdrPeak => _settings.HdrMasteringPeakNits is >= 100 and <= 10000 ? _settings.HdrMasteringPeakNits : 1000;

    private IccProfileBuilder? CreateBuilder(out string problem)
    {
        problem = "";
        if (RunnerFactory() is not { } runner)
        {
            problem = "ArgyllCMS was not found. Install it next to TPGC in an \"argyll\" folder or set TPGC_ARGYLL_DIR.";
            return null;
        }
        return new IccProfileBuilder(runner, Library);
    }

    // ---- Rebuild last run ----

    private SavedMeasurements? _reusable;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RebuildCommand))]
    public partial bool CanRebuildLastRun { get; set; }

    public string RebuildText => _reusable is { } r
        ? $"Rebuild last run ({r.Readings.Count.ToString(CultureInfo.InvariantCulture)} measurements)"
        : "Rebuild last run";

    /// <summary>
    /// Finds saved readings for this setup: by signature with a meter connected, otherwise the newest
    /// readings of the same category, so a profile can be rebuilt without the hardware.
    /// </summary>
    private void RefreshReuse()
    {
        if (_loading) return;
        SavedMeasurements? found = null;
        try
        {
            if (_meters.Current is not null) found = Library.FindReusable(ReuseSignature());
            else
            {
                foreach (var entry in Library.List().Where(e => e.HasMeasurements))
                {
                    var saved = Library.ReadMeasurements(entry.Name);
                    if (saved?.ProfileType == SelectedCategory.Key) { found = saved; break; }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            found = null;
        }
        _reusable = found is not null && Usable(found.Readings, SelectedCategory) ? found : null;
        CanRebuildLastRun = _reusable is not null;
        OnPropertyChanged(nameof(RebuildText));
    }

    private static bool Usable(IReadOnlyList<ProfileReading> readings, IccCategory category)
    {
        try
        {
            var rows = ProfileData.Normalize(readings.Where(r => r.Name != IccMeasurement.MetadataWhiteName), 0, category.InputMax);
            return rows.Count >= ProfileData.MinimumReadings && ProfileData.HasAnchors(rows);
        }
        catch (IccProfileException)
        {
            return false;
        }
    }

    private bool CanRebuild() => !IsRunning && CanRebuildLastRun;

    /// <summary>Builds a new profile from the saved readings with the current algorithm and settings.</summary>
    [RelayCommand(CanExecute = nameof(CanRebuild))]
    private async Task RebuildAsync()
    {
        if (_reusable is not { } saved) return;
        ErrorText = "";
        if (ProfileName.Trim().Length == 0) ProfileName = saved.BuildConfig?.Name is { Length: > 0 } n ? n : "Rebuilt profile";
        if (IccProfileBuilder.Unsupported(CurrentConfig()) is { } problem)
        {
            ErrorText = problem;
            return;
        }
        var builder = CreateBuilder(out var missing);
        if (builder is null)
        {
            ErrorText = missing;
            return;
        }
        IsRunning = true;
        _run = new CancellationTokenSource();
        try
        {
            // The rebuild keeps the original measurement setup with the new build choices.
            var config = CurrentConfig() with
            {
                MeterName = saved.BuildConfig?.MeterName ?? "",
                PatternProvider = saved.BuildConfig?.PatternProvider ?? "",
                ReuseSignature = saved.ReuseSignature,
            };
            // Saved active-path rows carry the Windows MHC2 fit over to the rebuilt cLUT.
            if (saved.Mhc2Readings is { Count: > 0 } mhc2 && Mhc2ActivePath.WantsBaseTail(config.Category, config.Model))
                config = config with { Mhc2Readings = mhc2.ToList() };
            // A closed-loop profile keeps its measured MHC2 and cLUT responses: rebuild it as the final stage.
            if (Mhc2ClosedLoop.CanRebuildFinal(config, saved))
            {
                config = config with { Stage = "mhc2-final", Mhc2FeedbackContract = Mhc2ClosedLoop.FeedbackContract };
                StatusText = $"Rebuilding {saved.Readings.Count} saved measurements with the measured MHC2 and cLUT responses. Nothing is measured.";
            }
            await BuildProfileAsync(builder, config, saved.Readings.ToList(), _run.Token);
        }
        finally
        {
            EndRun();
        }
    }

    // ---- Start profiling ----

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        ErrorText = "";
        StatusText = "";
        if (ProfileName.Trim().Length == 0)
        {
            ErrorText = "Enter a profile name.";
            return;
        }
        if (StartBlockedReason is { Length: > 0 } reason)
        {
            ErrorText = reason;
            return;
        }
        var builder = CreateBuilder(out var missing);
        if (builder is null)
        {
            ErrorText = missing;
            return;
        }
        SavePrefs();
        var config = CurrentConfig();
        var category = config.Category;
        IsRunning = true;
        _run = new CancellationTokenSource();
        _corrections = _generators.SuspendCorrections();
        var token = _run.Token;
        _inputDelayDone = false;
        LiveReadings.Clear();
        SelectedProfile = null;
        BeginMeasurementCharts(category, "Profiling measurements");
        try
        {
            List<ProfilePatch>? chart = null;
            var reused = new List<ProfileReading>();
            List<ProfilePatch> pending = [];

            // Saved readings of the same setup can stand in for the pre-read and matching patches.
            if (Library.FindReusable(config.ReuseSignature) is { } saved && Usable(saved.Readings, category))
            {
                ShowProgress("Checking saved readings", "", indeterminate: true);
                var savedChart = config.PatchSettings.UsesPreRead
                    ? await builder.GeneratePreconditionedPatchesAsync(saved.Readings, config, token)
                    : await builder.GeneratePatchesAsync(config.PatchSettings, null, token);
                savedChart = WithMhc2Tail(IccMeasurement.WithMetadataWhite(WithProbes(savedChart, config), category), config);
                var (matches, rest) = IccMeasurement.Match(savedChart, saved.Readings, category.InputMax);
                var choice = await AskReuseAsync(config.PatchSettings.UsesPreRead, matches.Count, rest.Count, saved.Readings.Count);
                if (choice == ReuseChoice.Cancel)
                {
                    StatusText = "Profiling cancelled.";
                    return;
                }
                if (choice == ReuseChoice.Reuse)
                {
                    chart = savedChart;
                    reused = matches;
                    pending = rest;
                }
            }

            if (chart is null)
            {
                if (config.PatchSettings.UsesPreRead)
                {
                    ShowProgress("Preparing display pre-read", "", indeterminate: true);
                    var preReadChart = await builder.GeneratePatchesAsync(PatchSetSettings.PreRead, null, token);
                    BeginMeasurementCharts(category, "Display pre-read");
                    var preRead = await MeasureAsync(preReadChart, category, "Display pre-read", token);
                    if (preRead is null) return;
                    ShowProgress("Optimizing patch set", "", indeterminate: true);
                    chart = await builder.GeneratePreconditionedPatchesAsync(preRead, config, token);
                }
                else
                {
                    ShowProgress("Generating patches", "", indeterminate: true);
                    chart = await builder.GeneratePatchesAsync(config.PatchSettings, null, token);
                }
                chart = WithMhc2Tail(IccMeasurement.WithMetadataWhite(WithProbes(chart, config), category), config);
                pending = chart;
            }

            var readings = new List<ProfileReading>(reused);
            BeginMeasurementCharts(category, "Profiling measurements");
            foreach (var reading in reused) AddMeasurementReading(reading);
            if (pending.Count > 0)
            {
                if (reused.Count > 0) ShowProgress($"Reusing {reused.Count.ToString(CultureInfo.InvariantCulture)} patches; starting meter", "", indeterminate: true);
                var measured = await MeasureAsync(pending, category, config.Name, token);
                if (measured is null) return;
                readings.AddRange(measured);
            }
            // The active-path rows fit the Windows MHC2 tag; the rest characterize the display.
            var (profileRows, mhc2Rows) = Mhc2ActivePath.Split(readings);
            if (mhc2Rows.Count > 0)
            {
                if (mhc2Rows.Any(r => r.Name.StartsWith("ICC MHC2 Active Sentinel ", StringComparison.Ordinal))) Mhc2ActivePath.VerifySentinelDrift(mhc2Rows);
                config = config with { Mhc2Readings = mhc2Rows };
            }
            await BuildProfileAsync(builder, config, profileRows, token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Profiling stopped.";
        }
        catch (IccProfileException error)
        {
            ErrorText = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorText = error.Message;
        }
        finally
        {
            EndRun();
        }
    }

    /// <summary>A Windows HDR cLUT chart gains the active-path MHC2 tail measured after the characterization.</summary>
    private static List<ProfilePatch> WithMhc2Tail(List<ProfilePatch> chart, IccBuildConfig config) =>
        Mhc2ActivePath.WantsBaseTail(config.Category, config.Model) ? [.. chart, .. Mhc2ActivePath.BaseTailSteps()] : chart;

    private void EndRun()
    {
        _corrections?.Dispose();
        _corrections = null;
        _buildTimer?.Stop();
        _buildTimer = null;
        _run?.Dispose();
        _run = null;
        IsBuilding = false;
        IsRunning = false;
        ProgressIndeterminate = false;
        ProgressLabel = "";
        ProgressCount = "";
        ProgressPercent = 0;
        RefreshReuse();
        RefreshCommands();
    }

    private void ShowProgress(string label, string count, bool indeterminate = false, double percent = 0)
    {
        ProgressLabel = label;
        ProgressCount = count;
        ProgressIndeterminate = indeterminate;
        ProgressPercent = percent;
    }

    private bool _inputDelayDone;

    /// <summary>Measures patches. Returns the readings, or null when the run did not complete.</summary>
    private async Task<List<ProfileReading>?> MeasureAsync(IReadOnlyList<ProfilePatch> patches, IccCategory category, string title, CancellationToken token)
    {
        if (_meters.Current is not { } meter || _generators.Current is null)
        {
            ErrorText = StartBlockedReason.Length > 0 ? StartBlockedReason : "The meter or pattern generator is not available.";
            return null;
        }
        if (!_inputDelayDone && InputDelaySeconds > 0)
        {
            for (int left = (int)InputDelaySeconds; left > 0; left--)
            {
                ShowProgress("Waiting to start", left.ToString(CultureInfo.InvariantCulture) + " s", indeterminate: true);
                await Task.Delay(1000, token);
            }
        }
        _inputDelayDone = true;
        var series = IccMeasurement.ToSeries(patches, category, SelectedPatchSize.Key, ProfilingPeak, title);
        int count = series.Steps.Count;
        string label = title == "Display pre-read" ? "Measuring display pre-read" : "Measuring profile patches";
        ShowProgress(label, $"0 / {count.ToString(CultureInfo.InvariantCulture)}");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<SeriesProgress>(update =>
        {
            int done = update.Index + (update.Phase == SeriesPhase.StepDone ? 1 : 0);
            ProgressCount = Tpgc.Calibration.Runner.RunEta.Describe(done, update.Count, clock.Elapsed.TotalSeconds);
            ProgressPercent = 100.0 * done / Math.Max(1, update.Count);
            if (update.Reading is { } reading)
            {
                var m = reading.Measurement;
                AddMeasurementReading(IccMeasurement.ToReading(reading.Step, m.X, m.Y, m.Z));
            }
        });
        using var cover = _generators.Cover.Begin(PatchCoverage.Cover, () => _run?.Cancel());
        var runner = new SeriesRunner(_generators.Selected, meter);
        var options = ProfilingRunOptions(category.Hdr);
        var result = await Task.Run(() => runner.RunAsync(series, options, progress, token), token);
        if (!result.Completed)
        {
            ErrorText = result.Error ?? (result.Cancelled
                ? $"Stopped after {result.Readings.Count.ToString(CultureInfo.InvariantCulture)} of {count.ToString(CultureInfo.InvariantCulture)} patches."
                : "The measurement did not complete.");
            return null;
        }
        return result.Readings.Select(r => IccMeasurement.ToReading(r.Step, r.Measurement.X, r.Measurement.Y, r.Measurement.Z)).ToList();
    }

    private DispatcherTimer? _buildTimer;

    /// <summary>Runs colprof and profcheck with a time estimate, then shows the new profile.</summary>
    private async Task BuildProfileAsync(IccProfileBuilder builder, IccBuildConfig config, List<ProfileReading> readings, CancellationToken token)
    {
        IsBuilding = true;
        var key = config.Model.Family + "|" + config.ProfileQuality;
        var history = _prefs.BuildTimes.TryGetValue(key, out var samples) ? samples : [];
        var estimate = BuildTimeEstimate.Estimate(config.Model, config.ProfileQuality, readings.Count, history);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        ShowProgress("Building ICC profile", BuildTimeEstimate.Describe(0, estimate), indeterminate: true);
        _buildTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _buildTimer.Tick += (_, _) => ProgressCount = BuildTimeEstimate.Describe(clock.Elapsed.TotalSeconds, estimate);
        _buildTimer.Start();
        var status = new Progress<string>(message => StatusText = message);
        try
        {
            var result = await Task.Run(() => builder.BuildAsync(config, readings, status, token), token);
            clock.Stop();
            history = [.. history, new BuildTimeEstimate.Sample(readings.Count, clock.Elapsed.TotalSeconds)];
            _prefs.BuildTimes[key] = history.TakeLast(8).ToList();
            SavePrefs();
            StatusText = IccProfileBuilder.Summary(result) + (result.Note.Length > 0 ? " " + result.Note : "");
            if (config.Category.Key == "windows-hdr" && _generators.Current is BuiltInPatchGenerator)
                StatusText += " Use Install & Apply in Profile history to make it active.";
            RefreshProfiles(result.FileName);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Profile build stopped.";
        }
        catch (IccProfileException error)
        {
            ErrorText = error.Message;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = "The profile could not be saved: " + error.Message;
        }
    }

    // ---- Reuse prompt ----

    private enum ReuseChoice
    {
        Cancel,
        New,
        Reuse,
    }

    private TaskCompletionSource<ReuseChoice>? _reuseAnswer;

    [ObservableProperty]
    public partial bool IsReuseOpen { get; set; }

    [ObservableProperty]
    public partial string ReuseMessage { get; set; } = "";

    [ObservableProperty]
    public partial string ReuseButtonText { get; set; } = "";

    private Task<ReuseChoice> AskReuseAsync(bool preRead, int matches, int remaining, int saved)
    {
        string n(int v) => v.ToString(CultureInfo.InvariantCulture);
        if (preRead)
        {
            ReuseMessage = $"{n(saved)} saved readings were taken with this display, meter, correction and patch setup. "
                + "They can stand in for the 34-patch display pre-read that optimizes the patch set"
                + (matches > 0 ? $", and {n(matches)} of the optimized patches match saved readings exactly, leaving {n(remaining)} to measure." : ".");
            ReuseButtonText = matches > 0 ? $"Use pre-read + reuse {n(matches)}" : "Reuse as display pre-read";
        }
        else
        {
            ReuseMessage = $"{n(matches)} of {n(matches + remaining)} test patches match saved readings taken with this display, meter, correction and patch setup.";
            ReuseButtonText = remaining == 0 ? $"Reuse {n(matches)} matching reads" : $"Reuse {n(matches)} + measure {n(remaining)}";
        }
        if (!preRead && matches == 0) return Task.FromResult(ReuseChoice.New);
        _reuseAnswer = new TaskCompletionSource<ReuseChoice>();
        IsReuseOpen = true;
        return _reuseAnswer.Task;
    }

    private void AnswerReuse(ReuseChoice choice)
    {
        IsReuseOpen = false;
        _reuseAnswer?.TrySetResult(choice);
        _reuseAnswer = null;
    }

    [RelayCommand]
    private void ReuseCancel() => AnswerReuse(ReuseChoice.Cancel);

    [RelayCommand]
    private void ReuseNew() => AnswerReuse(ReuseChoice.New);

    [RelayCommand]
    private void ReuseAccept() => AnswerReuse(ReuseChoice.Reuse);

    // ---- Preferences ----

    private sealed class Prefs
    {
        public string? Name { get; set; }
        public string? Category { get; set; }
        public string? Model { get; set; }
        public string? Transfer { get; set; }
        public string? Resolution { get; set; }
        public decimal? Deviation { get; set; }
        public string? Calibration { get; set; }
        public string? Version { get; set; }
        public string? B2a { get; set; }
        public int[]? Cicp { get; set; }
        public string? PatchSize { get; set; }
        public decimal InputDelay { get; set; }
        public string? Preset { get; set; }
        public PatchSetSettings? Patches { get; set; }
        public string? Precondition { get; set; }
        public bool PatternInsertion { get; set; }
        public decimal InsertionMilliseconds { get; set; } = 500;
        public Dictionary<string, List<BuildTimeEstimate.Sample>> BuildTimes { get; set; } = [];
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

    private void ApplyPrefs()
    {
        var p = _prefs;
        ProfileName = p.Name ?? "";
        SelectedCategory = IccCatalog.Category(p.Category);
        FillModels();
        FillCalibrationModes();
        SelectedModel = ModelChoices.FirstOrDefault(m => m.Key == p.Model) ?? ModelChoices.First(m => m.Key == "clut");
        SelectedTransfer = Pick(TransferChoices, p.Transfer);
        SelectedResolution = Pick(ResolutionChoices, p.Resolution ?? "high");
        Deviation = p.Deviation;
        SelectedCalibration = Pick(CalibrationChoices, p.Calibration ?? (SelectedCategory.Mhc2 ? "profile" : "vcgt"));
        SelectedVersion = Pick(VersionChoices, p.Version);
        SelectedB2a = Pick(B2aChoices, p.B2a ?? "65");
        SetCicp(p.Cicp is { Length: 4 } c ? new Cicp(c[0], c[1], c[2], c[3]) : Cicp.DefaultFor(SelectedCategory.Key));
        InputDelaySeconds = Math.Clamp(p.InputDelay, 0, 300);
        var patches = (p.Patches ?? PatchSetSettings.Preset(Family, "medium")!).Clamped();
        PatchCount = patches.PatchCount;
        WhitePatches = patches.WhitePatches;
        BlackPatches = patches.BlackPatches;
        GreySteps = patches.GreySteps;
        SingleChannelSteps = patches.SingleChannelSteps;
        CubeSteps = patches.CubeSteps;
        CubeSurfaceSteps = patches.CubeSurfaceSteps;
        BccSteps = patches.BccSteps;
        NeutralEmphasisPercent = patches.NeutralEmphasis * 100;
        DarkEmphasisPercent = patches.DarkEmphasis * 100;
        GoodOptimization = patches.GoodOptimization;
        AutoPrecondition = patches.AutoPrecondition;
        PatternInsertion = p.PatternInsertion;
        FillPresets();
        SelectMatchingPreset();
    }

    private static readonly HashSet<string> PersistedProperties =
    [
        nameof(ProfileName), nameof(SelectedCategory), nameof(SelectedModel), nameof(SelectedTransfer), nameof(SelectedResolution),
        nameof(Deviation), nameof(SelectedCalibration), nameof(SelectedVersion), nameof(SelectedB2a), nameof(SelectedCicpPrimaries),
        nameof(SelectedCicpTransfer), nameof(SelectedCicpMatrix), nameof(SelectedCicpRange),
        nameof(InputDelaySeconds), nameof(SelectedPreset), nameof(PatchCount), nameof(WhitePatches), nameof(BlackPatches),
        nameof(GreySteps), nameof(SingleChannelSteps), nameof(CubeSteps), nameof(CubeSurfaceSteps), nameof(BccSteps),
        nameof(NeutralEmphasisPercent), nameof(DarkEmphasisPercent), nameof(GoodOptimization), nameof(SelectedPrecondition),
        nameof(AutoPrecondition), nameof(PatternInsertion),
    ];

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && !_applyingPreset && e.PropertyName is { } name && PersistedProperties.Contains(name)) SavePrefs();
    }

    private void SavePrefs()
    {
        if (_loading) return;
        _prefs.Name = ProfileName;
        _prefs.Category = SelectedCategory.Key;
        _prefs.Model = SelectedModel?.Key;
        _prefs.Transfer = SelectedTransfer?.Key;
        _prefs.Resolution = SelectedResolution?.Key;
        _prefs.Deviation = Deviation;
        _prefs.Calibration = SelectedCalibration?.Key;
        _prefs.Version = SelectedVersion?.Key;
        _prefs.B2a = SelectedB2a?.Key;
        var cicp = CurrentCicp();
        _prefs.Cicp = [cicp.ColourPrimaries, cicp.TransferCharacteristics, cicp.MatrixCoefficients, cicp.FullRange];
        _prefs.InputDelay = InputDelaySeconds;
        _prefs.Preset = SelectedPreset?.Key;
        _prefs.Patches = CurrentPatchSettings();
        _prefs.Precondition = SelectedPrecondition?.Key;
        _prefs.PatternInsertion = PatternInsertion;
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
