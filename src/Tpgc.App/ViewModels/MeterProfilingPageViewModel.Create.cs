using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Runner;
using Tpgc.Core.Settings;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;
using Tpgc.Meters;
using Tpgc.Meters.Corrections;
using Tpgc.PatchGenerator;

namespace Tpgc.App.ViewModels;

/// <summary>An instrument that can take part in making a profile.</summary>
public sealed record ProfilingInstrument(DetectedInstrument Instrument)
{
    public bool IsSpectrometer => Instrument.Kind == MeterKind.Spectrometer;

    public string Label => Instrument.Model + (IsSpectrometer ? " (spectrophotometer)" : " (colorimeter)");

    public override string ToString() => Label;
}

/// <summary>One cell of the 3 by 3 correction matrix.</summary>
public sealed partial class MatrixCell : ObservableObject
{
    public MatrixCell(string text) => Text = text;

    [ObservableProperty]
    public partial string Text { get; set; }
}

/// <summary>Profile creation: from meter readings, an imported matrix JSON or a typed matrix.</summary>
public partial class MeterProfilingPageViewModel : IMeterPromptHandler
{
    private CancellationTokenSource? _create;
    private TaskCompletionSource? _step;
    private bool _detected;

    public IReadOnlyList<ProfilingChoice> ProfileTypes { get; } =
    [
        new("CCSS - spectral display correction", "ccss"),
        new("CCMX - meter correction matrix", "ccmx"),
    ];

    public IReadOnlyList<ProfilingChoice> Methods { get; } =
    [
        new("Measure with a reference meter", "measure"),
        new("Import an XYZ correction matrix JSON", "json"),
        new("Enter a 3x3 correction matrix", "manual"),
    ];

    /// <summary>Instruments found by the last search; the simulated meter is left out.</summary>
    public ObservableCollection<ProfilingInstrument> Instruments { get; } = [];

    /// <summary>Instruments that can be the reference: spectrophotometers, and for a measured CCMX also colorimeters.</summary>
    public ObservableCollection<ProfilingInstrument> ReferenceChoices { get; } = [];

    /// <summary>Colorimeters other than the reference.</summary>
    public ObservableCollection<ProfilingInstrument> TargetChoices { get; } = [];

    /// <summary>The matrix cells, row by row.</summary>
    public ObservableCollection<MatrixCell> MatrixCells { get; } = [];

    [ObservableProperty]
    public partial ProfilingChoice SelectedProfileType { get; set; } = null!;

    [ObservableProperty]
    public partial ProfilingChoice SelectedMethod { get; set; } = null!;

    [ObservableProperty]
    public partial DisplayTechnology? CreateTechnology { get; set; }

    [ObservableProperty]
    public partial ProfilingInstrument? SelectedReference { get; set; }

    [ObservableProperty]
    public partial ProfilingInstrument? SelectedTarget { get; set; }

    [ObservableProperty]
    public partial bool HighResolution { get; set; }

    [ObservableProperty]
    public partial bool HighResolutionAvailable { get; set; }

    [ObservableProperty]
    public partial string HighResolutionHelp { get; set; } = "";

    [ObservableProperty]
    public partial string CreateName { get; set; } = "";

    [ObservableProperty]
    public partial string JsonPath { get; set; } = "";

    [ObservableProperty]
    public partial string JsonStatus { get; set; } = "Choose a JSON file holding {\"matrix\": [[...],[...],[...]]} or a bare 3x3 array.";

    [ObservableProperty]
    public partial bool JsonLoaded { get; set; }

    [ObservableProperty]
    public partial string CreateIntro { get; set; } = "";

    [ObservableProperty]
    public partial string TypeHelp { get; set; } = "";

    [ObservableProperty]
    public partial string MethodHelp { get; set; } = "";

    [ObservableProperty]
    public partial string TechnologyHelp { get; set; } = "";

    [ObservableProperty]
    public partial string ReferenceStatus { get; set; } = "";

    [ObservableProperty]
    public partial string CreateStatus { get; set; } = "Select a profile type and the required meter or meters, then start.";

    [ObservableProperty]
    public partial bool CreateStatusIsError { get; set; }

    [ObservableProperty]
    public partial string StartLabel { get; set; } = "Start creation";

