using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Controls;
using Tpgc.App.Services;
using Tpgc.Core.Patterns;
using Tpgc.Calibration.Profiling;
using Tpgc.Core.Color;

namespace Tpgc.App.ViewModels;

/// <summary>A stored profile in the history list.</summary>
public sealed class IccProfileItem(IccProfileEntry entry)
{
    public IccProfileEntry Entry { get; } = entry;
    public string Name => Entry.Name;

    /// <summary>Local short date and time of the file.</summary>
    public string DateText => Entry.Modified == default
        ? "date unknown"
        : Entry.Modified.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>What the profile holds, for example "HDR10 · cLUT · MHC2".</summary>
    public string Details => string.Join(" · ", new[]
    {
        Entry.SignalMode == "sdr" ? "SDR" : "HDR10",
        Entry.HasClut ? "cLUT" : Entry.HasMatrix ? "Matrix" : "",
        Entry.HasMhc2 ? "MHC2" : "",
        Entry.HasVcgt ? "VCGT" : "",
        Entry.HasValidation ? "" : "no self-check",
    }.Where(s => s.Length > 0));

    public bool IsFineTuned => Entry.FineTuned;

    /// <summary>The profile embeds its characterization and has a stage Fine tune can edit.</summary>
    public bool IsTunable => Entry.Tunable;
}

/// <summary>A reading in the readings table.</summary>
public sealed record ProfileReadingRow(string Name, string Rgb, string Luminance, string X, string Y)
{
    public static ProfileReadingRow From(ProfileReading r)
    {
        static string F(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
        double sum = r.X + r.Y + r.Z;
        return new ProfileReadingRow(
            r.Name,
            string.Create(CultureInfo.InvariantCulture, $"{r.RCode} {r.GCode} {r.BCode}"),
            F(r.Y, "0.0000"),
            sum > 0 ? F(r.X / sum, "0.0000") : "-",
            sum > 0 ? F(r.Y / sum, "0.0000") : "-");
    }
}

/// <summary>A patch of the self-check with its fit error.</summary>
public sealed record FitErrorRow(string Index, string Name, string Rgb, string DeltaE, IBrush DeltaEBrush, IBrush Swatch);

public partial class DisplayProfilingPageViewModel
{
    // ---- Profile history ----

    public ObservableCollection<IccProfileItem> Profiles { get; } = [];

    [ObservableProperty]
    public partial string HistoryStatus { get; set; } = "";

    public bool HasHistoryStatus => HistoryStatus.Length > 0;

    partial void OnHistoryStatusChanged(string value) => OnPropertyChanged(nameof(HasHistoryStatus));

    [ObservableProperty]
    public partial IccProfileItem? SelectedProfile { get; set; }