    [ObservableProperty]
    public partial string StartBlockReason { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(DetectMetersCommand))]
    public partial bool IsCreating { get; set; }

    partial void OnIsCreatingChanged(bool value) =>
        Tpgc.Calibration.Runner.MeasurementActivity.Shared.Set("meter-profiling", value, "Meter Profiling", () => _create?.Cancel());

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DetectMetersCommand))]
    public partial bool IsDetecting { get; set; }

    [ObservableProperty]
    public partial bool IsAwaitingStep { get; set; }

    [ObservableProperty]
    public partial string StepMessage { get; set; } = "";

    public bool IsCcmx => SelectedProfileType?.Key == "ccmx";
    public bool IsSuppliedMatrix => IsCcmx && SelectedMethod?.Key != "measure";
    public bool ShowReference => !IsSuppliedMatrix;
    public bool ShowJson => IsSuppliedMatrix && SelectedMethod?.Key == "json";

    private void InitialiseCreation()
    {
        SelectedProfileType = ProfileTypes[0];
        SelectedMethod = Methods[0];
        CreateTechnology = Technologies.FirstOrDefault(t => t.Key == DisplayTechnologies.DefaultKey);
        SetMatrix(MatrixCorrection.Identity());
        _meters.Changed += () => Dispatcher.UIThread.Post(UpdateStartState);
        _generators.Changed += () => Dispatcher.UIThread.Post(UpdateStartState);
        UpdateCopy();
        RebuildChoices();
    }

    partial void OnSelectedProfileTypeChanged(ProfilingChoice value) => OnModeChanged();

    partial void OnSelectedMethodChanged(ProfilingChoice value) => OnModeChanged();

    partial void OnSelectedReferenceChanged(ProfilingInstrument? value)
    {
        RebuildTargets();
        SyncHighResolution();
        OnInputChanged();
    }

    partial void OnSelectedTargetChanged(ProfilingInstrument? value) => OnInputChanged();

    partial void OnCreateNameChanged(string value) => OnInputChanged();

    partial void OnCreateTechnologyChanged(DisplayTechnology? value) => OnInputChanged();

    partial void OnJsonLoadedChanged(bool value) => OnInputChanged();

    /// <summary>A setting changed: an old error no longer applies.</summary>
    private void OnInputChanged()
    {
        if (!IsCreating) CreateStatusIsError = false;
        UpdateStartState();
    }

    private void OnModeChanged()
    {
        if (!IsCreating) CreateStatusIsError = false;
        OnPropertyChanged(nameof(IsCcmx));
        OnPropertyChanged(nameof(IsSuppliedMatrix));
        OnPropertyChanged(nameof(ShowReference));
        OnPropertyChanged(nameof(ShowJson));
        UpdateCopy();
        RebuildChoices();
    }

    /// <summary>Called by the view when it is first shown: looks for meters once.</summary>
    public void OnShown()
    {
        if (_detected) return;
        _detected = true;
        DetectMetersCommand.Execute(null);
    }

    private bool CanDetect() => !IsDetecting && !IsCreating;

    [RelayCommand(CanExecute = nameof(CanDetect))]
    private async Task DetectMetersAsync()
    {
        IsDetecting = true;
        ReferenceStatus = "Looking for meters…";
        try
        {
            var (choices, problem) = await _meters.DetectAsync();
            Instruments.Clear();
            foreach (var choice in choices.Where(c => c.Instrument is not null)) Instruments.Add(new ProfilingInstrument(choice.Instrument!));
            RebuildChoices();
            if (problem is not null && Instruments.Count == 0) ReferenceStatus = problem;
        }
        catch (Exception error) when (error is MeterException or IOException or InvalidOperationException)
        {
            ReferenceStatus = error.Message;
        }
        finally
        {
            IsDetecting = false;
            UpdateStartState();
        }
    }

    private void RebuildChoices()
    {
        string? keep = SelectedReference?.Instrument.DevicePath;
        IEnumerable<ProfilingInstrument> references = IsCcmx && !IsSuppliedMatrix
            ? Instruments.OrderBy(i => i.IsSpectrometer ? 0 : 1)
            : Instruments.Where(i => i.IsSpectrometer);
        ReferenceChoices.Clear();
        foreach (var instrument in references) ReferenceChoices.Add(instrument);
        SelectedReference = ReferenceChoices.FirstOrDefault(i => i.Instrument.DevicePath == keep) ?? ReferenceChoices.FirstOrDefault();
        if (Instruments.Count == 0) ReferenceStatus = _detected ? "No meters found. Connect the meters and press Look for meters." : "";
        else if (ReferenceChoices.Count == 0) ReferenceStatus = IsCcmx ? "No reference meter detected." : "No spectrophotometer detected. A CCSS needs a reference spectrophotometer.";
        else ReferenceStatus = SelectedReference is null ? "" : "Selected reference: " + SelectedReference.Label;
        RebuildTargets();
        SyncHighResolution();
        UpdateStartState();
    }

    private void RebuildTargets()
    {
        string? keep = SelectedTarget?.Instrument.DevicePath;
        string? reference = ShowReference ? SelectedReference?.Instrument.DevicePath : null;
        TargetChoices.Clear();
        foreach (var instrument in Instruments.Where(i => !i.IsSpectrometer && i.Instrument.DevicePath != reference)) TargetChoices.Add(instrument);
        SelectedTarget = TargetChoices.FirstOrDefault(i => i.Instrument.DevicePath == keep) ?? TargetChoices.FirstOrDefault();
    }

    internal Action<string>? WhiteDisplayCreated { get; set; }

    private void SyncHighResolution()
    {
        bool ccss = !IsCcmx;
        var meter = SelectedReference;
        bool supported = ccss && meter is not null
            && CorrectionCreator.SupportsHighResolution(meter.Instrument.Model, meter.Instrument.UsbId, meter.IsSpectrometer);
        HighResolutionAvailable = supported && !IsCreating;
        if (!supported && (IsSuppliedMatrix || meter is not null)) HighResolution = false;
        HighResolutionHelp = IsSuppliedMatrix
            ? "High-resolution sampling is not used when a CCMX is made from a supplied matrix."
            : !ccss
                ? "High-resolution sampling is available for CCSS creation only: the target colorimeter has no high-resolution mode."
                : meter is null
                    ? "Select a compatible reference spectrophotometer to enable approximately 3.3 nm reconstructed spectral sampling."
                    : supported
                        ? $"Supported by {meter.Instrument.Model}. Uses approximately 3.3 nm reconstructed sampling and may not improve absolute colorimetric accuracy."
                        : $"{meter.Instrument.Model} does not support ArgyllCMS high-resolution spectral mode.";
    }

    private void UpdateCopy()
    {
        bool ccmx = IsCcmx;
        bool measure = SelectedMethod?.Key == "measure";
        CreateIntro = ccmx
            ? measure
                ? "Creates a correction matrix by measuring the same patches with a reference meter and the colorimeter being corrected. The reference may be a spectrophotometer or another colorimeter."
                : "Creates a standard ArgyllCMS CCMX profile from a supplied 3x3 XYZ correction matrix and associates it with the selected target colorimeter."
            : "Creates spectral display correction data from a reference spectrophotometer: calibrate it when asked, aim it at the screen, and the red, green, blue and white patches are measured.";
        TypeHelp = ccmx
            ? measure
                ? "A CCMX is a small matrix made for one colorimeter on this specific display. It corrects that colorimeter to agree with the reference meter."
                : "A CCMX is an ArgyllCMS meter profile containing a 3x3 XYZ correction matrix. The colorimeter and display technology are stored with the supplied matrix."
            : "A CCSS stores the display spectrum. Compatible colorimeters combine it with their own sensor data, so one CCSS serves any supported meter on the same display technology.";
        TechnologyHelp = ccmx
            ? measure
                ? "Identifies the display technology in the CCMX. The target colorimeter is read in its uncorrected base mode so the new matrix is not stacked on another profile."
                : "Identifies the display technology in the CCMX. It does not change the supplied matrix values."
            : "Sets the ccxxmake display technology of the new CCSS.";
        MethodHelp = SelectedMethod?.Key switch
        {
            "json" => "Imports a JSON matrix ({\"matrix\": [[...],[...],[...]]} or a bare 3x3 array) and packages it as a CCMX.",
            "manual" => "Enter the matrix values directly; they are packaged as a CCMX that ArgyllCMS applies to the selected meter. Corrected XYZ = matrix x measured XYZ.",
            _ => "Measures both meters and calculates the correction matrix from their XYZ readings.",
        };
        StartLabel = IsSuppliedMatrix ? "Create CCMX" : "Start creation";
        SyncHighResolution();
        UpdateStartState();
    }

    /// <summary>Why the profile cannot be started now, or an empty string.</summary>
    private string BlockReason()
    {
        bool needsReference = ShowReference;
        if (IsCreating) return "A profile is being created.";
        if (needsReference && SelectedReference is null) return IsCcmx ? "Connect and select a reference meter." : "Connect and select a reference spectrophotometer.";
        if (IsCcmx && SelectedTarget is null) return "Connect and select the target colorimeter.";
        if (IsCcmx && SelectedMethod.Key == "json" && !JsonLoaded) return "Choose a valid XYZ correction matrix JSON file.";
        if (IsSuppliedMatrix && !TryReadMatrix(out _, out string? matrixProblem)) return matrixProblem!;
        if (CreateName.Trim().Length == 0) return "Enter a profile name.";
        if (CreateName.Trim().Length > 80) return "Profile name must be 80 characters or fewer.";
        if (CreateTechnology is null) return "Choose a display technology.";
        if (needsReference && _meters.Current is not null) return "Disconnect the meter on the Calibration page first.";
        if (needsReference && _generators.Current is null) return "Start a pattern generator first (Devices menu).";
        if (needsReference && _catalog.Tools?.HasTool("ccxxmake") != true) return "ccxxmake is not installed with the measurement tools.";
        return "";
    }

    private void UpdateStartState()
    {
        StartBlockReason = BlockReason();
        StartCommand.NotifyCanExecuteChanged();
        if (!IsCreating && !CreateStatusIsError) CreateStatus = StartBlockReason.Length > 0 ? StartBlockReason : "Ready to start meter profile creation.";
    }

    private void SetMatrix(double[,] matrix)
    {
        MatrixCells.Clear();
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                var cell = new MatrixCell(matrix[r, c].ToString("0.######", CultureInfo.InvariantCulture));
                cell.PropertyChanged += (_, _) => UpdateStartState();
                MatrixCells.Add(cell);
            }
        }
    }

    private bool TryReadMatrix(out double[,] matrix, out string? problem)
    {
        matrix = new double[3, 3];
        problem = null;
        if (MatrixCells.Count != 9)
        {
            problem = "Enter a valid 3x3 correction matrix.";
            return false;
        }

        for (int i = 0; i < 9; i++)
        {
            if (!double.TryParse(MatrixCells[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                problem = "Every matrix cell must contain a number.";
                return false;
            }

            matrix[i / 3, i % 3] = value;
        }

        return true;
    }

    [RelayCommand]
    private void ResetMatrix()
    {
        SetMatrix(MatrixCorrection.Identity());
        UpdateStartState();
    }

    [RelayCommand]
    private async Task BrowseJsonAsync()
    {
        if (PickOpenFile is null) return;
        string? path = await PickOpenFile("Import an XYZ correction matrix", ["*.json", "*.txt"]);
        if (path is null) return;
        JsonPath = path;
        JsonLoaded = false;
        try
        {
            SetMatrix(MatrixCorrection.ParseMatrixJson(await File.ReadAllTextAsync(path)));
            JsonLoaded = true;
            JsonStatus = $"Loaded {Path.GetFileName(path)}. Review the matrix below, then create the CCMX.";
        }
        catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
        {
            JsonStatus = error.Message;
        }

        UpdateStartState();
    }

    private bool CanStart() => BlockReason().Length == 0;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        string name = CreateName.Trim();
        string technology = CreateTechnology!.Key;
        var format = IsCcmx ? CorrectionFormat.Ccmx : CorrectionFormat.Ccss;
        string fileName = CorrectionStore.SafeFileName(name, format);
        CreateStatusIsError = false;
        if (_catalog.Store.Exists(fileName))
        {
            SetCreateError($"A custom {(IsCcmx ? "CCMX" : "CCSS")} with that name already exists.");
            return;
        }

        IsCreating = true;
        SyncHighResolution();
        _create = new CancellationTokenSource();
        try
        {
            string text = IsSuppliedMatrix
                ? BuildSuppliedMatrix(name, technology)
                : await MeasureProfileAsync(name, technology, _create.Token);
            string saved = _catalog.Store.Save(name, format, text);
            _requestedKey = "custom_" + saved;
            _catalog.Refresh();
            SelectFile(saved);
            if (!IsCcmx) WhiteDisplayCreated?.Invoke(_requestedKey);
            _catalog.RequestUse(_requestedKey, IsCcmx && !IsSuppliedMatrix ? SelectedTarget?.Instrument.DevicePath : null);
            CreateStatus = $"{(IsCcmx ? "CCMX" : "CCSS")} profile {saved} created and selected for the Calibration page.";
        }
        catch (OperationCanceledException)
        {
            SetCreateError("Profile creation stopped.");
        }
        catch (Exception error) when (error is CorrectionImportException or MeterException or PatternGeneratorException or IOException or UnauthorizedAccessException or TimeoutException or ArgumentException or InvalidOperationException)
        {
            SetCreateError(error.Message);
        }
        finally
        {
            EndStep();
            _create?.Dispose();
            _create = null;
            IsCreating = false;
            SyncHighResolution();
            StartBlockReason = BlockReason();
            StartCommand.NotifyCanExecuteChanged();
        }
    }

    private void SetCreateError(string message)
    {
        CreateStatus = message;
        CreateStatusIsError = true;
    }

    private string BuildSuppliedMatrix(string name, string technology)
    {
        if (!TryReadMatrix(out double[,] matrix, out string? problem)) throw new ArgumentException(problem);
        var target = SelectedTarget!.Instrument;
        string reference = SelectedMethod.Key == "json" ? "Imported XYZ correction matrix" : "User entered 3x3 XYZ correction matrix";
        return MatrixCorrection.Build(name, DisplayTechnologies.ArgyllInstrumentName(target.Model, target.UsbId), technology, reference, matrix, DateTimeOffset.Now);
    }

    private async Task<string> MeasureProfileAsync(string name, string technology, CancellationToken token)
    {
        var creator = new CorrectionCreator(_catalog.Tools!);
        var progress = new Progress<string>(text => CreateStatus = text);
        var reference = SelectedReference!.Instrument;
        string baseFlag = CorrectionLibrary.CcmxBaseDisplayType(technology) == "c" ? "c" : "l";
        try
        {
            IReadOnlyList<PatchReading> referenceReadings = await MeasureWithAsync(reference, baseFlag, HighResolution && !IsCcmx, progress, token);
            var referenceInstrument = new CreationInstrument(
                reference.Kind == MeterKind.Spectrometer ? reference.Model : DisplayTechnologies.ArgyllInstrumentName(reference.Model, reference.UsbId),
                reference.Kind == MeterKind.Spectrometer,
                baseFlag);
            if (!IsCcmx)
            {
                CreateStatus = "Building the CCSS with ccxxmake…";
                return await creator.CreateCcssAsync(name, technology, referenceInstrument, referenceReadings, token);
            }

            var target = SelectedTarget!.Instrument;
            IReadOnlyList<PatchReading> targetReadings = await MeasureWithAsync(target, baseFlag, false, progress, token);
            CreateStatus = "Building the CCMX with ccxxmake…";
            return await creator.CreateCcmxAsync(name, technology, referenceInstrument, referenceReadings,
                new CreationInstrument(DisplayTechnologies.ArgyllInstrumentName(target.Model, target.UsbId), false, baseFlag), targetReadings, token);
        }
        finally
        {
            try
            {
                // End on black, so an emissive panel is not left showing white.
                await _generators.ShowPatchAsync(Patch(0, 0, 0, "Black"), CancellationToken.None);
            }
            catch (PatternGeneratorException)
            {
            }
        }
    }

    private async Task<IReadOnlyList<PatchReading>> MeasureWithAsync(DetectedInstrument instrument, string displayTypeFlag, bool highResolution, IProgress<string> progress, CancellationToken token)
    {
        CreateStatus = $"Starting {instrument.Model}…";
        var options = new SpotreadOptions
        {
            Locator = new ArgyllLocator(AppPaths.ArgyllDirectory),
            Port = instrument.Port,
            Kind = instrument.Kind ?? MeterKind.Colorimeter,
            UsbId = instrument.UsbId,
            Model = instrument.Model,
            PromptHandler = this,
        };
        await using SpotreadPatchReader reader = await SpotreadPatchReader.OpenAsync(options, displayTypeFlag, highResolution, cancellationToken: token);
        await AskStepAsync($"Aim the {instrument.Model} at the patch area of the screen, then press Continue.", token);
        using var cover = _generators.Cover.Begin(PatchCoverage.Cover, Stop);
        return await CorrectionCreator.MeasureAsync(reader, ShowCreationPatchAsync, progress, token);
    }

    /// <summary>
    /// Shows a profiling patch with the shared pattern delay and meter delay: on the TPGC Pattern Generator,
    /// TPGC Companion or a PGenerator the screen is black for the pattern delay first, as in a measured series.
    /// </summary>
    private async Task ShowCreationPatchAsync(CreationPatch patch, CancellationToken token)
    {
        var patternDelay = Math.Clamp(_settings.PatternDelayMilliseconds, 0, AppSettings.MaxPatternDelayMilliseconds);
        var blackFirst = patternDelay > 0 && _generators.Current is { } current && SeriesRunner.ShowsBlackBeforePattern(current);
        if (blackFirst)
        {
            await _generators.ShowPatchAsync(Patch(0, 0, 0, "Black"), token);
            await Task.Delay(patternDelay, token);
        }
        await _generators.ShowPatchAsync(Patch(patch.R * 255, patch.G * 255, patch.B * 255, patch.Name), token);
        await Task.Delay(Math.Max(0, _settings.SettleMilliseconds) + (blackFirst ? 0 : patternDelay), token);
    }

    /// <summary>
    /// A profiling patch, shown as the Calibration page shows its patches (window or constant APL, and
    /// the same HDR mastering metadata) so the correction is made where it is used.
    /// </summary>
    private PatchRequest Patch(double r, double g, double b, string name) => new()
    {
        R = r,
        G = g,
        B = b,
        InputMax = 255,
        WindowPercent = _settings.PatchWindowPercent is >= 1 and <= 100 ? _settings.PatchWindowPercent : 10,
        AplPercent = _settings.MeasurementAplPercent,
        MaxLuminance = MasteringPeak,
        MaxCll = (int)Math.Round(MasteringPeak),
        Signal = _settings.CalibrationSignal switch
        {
            "hdr10" => SignalMode.Hdr10,
            "hlg" => SignalMode.Hlg,
            "dv" => SignalMode.DolbyVision,
            _ => SignalMode.Sdr,
        },
        Name = name,
    };

    private double MasteringPeak => _settings.HdrMasteringPeakNits is >= 100 and <= 10000 ? _settings.HdrMasteringPeakNits : 1000;

    /// <summary>Carries out an instrument's request: shows the refresh patch itself, asks the user for the rest.</summary>
    async Task IMeterPromptHandler.HandleAsync(MeterPrompt prompt, CancellationToken cancellationToken)
    {
        if (prompt.Kind == MeterPromptKind.RefreshCalibration)
        {
            await Dispatcher.UIThread.InvokeAsync(() => _generators.ShowPatchAsync(Patch(204, 204, 204, "Refresh calibration"), cancellationToken));
            await Task.Delay(Math.Max(300, _settings.SettleMilliseconds), cancellationToken);
            return;
        }

        await Dispatcher.UIThread.InvokeAsync(() => _generators.AskUncoveredAsync(() => AskStepAsync(prompt.Message, cancellationToken),
            TimeSpan.FromMilliseconds(Math.Max(300, _settings.SettleMilliseconds)), cancellationToken));
    }

    private Task AskStepAsync(string message, CancellationToken token)
    {
        var step = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _step = step;
        StepMessage = message;
        CreateStatus = message;
        IsAwaitingStep = true;
        var registration = token.Register(() => step.TrySetCanceled(token));
        return step.Task.ContinueWith(t =>
        {
            registration.Dispose();
            return t;
        }, TaskScheduler.Default).Unwrap();
    }

    private void EndStep()
    {
        IsAwaitingStep = false;
        StepMessage = "";
        _step?.TrySetCanceled();
        _step = null;
    }

    [RelayCommand]
    private void Continue()
    {
        var step = _step;
        _step = null;
        IsAwaitingStep = false;
        StepMessage = "";
        CreateStatus = "Measuring…";
        step?.TrySetResult();
    }

    private bool CanStop() => IsCreating;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        _create?.Cancel();
        CreateStatus = "Stopping…";
    }
}