    partial void OnSelectedProfileChanged(IccProfileItem? value)
    {
        LoadReport(value);
        InstallReportCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Reloads the history list, selecting <paramref name="select"/> or keeping the selection.</summary>
    public void RefreshProfiles(string? select = null)
    {
        var keep = select ?? SelectedProfile?.Name;
        IReadOnlyList<IccProfileEntry> list;
        try
        {
            list = Library.List();
            HistoryStatus = list.Count == 0 ? "No ICC profiles have been created yet." : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            list = [];
            HistoryStatus = "Could not load created profiles.";
        }
        Profiles.Clear();
        foreach (var entry in list) Profiles.Add(new IccProfileItem(entry));
        FillPreconditionChoices();
        var found = Profiles.FirstOrDefault(p => p.Name == keep);
        if (ReferenceEquals(found, SelectedProfile)) LoadReport(found);
        else SelectedProfile = found;
        RefreshCommands();
    }

    private bool CanUseProfile(IccProfileItem? item) => item is not null;

    private bool CanSelfCheck(IccProfileItem? item) => item?.Entry.HasValidation == true;

    private bool CanMakeCube(IccProfileItem? item) => !IsRunning && item?.Entry.CanConvert == true;

    private bool CanDeleteProfile(IccProfileItem? item) => !IsRunning && item is not null;

    private bool CanInstallProfile(IccProfileItem? item) =>
        !IsRunning && !IsInstalling && !IsFineTuning && item is not null &&
        (OperatingSystem.IsWindows() ? AppPaths.WindowsProfileLoaderExecutable is not null
            : _generators.Current is Tpgc.PatchGenerator.BuiltInPatchGenerator);

    /// <summary>Asks which display should receive the Windows profile.</summary>
    public Func<string, IReadOnlyList<ProfileDisplay>, Task<ProfileDisplay?>>? PickInstallDisplay { get; set; }

    /// <summary>A profile install is being prepared or applied.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallProfileCommand), nameof(InstallReportCommand), nameof(FineTuneCommand))]
    public partial bool IsInstalling { get; set; }

    /// <summary>What Install &amp; Apply does, or why it is unavailable.</summary>
    public string InstallTip => OperatingSystem.IsWindows()
        ? AppPaths.WindowsProfileLoaderExecutable is not null
            ? "Choose the display and apply the profile using the TPGC ICC Profile Loader."
            : "The TPGC ICC Profile Loader is missing from this installation."
        : _generators.Current is Tpgc.PatchGenerator.BuiltInPatchGenerator
            ? "Apply the profile to the display where the built-in pattern generator is running."
            : "Start the built-in pattern generator on the display that should receive the profile.";

    /// <summary>Installs the profile and applies it to the chosen display.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallProfile))]
    private async Task InstallProfileAsync(IccProfileItem? item)
    {
        if (item is null || Library.PathOf(item.Name) is not { } path) return;
        ErrorText = "";
        IsInstalling = true;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var loader = AppPaths.WindowsProfileLoaderExecutable
                    ?? throw new PatternGeneratorException("The TPGC ICC Profile Loader is missing from this installation.");
                var displays = WindowsProfileLoader.Displays();
                if (displays.Count == 0) throw new PatternGeneratorException("Windows did not report any active displays.");
                if (PickInstallDisplay is not { } pick || await pick(item.Name, displays) is not { } display) return;
                StatusText = "Applying " + item.Name + " to " + display.Label + "...";
                await WindowsProfileLoader.InstallAsync(loader, path, display);
                StatusText = item.Name + " applied to " + display.Label + ".";
            }
            else if (_generators.Current is Tpgc.PatchGenerator.BuiltInPatchGenerator generator)
            {
                StatusText = "Installing and applying " + item.Name + "...";
                var message = await generator.InstallProfileAsync(item.Name, await File.ReadAllBytesAsync(path));
                StatusText = item.Name + ": " + message;
            }
            else return;
            Toasts.Show("Installed and applied " + item.Name + ".");
        }
        catch (Exception error) when (error is PatternGeneratorException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusText = "";
            ErrorText = "The profile could not be installed: " + error.Message;
        }
        finally
        {
            IsInstalling = false;
        }
    }

    private bool CanInstallReport() => CanInstallProfile(SelectedProfile);

    /// <summary>Install &amp; Apply for the profile shown in the Profile check panel.</summary>
    [RelayCommand(CanExecute = nameof(CanInstallReport))]
    private Task InstallReportAsync() => InstallProfileAsync(SelectedProfile);

    /// <summary>Shows the saved self-check of a profile.</summary>
    [RelayCommand(CanExecute = nameof(CanSelfCheck))]
    private void SelfCheck(IccProfileItem? item)
    {
        if (item is null) return;
        if (ReferenceEquals(SelectedProfile, item)) LoadReport(item);
        else SelectedProfile = item;
        ReportTab = 0;
    }

    /// <summary>Saves a copy of a profile where the user chooses.</summary>
    [RelayCommand(CanExecute = nameof(CanUseProfile))]
    private async Task SaveProfileAsync(IccProfileItem? item)
    {
        if (item is null || PickSaveFile is null || Library.PathOf(item.Name) is not { } source) return;
        var target = await PickSaveFile(item.Name, ".icc");
        if (target is null) return;
        try
        {
            File.Copy(source, target, overwrite: true);
            StatusText = "Saved " + Path.GetFileName(target) + ".";
            Tpgc.App.Services.Toasts.Show(StatusText);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = "The profile could not be saved: " + error.Message;
        }
    }

    /// <summary>Opens the profile folder in the file manager.</summary>
    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(Library.Directory);
            OpenFolderAction(Library.Directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ErrorText = "The profile folder could not be opened: " + error.Message;
        }
    }

    // ---- Delete ----

    [ObservableProperty]
    public partial IccProfileItem? PendingDelete { get; set; }

    [ObservableProperty]
    public partial bool IsDeleteOpen { get; set; }

    public string DeleteMessage => PendingDelete is { } p
        ? $"Delete {p.Name}? Its self-check, saved readings and .ti3 are deleted with it."
        : "";

    partial void OnPendingDeleteChanged(IccProfileItem? value) => OnPropertyChanged(nameof(DeleteMessage));

    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private void DeleteProfile(IccProfileItem? item)
    {
        if (item is null) return;
        PendingDelete = item;
        IsDeleteOpen = true;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        IsDeleteOpen = false;
        PendingDelete = null;
    }

    [RelayCommand]
    private void ConfirmDelete()
    {
        IsDeleteOpen = false;
        if (PendingDelete is not { } item) return;
        PendingDelete = null;
        try
        {
            Library.Delete(item.Name);
            StatusText = "Deleted " + item.Name + ".";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = "The profile could not be deleted: " + error.Message;
        }
        RefreshProfiles();
        RefreshReuse();
    }

    // ---- 3D LUT from a profile ----

    [ObservableProperty]
    public partial bool IsCubeOpen { get; set; }

    [ObservableProperty]
    public partial string CubeMessage { get; set; } = "";

    private IccCubeResult? _cube;

    /// <summary>Converts a profile into a 65-point .cube in the 3D LUT library.</summary>
    [RelayCommand(CanExecute = nameof(CanMakeCube))]
    private async Task MakeCubeAsync(IccProfileItem? item)
    {
        if (item is null || Library.PathOf(item.Name) is not { } path) return;
        ErrorText = "";
        try
        {
            var result = await Task.Run(() => IccCubeConverter.ConvertToLibrary(path, _lutDirectory, 65));
            _cube = result;
            string n = result.Size.ToString(CultureInfo.InvariantCulture);
            CubeMessage = $"Converted {item.Name} ({(result.SignalMode == "sdr" ? "SDR" : "HDR10")}, "
                + $"{(result.Method == "clut" ? "BToA cLUT" : "matrix/TRC")}) into the {n}×{n}×{n} 3D LUT {result.FileName}. "
                + "It is listed in the 3D LUT workspace library.";
            IsCubeOpen = true;
        }
        catch (Exception error) when (error is IccProfileException or IOException or UnauthorizedAccessException)
        {
            ErrorText = "The 3D LUT could not be made: " + error.Message;
        }
    }

    [RelayCommand]
    private async Task SaveCubeAsync()
    {
        if (_cube is not { } cube || PickSaveFile is null) return;
        var target = await PickSaveFile(cube.FileName, ".cube");
        if (target is null) return;
        try
        {
            File.Copy(cube.Path, target, overwrite: true);
            StatusText = "Saved " + Path.GetFileName(target) + ".";
            Tpgc.App.Services.Toasts.Show(StatusText);
            IsCubeOpen = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ErrorText = "The 3D LUT could not be saved: " + error.Message;
        }
    }

    [RelayCommand]
    private void CloseCube() => IsCubeOpen = false;

    /// <summary>Set by the main window: shows a library LUT (by file name) in the 3D LUT workspace viewer.</summary>
    public Action<string>? ViewInLutWorkspace { get; set; }

    [RelayCommand]
    private void ViewCube()
    {
        if (_cube is not { } cube || ViewInLutWorkspace is null) return;
        IsCubeOpen = false;
        ViewInLutWorkspace(cube.FileName);
    }

    // ---- Readings table ----

    /// <summary>The readings of the run in progress, or the saved readings of the selected profile.</summary>
    public ObservableCollection<ProfileReadingRow> LiveReadings { get; } = [];

    /// <summary>0 = profile-fit errors, 1 = readings, 2 = report details.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowErrorsTable), nameof(ShowReadingsTable), nameof(ShowDetailsTable))]
    public partial int ReportTab { get; set; }

    public bool ShowErrorsTable => ReportTab == 0;
    public bool ShowReadingsTable => ReportTab == 1;
    public bool ShowDetailsTable => ReportTab == 2;

    partial void OnIsRunningChanged(bool value)
    {
        Tpgc.Calibration.Runner.MeasurementActivity.Shared.Set("display-profiling", value, "Display Profiling", () => _run?.Cancel());
        if (value) ReportTab = 1;
    }

    // ---- Profile check report ----

    [ObservableProperty]
    public partial ProfileReport? Report { get; set; }

    public bool HasReport => Report is not null;
    public bool HasValidation => Report?.Validation is not null;

    public string ReportTitle => Report?.Entry.Name ?? _measurementChartTitle ?? "Profile check";

    public string ReportEmptyText => _measurementChartTitle is not null
        ? "Primaries, white and grey response update as their patches are measured."
        : Profiles.Count == 0 ? "Start profiling to see measured primaries, white and grey response."
        : "Select a profile in the history to see its self-check.";

    public string FitChartEmptyText => Report is null
        ? "Available after the profile is built and checked."
        : "No saved profile-fit results.";

    public string RatingText => Report?.Validation is { } v ? v.Grade + " profile fit" : Report is null ? "" : "No saved self-check";

    public IBrush RatingBrush => Report?.Validation?.Grade switch
    {
        "Excellent" or "Good" => new SolidColorBrush(ChartTheme.Good),
        "Fair" => new SolidColorBrush(ChartTheme.Fair),
        "Poor" => new SolidColorBrush(ChartTheme.Poor),
        _ => new SolidColorBrush(ChartTheme.Label),
    };

    private static string De(double? value) => value is { } v ? v.ToString("0.000", CultureInfo.InvariantCulture) : "-";

    public string AverageText => De(Report?.Validation?.AverageDe00);
    public string RmsText => De(Report?.Validation?.RmsDe00);
    public string PeakText => De(Report?.Validation?.PeakDe00);
    public string MedianText => De(Report?.Validation?.MedianDe00);
    public string P95Text => De(Report?.Validation?.P95De00);

    public string MetaLine => Report?.Validation?.MetaLine ?? "";
    public string StructureLine => Report?.Validation?.StructureLine ?? "";
    public string CharacterizationLine => Report?.Validation?.CharacterizationLine ?? "";
    public string DistributionLine => Report?.Validation?.DistributionLine ?? "";
    public string Mhc2Line => Report?.Validation?.Mhc2Line ?? "";
    public bool HasMhc2Line => Mhc2Line.Length > 0;
    public string ReportNote => Report?.Validation?.Note ?? "";
    public string RatingScale => IccValidation.RatingScale;

    /// <summary>The settings the profile was built with, from its saved readings.</summary>
    public string BuildLine
    {
        get
        {
            if (Report?.Measurements?.BuildConfig is not { } c) return "";
            var parts = new List<string> { c.Category.Label, c.Model.ShortLabel, IccCatalog.TableResolutions.FirstOrDefault(r => r.Key == c.ProfileQuality)?.Label + " resolution" };
            if (!c.Category.Hdr) parts.Add(c.CalibrationMode == "none" ? "no calibration" : (c.CalibrationMode == "vcgt" ? "VCGT to " : "calibrated to ") + IccCatalog.TransferShortLabel(c.TargetTransfer));
            if (c.MeterName.Length > 0) parts.Add(c.MeterName);
            if (Report.Measurements.Created != default) parts.Add("measured " + Report.Measurements.Created.ToLocalTime().ToString("g", CultureInfo.CurrentCulture));
            return "Built as " + string.Join("; ", parts.Where(p => !string.IsNullOrEmpty(p))) + ".";
        }
    }

    public ObservableCollection<FitErrorRow> FitErrors { get; } = [];

    public string FitErrorsEmptyText => Report is null ? "No profile yet. Build or open one to list its fit errors." : FitErrors.Count == 0 ? "No per-patch error details were returned." : "";

    [ObservableProperty]
    public partial BarChartData? WorstChart { get; set; }

    [ObservableProperty]
    public partial ChartData? CumulativeChart { get; set; }

    [ObservableProperty]
    public partial CieChartData? GamutChart { get; set; }

    [ObservableProperty]
    public partial ChartData? ResponseChart { get; set; }

    [ObservableProperty]
    public partial string ResponseChartTitle { get; set; } = "Grey response";

    private readonly List<ProfileRow> _measurementChartRows = [];
    private string? _measurementChartTitle;
    private bool _measurementChartHdr;

    private void BeginMeasurementCharts(IccCategory category, string title)
    {
        _measurementChartRows.Clear();
        _measurementChartTitle = title;
        _measurementChartHdr = category.Hdr;
        ResponseChartTitle = "Measured grey response (cd/m²)";
        ResponseChart = null;
        UpdateMeasurementGamut();
        OnPropertyChanged(nameof(ReportTitle));
        OnPropertyChanged(nameof(ReportEmptyText));
    }

    private void AddMeasurementReading(ProfileReading reading)
    {
        LiveReadings.Add(ProfileReadingRow.From(reading));
        // Use the same characterization patches as the saved charts.
        if (reading.Name == IccMeasurement.MetadataWhiteName || Mhc2ActivePath.IsMhc2ReadingName(reading.Name)
            || ProfileData.ToRow(reading) is not { } row) return;

        bool neutral = row.R == row.G && row.G == row.B;
        bool gamutAnchor = (row.R is 0 or 1) && (row.G is 0 or 1) && (row.B is 0 or 1)
            && (row.R + row.G + row.B is 1 or 3);
        if (!neutral && !gamutAnchor) return;

        _measurementChartRows.Add(row);
        if (gamutAnchor) UpdateMeasurementGamut();
        if (neutral)
        {
            var points = IccProfileReport.MeasuredNeutral(_measurementChartRows)
                .Select(p => new Point(p.Signal * 100, p.Nits)).ToList();
            double peak = points.Max(p => p.Y);
            double top = peak > 0 ? NiceTop(peak) : 1;
            ResponseChart = new ChartData
            {
                Lines = [new ChartLine("Measured", ChartTheme.Measured, points)],
                XMin = 0, XMax = 100, XStep = 10,
                YMin = 0, YMax = top, YStep = top / 5,
            };
        }
    }

    private void UpdateMeasurementGamut() =>
        GamutChart = BuildGamutChart(_measurementChartHdr, _settings.SelectedWhite,
            ProfileData.ExactAnchor(_measurementChartRows, 1, 0, 0),
            ProfileData.ExactAnchor(_measurementChartRows, 0, 1, 0),
            ProfileData.ExactAnchor(_measurementChartRows, 0, 0, 1),
            ProfileData.ExactAnchor(_measurementChartRows, 1, 1, 1));

    private void LoadReport(IccProfileItem? item)
    {
        ProfileReport? report = null;
        if (item is not null)
        {
            try
            {
                report = IccProfileReport.Load(Library, item.Entry);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                report = null;
            }
        }
        _measurementChartTitle = null;
        _measurementChartRows.Clear();
        Report = report;
        FitErrors.Clear();
        if (report?.Validation is { } v)
        {
            var patches = v.AllPatches.Count > 0 ? v.AllPatches : v.WorstPatches;
            foreach (var p in patches.OrderByDescending(p => p.De00))
            {
                FitErrors.Add(new FitErrorRow(
                    p.Index.ToString(CultureInfo.InvariantCulture),
                    p.Name,
                    IccProfileReport.RgbLabel(p.Rgb),
                    p.De00.ToString("0.000", CultureInfo.InvariantCulture),
                    new SolidColorBrush(ChartTheme.ErrorColor(p.De00)),
                    new SolidColorBrush(DeviceColor(p.Rgb))));
            }
        }
        if (!IsRunning)
        {
            LiveReadings.Clear();
            if (report?.Measurements is { } saved)
                foreach (var r in saved.Readings) LiveReadings.Add(ProfileReadingRow.From(r));
        }
        WorstChart = report?.Validation is { } w ? BuildWorstChart(w) : null;
        CumulativeChart = report?.Validation is { } c ? BuildCumulativeChart(c) : null;
        GamutChart = report is null ? null : BuildGamutChart(report.Hdr, report.Measurements?.BuildConfig?.TargetWhite,
            report.Summary?.Red, report.Summary?.Green, report.Summary?.Blue, report.Summary?.White);
        ResponseChart = report is null ? null : BuildResponseChart(report);
        ResponseChartTitle = report is null ? "Grey response"
            : report.Hdr ? "Grey response (cd/m², PQ target)"
            : report.Vcgt is not null ? "Grey response and VCGT curves (%)"
            : "Grey response (% of white)";
        foreach (var name in new[]
                 {
                     nameof(HasReport), nameof(HasValidation), nameof(ReportTitle), nameof(ReportEmptyText), nameof(RatingText), nameof(RatingBrush),
                     nameof(AverageText), nameof(RmsText), nameof(PeakText), nameof(MedianText), nameof(P95Text), nameof(MetaLine),
                     nameof(StructureLine), nameof(CharacterizationLine), nameof(DistributionLine), nameof(Mhc2Line), nameof(HasMhc2Line),
                     nameof(ReportNote), nameof(BuildLine), nameof(FitErrorsEmptyText), nameof(FitChartEmptyText),
                 })
        {
            OnPropertyChanged(name);
        }
    }

    private static Color DeviceColor(IReadOnlyList<double> rgb)
    {
        static byte B(double percent) => (byte)Math.Clamp(Math.Round(percent * 2.55), 0, 255);
        return rgb.Count >= 3 ? Color.FromRgb(B(rgb[0]), B(rgb[1]), B(rgb[2])) : Colors.Gray;
    }

    private static BarChartData BuildWorstChart(IccValidation v)
    {
        var worst = v.WorstPatches.Count > 0 ? v.WorstPatches : v.AllPatches.OrderByDescending(p => p.De00).Take(10).ToList();
        return new BarChartData
        {
            Bars = worst.Take(12).Select(p =>
            {
                var colour = DeviceColor(p.Rgb);
                return new ChartBar("#" + p.Index.ToString(CultureInfo.InvariantCulture), p.De00, ChartTheme.ErrorColor(p.De00), colour, colour);
            }).ToList(),
            Guides = BarChartData.ErrorGuides,
            ValueFormat = "0.00",
            MinimumTop = 3,
        };
    }

    private static ChartData BuildCumulativeChart(IccValidation v)
    {
        var errors = (v.AllPatches.Count > 0 ? v.AllPatches : v.WorstPatches).Select(p => p.De00).ToList();
        var points = IccProfileReport.Cumulative(errors);
        double top = Math.Max(3, Math.Ceiling(Math.Max(v.PeakDe00, errors.DefaultIfEmpty(0).Max())));
        return new ChartData
        {
            Lines = points.Count == 0 ? [] : [new ChartLine("Patches at or below ΔE00", ChartTheme.Measured, points.Select(p => new Point(p.DeltaE, p.Percent)).ToList(), Markers: false)],
            XMin = 0,
            XMax = top,
            XStep = top <= 6 ? 1 : top <= 12 ? 2 : 5,
            YMin = 0,
            YMax = 100,
            YStep = 20,
            Annotation = v.Distribution is { } d
                ? string.Create(CultureInfo.InvariantCulture, $"≤1: {d.Within1Percent:0.0}%   ≤2: {d.Within2Percent:0.0}%   ≤3: {d.Within3Percent:0.0}%")
                : "",
        };
    }

    private static CieChartData BuildGamutChart(bool hdr, Chromaticity? selected, ProfileRow? red, ProfileRow? green, ProfileRow? blue, ProfileRow? white)
    {
        var space = hdr ? RgbColorSpace.Bt2020 : RgbColorSpace.Bt709;
        var points = new List<CiePoint>();
        void Add(string name, Chromaticity target, ProfileRow? row, Color colour)
        {
            if (row is null) return;
            var xy = IccProfileReport.Chromaticity(row);
            points.Add(new CiePoint(name, target.X, target.Y, xy?.X, xy?.Y, colour));
        }
        Add("Red", space.Red, red, ChartTheme.Red);
        Add("Green", space.Green, green, ChartTheme.Green);
        Add("Blue", space.Blue, blue, ChartTheme.Blue);
        var targetWhite = selected ?? space.White;
        Add("White", targetWhite, white, ChartTheme.Measured);
        return new CieChartData
        {
            Gamut = [new Point(space.Red.X, space.Red.Y), new Point(space.Green.X, space.Green.Y), new Point(space.Blue.X, space.Blue.Y)],
            GamutName = hdr ? "BT.2020" : "BT.709 / sRGB",
            WhitePoint = new Point(targetWhite.X, targetWhite.Y),
            Points = points,
        };
    }

    private static ChartData BuildResponseChart(ProfileReport report)
    {
        var lines = new List<ChartLine>();
        var neutral = report.Neutral;
        if (report.Hdr)
        {
            double white = report.Summary?.White.Y ?? 0;
            double top = white > 0 ? NiceTop(white) : 1000;
            if (neutral.Count > 0)
            {
                lines.Add(new ChartLine("Target (PQ)", ChartTheme.Target, neutral.Select(p => new Point(p.SignalPercent, p.TargetNits)).ToList(), Dashed: true, Markers: false));
                lines.Add(new ChartLine("Measured", ChartTheme.Measured, neutral.Select(p => new Point(p.SignalPercent, p.Nits)).ToList()));
            }
            return new ChartData { Lines = lines, XMin = 0, XMax = 100, XStep = 10, YMin = 0, YMax = top, YStep = top / 5 };
        }
        if (neutral.Count > 0 && report.Summary is { } s && s.White.Y > 0)
        {
            double white = s.White.Y;
            lines.Add(new ChartLine("Target (" + IccCatalog.TransferShortLabel(report.TargetTransfer) + ")", ChartTheme.Target,
                neutral.Select(p => new Point(p.SignalPercent, 100 * p.TargetNits / white)).ToList(), Dashed: true, Markers: false));
            lines.Add(new ChartLine("Measured", ChartTheme.Measured, neutral.Select(p => new Point(p.SignalPercent, 100 * p.Nits / white)).ToList()));
        }
        if (report.Vcgt is { Length: 3 } vcgt)
        {
            var colours = new[] { ChartTheme.Red, ChartTheme.Green, ChartTheme.Blue };
            var tags = new[] { "R", "G", "B" };
            for (int c = 0; c < 3; c++)
            {
                lines.Add(new ChartLine("VCGT " + tags[c], colours[c],
                    IccProfileReport.Sample(vcgt[c]).Select(p => new Point(p.Input * 100, p.Output * 100)).ToList(), Markers: false, Tag: tags[c]));
            }
        }
        double? gamma = report.Summary is { } sum ? IccProfileReport.AverageGamma(neutral, sum.Black.Y) : null;
        return new ChartData
        {
            Lines = lines,
            XMin = 0,
            XMax = 100,
            XStep = 10,
            YMin = 0,
            YMax = 100,
            YStep = 20,
            Annotation = gamma is { } g ? string.Create(CultureInfo.InvariantCulture, $"Average gamma {g:0.00}") : "",
        };
    }

    private static double NiceTop(double value)
    {
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(value)));
        foreach (var step in new[] { 1.0, 2.0, 2.5, 5.0, 10.0 })
            if (step * magnitude >= value) return step * magnitude;
        return 10 * magnitude;
    }
}
