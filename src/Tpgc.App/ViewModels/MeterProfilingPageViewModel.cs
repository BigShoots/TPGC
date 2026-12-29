using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Controls;
using Tpgc.App.Services;
using Tpgc.Core.Settings;
using Tpgc.Meters;
using Tpgc.Meters.Corrections;

namespace Tpgc.App.ViewModels;

/// <summary>One correction file in the list.</summary>
public sealed record CorrectionRow(CorrectionFile File, string Format, string Name, string Technology, string Detail, string Source, bool IsInUse)
{
    public bool IsCustom => File.Source == CorrectionSource.User;

    /// <summary>A check mark when the meter uses this correction.</summary>
    public string InUseMark => IsInUse ? "✓" : "";
}

/// <summary>A legend entry under the spectral plot.</summary>
public sealed record SpectrumLegendItem(IBrush Brush, string Label, string Peak);

/// <summary>A choice in one of the page's drop-downs.</summary>
public sealed record ProfilingChoice(string Label, string Key)
{
    public override string ToString() => Label;
}

/// <summary>
/// The Meter Profiling workspace: the colorimeter corrections (CCSS spectral samples and CCMX
/// matrices) shipped with the tools and made or imported by the user. Lists them, shows their
/// spectra or matrix, imports (TI3, EDR and spectral CSV are converted to CCSS), renames,
/// deletes and exports them, and creates new ones from meter readings or a supplied matrix.
/// </summary>
public partial class MeterProfilingPageViewModel : PageViewModel
{
    private static readonly Color[] SampleColors =
    [
        Color.Parse("#F14C4C"), Color.Parse("#4CAF50"), Color.Parse("#42A5F5"),
        Color.Parse("#E8E2A0"), Color.Parse("#FF9F68"), Color.Parse("#D29CFF"),
    ];

    private readonly GeneratorService _generators;
    private readonly MeterService _meters;
    private readonly AppSettings _settings;
    private readonly CorrectionCatalog _catalog;
    private DispatcherTimer? _importStatusTimer;
    private Func<Task>? _confirmAction;
    private SpectralCorrection? _shownSpectrum;
    private string? _requestedKey;

    /// <summary>Creates the workspace.</summary>
    /// <param name="generators">Pattern generators: shows the patches while a profile is measured.</param>
    /// <param name="meters">The Calibration page's meter: lists instruments, and must be disconnected while a profile is measured.</param>
    /// <param name="settings">Application settings: patch size, settle time and signal mode.</param>
    /// <param name="catalog">The correction catalogue shared with the Calibration page; null uses <see cref="CorrectionCatalog.Shared"/>.</param>
    public MeterProfilingPageViewModel(GeneratorService generators, MeterService meters, AppSettings settings, CorrectionCatalog? catalog = null)
    {
        _generators = generators;
        _meters = meters;
        _settings = settings;
        _catalog = catalog ?? CorrectionCatalog.Shared;
        SelectedExportFormat = ExportFormats[0];
        SelectedFilter = Filters[0];
        ImportTechnology = Technologies.FirstOrDefault(t => t.Key == DisplayTechnologies.DefaultKey);
        InitialiseCreation();
        RefreshRows();
        _catalog.Changed += () => Dispatcher.UIThread.Post(RefreshRows);
        _meters.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            // A connection stores the display type it used; that is now the one in use.
            if (_meters.Current is not null) _requestedKey = null;
            RefreshRows();
        });
    }

    public override string Title => "Meter Profiling";
    public override string Icon => Icons.Probe;

    /// <summary>Set by the view: asks for a file to open. Arguments: title, patterns. Returns the path or null.</summary>
    public Func<string, string[], Task<string?>>? PickOpenFile { get; set; }

    /// <summary>Set by the view: asks where to save. Arguments: suggested name, extension. Returns the path or null.</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    // ---------------------------------------------------------------- list

    public IReadOnlyList<ProfilingChoice> Filters { get; } =
    [
        new("All profiles", "all"),
        new("Custom profiles", "custom"),
        new("Installed profiles", "installed"),
        new("CCSS only", "ccss"),
        new("CCMX only", "ccmx"),
    ];

    public ObservableCollection<CorrectionRow> Rows { get; } = [];

    /// <summary>Display technologies, for TI3 conversion and profile creation.</summary>
    public IReadOnlyList<DisplayTechnology> Technologies { get; } = DisplayTechnologies.All;

    [ObservableProperty]
    public partial ProfilingChoice SelectedFilter { get; set; } = null!;

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial string CountText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectionIsCustom), nameof(SelectionIsCcmx))]
    [NotifyCanExecuteChangedFor(nameof(UseForMeterCommand), nameof(RenameCommand), nameof(DeleteCommand), nameof(ExportCommand))]
    public partial CorrectionRow? SelectedRow { get; set; }

    public bool HasSelection => SelectedRow is not null;
    public bool SelectionIsCustom => SelectedRow?.IsCustom == true;
    public bool SelectionIsCcmx => SelectedRow?.File.Format == CorrectionFormat.Ccmx;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenameCommand))]
    public partial string RenameText { get; set; } = "";

    [ObservableProperty]
    public partial string ListStatus { get; set; } = "Select a meter profile to inspect, export or use it. Custom profiles can also be renamed and deleted.";

    [ObservableProperty]
    public partial bool ListStatusIsError { get; set; }

    partial void OnSelectedFilterChanged(ProfilingChoice value) => RefreshRows();

    partial void OnSearchTextChanged(string value) => RefreshRows();

    partial void OnSelectedRowChanged(CorrectionRow? value)
    {
        RenameText = value is { IsCustom: true } ? Path.GetFileNameWithoutExtension(value.File.FileName).Replace('_', ' ') : "";
        if (value is not null && value.File.Format == CorrectionFormat.Ccmx) SelectedExportFormat = ExportFormats.First(f => f.Key == "ccmx");
        else if (SelectedExportFormat.Key == "ccmx") SelectedExportFormat = ExportFormats[0];
        ShowPreview(value);
    }

    private void RefreshRows()
    {
        string? keep = SelectedRow?.File.Path;
        string filter = SelectedFilter?.Key ?? "all";
        string search = SearchText.Trim();
        IEnumerable<CorrectionFile> files = _catalog.Files;
        files = filter switch
        {
            "custom" => files.Where(f => f.Source == CorrectionSource.User),
            "installed" => files.Where(f => f.Source == CorrectionSource.Bundled),
            "ccss" => files.Where(f => f.Format == CorrectionFormat.Ccss),
            "ccmx" => files.Where(f => f.Format == CorrectionFormat.Ccmx),
            _ => files,
        };
        string inUse = _requestedKey ?? _settings.MeterCorrection ?? _settings.MeterDisplayType ?? "";
        var rows = files
            .Select(f => ToRow(f, inUse))
            .Where(r => search.Length == 0
                || r.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.Technology.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.File.FileName.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.IsCustom ? 0 : 1)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Rows.Clear();
        foreach (var row in rows) Rows.Add(row);
        int custom = _catalog.Files.Count(f => f.Source == CorrectionSource.User);
        CountText = $"{rows.Count} shown, {custom} custom, {_catalog.Files.Count - custom} installed";
        // Keep the selection; otherwise show the profile in use, or the first one, so the inspector is never blank.
        SelectedRow = (keep is null ? null : Rows.FirstOrDefault(r => string.Equals(r.File.Path, keep, StringComparison.OrdinalIgnoreCase)))
            ?? Rows.FirstOrDefault(r => r.IsInUse) ?? Rows.FirstOrDefault();
    }

    private static CorrectionRow ToRow(CorrectionFile file, string inUseKey)
    {
        string reference = file.Reference.Length > 0 ? "Ref: " + CorrectionLabels.Reference(file.Reference) : "";
        string detail = file.Format == CorrectionFormat.Ccmx && file.Instrument.Length > 0
            ? (reference.Length > 0 ? $"{file.Instrument} · {reference}" : file.Instrument)
            : reference;
        return new CorrectionRow(
            file,
            file.Format == CorrectionFormat.Ccmx ? "CCMX" : "CCSS",
            CorrectionLabels.For(file),
            CorrectionLabels.PrettyTechnology(file.Technology),
            detail,
            file.Source == CorrectionSource.User ? "Custom" : "Installed",
            string.Equals(file.Token, inUseKey, StringComparison.OrdinalIgnoreCase));
    }

    private void SelectFile(string fileName)
    {
        if (SelectedFilter.Key is "installed") SelectedFilter = Filters[0];
        SearchText = "";
        RefreshRows();
        SelectedRow = Rows.FirstOrDefault(r => r.IsCustom && string.Equals(r.File.FileName, fileName, StringComparison.OrdinalIgnoreCase));
    }

    private void SetListStatus(string text, bool error = false)
    {
        ListStatus = text;
        ListStatusIsError = error;
    }

    [RelayCommand]
    private void ReloadList()
    {
        _catalog.Refresh();
        SetListStatus("Profile list reloaded.");
    }

    private bool CanUseForMeter() => SelectedRow is not null;

    /// <summary>Makes the selected correction the Calibration page's display type.</summary>
    [RelayCommand(CanExecute = nameof(CanUseForMeter))]
    private void UseForMeter()
    {
        if (SelectedRow is not { } row) return;
        _requestedKey = row.File.Token;
        _catalog.RequestUse(row.File.Token);
        SetListStatus(_meters.Current is null
            ? $"{row.Name} is now the display type on the Calibration page."
            : $"{row.Name} is now the display type on the Calibration page; it applies when the meter is connected again.");
    }

    private bool CanRename() => SelectedRow is { IsCustom: true } && RenameText.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanRename))]
    private void Rename()
    {
        if (SelectedRow is not { IsCustom: true } row) return;
        try
        {
            string renamed = _catalog.Store.Rename(row.File.FileName, RenameText.Trim());
            _catalog.Refresh();
            SelectFile(renamed);
            SetListStatus($"Renamed to {renamed}.");
        }
        catch (Exception error) when (error is CorrectionImportException or IOException or UnauthorizedAccessException)
        {
            SetListStatus(error.Message, true);
        }
    }

    private bool CanDelete() => SelectedRow is { IsCustom: true };

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        if (SelectedRow is not { IsCustom: true } row) return;
        Ask($"Delete {row.File.FileName}? The file is removed from the corrections folder.", "Delete", () =>
        {
            try
            {
                _catalog.Store.Delete(row.File.FileName);
                SelectedRow = null;
                _catalog.Refresh();
                SetListStatus($"Deleted {row.File.FileName}.");
            }
            catch (Exception error) when (error is CorrectionImportException or IOException or UnauthorizedAccessException)
            {
                SetListStatus(error.Message, true);
            }

            return Task.CompletedTask;
        });
    }

    [RelayCommand]
    private void OpenFolder()
    {
        Directory.CreateDirectory(_catalog.UserDirectory);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = _catalog.UserDirectory, UseShellExecute = true });
    }

    // ---------------------------------------------------------------- export

    public IReadOnlyList<ProfilingChoice> ExportFormats { get; } =
    [
        new("Export CCSS", "ccss"),
        new("Export CCMX", "ccmx"),
        new("Export CSV", "csv"),
        new("Export EDR", "edr"),
    ];

    [ObservableProperty]
    public partial ProfilingChoice SelectedExportFormat { get; set; } = null!;

    private bool CanExport() => SelectedRow is not null;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (SelectedRow is not { } row || PickSaveFile is null) return;
        string format = row.File.Format == CorrectionFormat.Ccmx ? "ccmx" : SelectedExportFormat.Key;
        if (format == "ccmx" && row.File.Format != CorrectionFormat.Ccmx)
        {
            SetListStatus("A CCSS cannot be exported as a CCMX: a matrix needs readings from a specific colorimeter. Create one under Create profile.", true);
            return;
        }

        string baseName = SafeExportName(row.File.FileName);
        try
        {
            string? path = await PickSaveFile(baseName + "." + format, "." + format);
            if (path is null) return;
            switch (format)
            {
                case "ccmx":
                    string matrix = await File.ReadAllTextAsync(row.File.Path);
                    if (MatrixCorrection.Validate(matrix) is { } problem) throw new FormatException(problem);
                    await File.WriteAllTextAsync(path, matrix, new UTF8Encoding(false));
                    break;
                case "csv":
                    await File.WriteAllTextAsync(path, SpectralCsv.FromCorrection(SpectralCorrection.Load(row.File.Path)), new UTF8Encoding(false));
                    break;
                case "edr":
                    await File.WriteAllBytesAsync(path, EdrFile.Write(SpectralCorrection.Load(row.File.Path), baseName, DateTimeOffset.Now));
                    break;
                default:
                    string text = await File.ReadAllTextAsync(row.File.Path);
                    SpectralCorrection.Parse(text);
                    await File.WriteAllTextAsync(path, CorrectionLibrary.NormalizeKeywords(text), new UTF8Encoding(false));
                    break;
            }

            SetListStatus($"Saved {Path.GetFileName(path)}.");
            Tpgc.App.Services.Toasts.Show($"Saved {Path.GetFileName(path)}.");
        }
        catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
        {
            SetListStatus("Export failed: " + error.Message, true);
        }
    }

    private static string SafeExportName(string fileName)
    {
        string name = Path.GetFileNameWithoutExtension(fileName);
        var cleaned = new StringBuilder();
        foreach (char c in name) cleaned.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_');
        string result = cleaned.ToString();
        while (result.Contains("__", StringComparison.Ordinal)) result = result.Replace("__", "_", StringComparison.Ordinal);
        result = result.Trim('_');
        return result.Length > 0 ? result : "ccss_profile";
    }

    // ---------------------------------------------------------------- preview

    [ObservableProperty]
    public partial bool LockXAxis { get; set; } = true;

    [ObservableProperty]
    public partial string PreviewMeta { get; set; } = "Select a CCSS to inspect its spectral curves or a CCMX to inspect its matrix.";

    [ObservableProperty]
    public partial ChartData PreviewChart { get; set; } = ChartData.Empty;

    /// <summary>A faint visible-spectrum band behind the spectral plot.</summary>
    [ObservableProperty]
    public partial IBrush? SpectrumBand { get; set; }

    [ObservableProperty]
    public partial bool ShowSpectrum { get; set; }

    [ObservableProperty]
    public partial bool ShowMatrix { get; set; }

    public ObservableCollection<SpectrumLegendItem> Legend { get; } = [];

    /// <summary>The three matrix rows of a CCMX, formatted.</summary>
    public ObservableCollection<string> MatrixRows { get; } = [];

    [ObservableProperty]
    public partial string MatrixDetails { get; set; } = "";

    partial void OnLockXAxisChanged(bool value)
    {
        if (_shownSpectrum is not null) RenderSpectrum(_shownSpectrum);
    }

    private void ShowPreview(CorrectionRow? row)
    {
        _shownSpectrum = null;
        Legend.Clear();
        MatrixRows.Clear();
        ShowSpectrum = false;
        ShowMatrix = false;
        PreviewChart = ChartData.Empty;
        SpectrumBand = null;
        if (row is null)
        {
            PreviewMeta = "Select a CCSS to inspect its spectral curves or a CCMX to inspect its matrix.";
            return;
        }

        try
        {
            if (row.File.Format == CorrectionFormat.Ccmx)
            {
                MatrixCorrection matrix = MatrixCorrection.Load(row.File.Path);
                string title = matrix.Display.Length > 0 ? matrix.Display : row.File.FileName;
                PreviewMeta = $"{title} | Meter: {(matrix.Instrument.Length > 0 ? matrix.Instrument : "Unknown")} | Reference: {(matrix.Reference.Length > 0 ? matrix.Reference : "Unknown")}";
                foreach (var values in matrix.Matrix)
                {
                    MatrixRows.Add(string.Join("    ", values.Select(v => v.ToString("0.000000", CultureInfo.InvariantCulture).PadLeft(10))));
                }

                var parts = new List<string>();
                if (matrix.Technology.Length > 0) parts.Add("Technology: " + matrix.Technology);
                if (matrix.Created.Length > 0) parts.Add("Created: " + matrix.Created);
                if (matrix.Originator.Length > 0) parts.Add("Made by: " + matrix.Originator);
                MatrixDetails = string.Join("   ", parts);
                ShowMatrix = true;
                return;
            }

            SpectralCorrection spectrum = SpectralCorrection.Load(row.File.Path);
            _shownSpectrum = spectrum;
            RenderSpectrum(spectrum);
            ShowSpectrum = true;
        }
        catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
        {
            PreviewMeta = "This profile cannot be shown: " + error.Message;
        }
    }

    private SpectralCorrection? _comparison;
    private string? _comparisonPath;
    [ObservableProperty]
    public partial string CompareLabel { get; set; } = "Pin for comparison";

    [RelayCommand]
    private void CompareSpectrum()
    {
        if (_shownSpectrum == null) return;
        _comparison = _comparison == null ? _shownSpectrum : null;
        _comparisonPath = _comparison == null ? null : SelectedRow?.File.Path;
        CompareLabel = _comparison == null ? "Pin for comparison" : $"Unpin {SelectedRow?.Name}";
        RenderSpectrum(_shownSpectrum);
    }

    private void RenderSpectrum(SpectralCorrection spectrum)
    {
        var other = _comparisonPath == SelectedRow?.File.Path ? null : _comparison;
        double minNm = LockXAxis ? 380 : Math.Min(spectrum.StartNm, other?.StartNm ?? spectrum.StartNm);
        double maxNm = LockXAxis ? 780 : Math.Max(spectrum.EndNm, other?.EndNm ?? spectrum.EndNm);
        if (!(maxNm > minNm)) (minNm, maxNm) = (380, 780);
        double max = spectrum.MaxValue;
        double yStep = ChartTheme.NiceStep(max / 5);
        double yMax = Math.Ceiling(max / yStep - 1e-9) * yStep;
        bool combinedRgb = spectrum.IsRgbWithoutWhiteEmitter;
        var lines = new List<ChartLine>();
        Legend.Clear();
        for (int i = 0; i < spectrum.Samples.Count; i++)
        {
            var sample = spectrum.Samples[i];
            Color color = SampleColors[i % SampleColors.Length];
            bool isCombined = combinedRgb && i == 3;
            string label = isCombined ? "Combined RGB" : sample.Label;
            var points = new List<Point>(sample.Values.Count);
            for (int j = 0; j < sample.Values.Count && j < spectrum.Wavelengths.Count; j++)
            {
                double nm = spectrum.Wavelengths[j];
                if (nm >= minNm - 1e-9 && nm <= maxNm + 1e-9) points.Add(new Point(nm, sample.Values[j]));
            }

            lines.Add(new ChartLine(label, color, points, Markers: false));
            string peak = !isCombined && sample.PeakNm > 0
                ? $"Peak {Math.Round(sample.PeakNm).ToString(CultureInfo.InvariantCulture)} nm" + (sample.PeakValue > 0 ? " / " + sample.PeakValue.ToString("0.000", CultureInfo.InvariantCulture) : "")
                : "";
            Legend.Add(new SpectrumLegendItem(new SolidColorBrush(color), label, peak));
        }

        if (other is { MaxValue: > 0 })
        {
            double scale = max / other.MaxValue;
            for (int i = 0; i < other.Samples.Count; i++)
            {
                var sample = other.Samples[i];
                var points = other.Wavelengths.Zip(sample.Values, (nm, value) => new Point(nm, value * scale))
                    .Where(p => p.X >= minNm && p.X <= maxNm).ToList();
                lines.Add(new ChartLine("Pinned " + sample.Label, SampleColors[i % SampleColors.Length], points, Dashed: true, Markers: false));
            }
            Legend.Add(new SpectrumLegendItem(new SolidColorBrush(SampleColors[3]), "Dashed", "Pinned profile scaled to the same peak"));
        }
        double xStep = (maxNm - minNm) / 8;
        PreviewChart = new ChartData
        {
            Lines = lines,
            XMin = minNm,
            XMax = maxNm,
            XStep = xStep,
            XTicks = Enumerable.Range(0, 9).Select(i => minNm + i * xStep).ToArray(),
            YMin = 0,
            YMax = yMax > 0 ? yMax : 1,
            YStep = yStep,
            YFormat = yStep >= 1 ? "0" : yStep >= 0.1 ? "0.0" : yStep >= 0.01 ? "0.00" : "0.000",
        };
        SpectrumBand = BuildSpectrumBand(minNm, maxNm);

        var parts = new List<string> { spectrum.Title(SelectedRow?.File.FileName ?? "CCSS profile") };
        if (spectrum.Technology.Length > 0) parts.Add(spectrum.Technology);
        if (spectrum.Reference.Length > 0) parts.Add("Ref: " + CorrectionLabels.Reference(spectrum.Reference));
        parts.Add($"{spectrum.Bands} bands");
        parts.Add($"{Math.Round(spectrum.StartNm).ToString(CultureInfo.InvariantCulture)}-{Math.Round(spectrum.EndNm).ToString(CultureInfo.InvariantCulture)} nm");
        PreviewMeta = string.Join(" · ", parts);
    }

    /// <summary>A horizontal gradient of the visible spectrum from one wavelength to another.</summary>
    private static IBrush BuildSpectrumBand(double minNm, double maxNm)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        };
        for (int i = 0; i <= 40; i++)
        {
            double nm = minNm + (maxNm - minNm) * i / 40.0;
            brush.GradientStops.Add(new GradientStop(WavelengthColor(nm), i / 40.0));
        }

        return brush;
    }

    /// <summary>An approximate display colour for a wavelength, black outside 380 to 780 nm.</summary>
    private static Color WavelengthColor(double nm)
    {
        double r = 0, g = 0, b = 0;
        if (nm is >= 380 and < 440) { r = -(nm - 440) / 60; b = 1; }
        else if (nm is >= 440 and < 490) { g = (nm - 440) / 50; b = 1; }
        else if (nm is >= 490 and < 510) { g = 1; b = -(nm - 510) / 20; }
        else if (nm is >= 510 and < 580) { r = (nm - 510) / 70; g = 1; }
        else if (nm is >= 580 and < 645) { r = 1; g = -(nm - 645) / 65; }
        else if (nm is >= 645 and <= 780) { r = 1; }

        double fade = nm < 420 ? 0.3 + 0.7 * (nm - 380) / 40 : nm > 700 ? 0.3 + 0.7 * (780 - nm) / 80 : 1;
        if (nm < 380 || nm > 780) fade = 0;
        byte Channel(double v) => (byte)Math.Round(255 * Math.Pow(Math.Clamp(v * fade, 0, 1), 0.8));
        return Color.FromRgb(Channel(r), Channel(g), Channel(b));
    }

    // ---------------------------------------------------------------- import

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial string ImportPath { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial string ImportName { get; set; } = "";

    [ObservableProperty]
    public partial DisplayTechnology? ImportTechnology { get; set; }

    [ObservableProperty]
    public partial bool ImportReplace { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial bool IsImporting { get; set; }

    [ObservableProperty]
    public partial string ImportStatus { get; set; } = "";

    [ObservableProperty]
    public partial bool ImportStatusIsError { get; set; }

    [RelayCommand]
    private async Task BrowseImportAsync()
    {
        if (PickOpenFile is null) return;
        string? path = await PickOpenFile("Import a meter profile", ["*.ccss", "*.ccmx", "*.edr", "*.ti3", "*.csv"]);
        if (path is null) return;
        ImportPath = path;
        ImportName = Path.GetFileNameWithoutExtension(path).Replace('_', ' ');
        // A CCSS that names no technology gets the one in the list, so the list starts at Unknown for
        // it and the user picks. Other files keep the usual default.
        bool unnamed = false;
        if (path.EndsWith(".ccss", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                unnamed = CorrectionLabels.IsUnknown(SpectralCorrection.Load(path).Technology);
            }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException)
            {
                // The import itself reports what is wrong with the file.
            }
        }
        ImportTechnology = Technologies.FirstOrDefault(t => t.Key == (unnamed ? "unknown" : DisplayTechnologies.DefaultKey));
    }

    private bool CanImport() => !IsImporting && ImportPath.Length > 0 && ImportName.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        IsImporting = true;
        SetImportStatus("Importing…", false, clear: false);
        try
        {
            byte[] content = await File.ReadAllBytesAsync(ImportPath);
            ImportResult result = await _catalog.Store.ImportAsync(content, Path.GetFileName(ImportPath), ImportName.Trim(), ImportTechnology?.Key, ImportReplace);
            // A CCSS suits any colorimeter, so it becomes the display type at once; a CCMX
            // belongs to one meter and is left for the user to choose.
            bool use = result.Format == CorrectionFormat.Ccss;
            if (use) _requestedKey = "custom_" + result.FileName;
            _catalog.Refresh();
            SelectFile(result.FileName);
            if (use) _catalog.RequestUse(_requestedKey!);
            SetImportStatus($"{result.Message}: {result.FileName}" + (use ? ", selected for measurements" : ""), false, clear: true);
            ImportPath = "";
            ImportName = "";
        }
        catch (Exception error) when (error is CorrectionImportException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            SetImportStatus(error.Message, true, clear: true);
        }
        finally
        {
            IsImporting = false;
        }
    }

    private void SetImportStatus(string text, bool error, bool clear)
    {
        ImportStatus = text;
        ImportStatusIsError = error;
        _importStatusTimer?.Stop();
        if (!clear) return;
        _importStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(error ? 12 : 5) };
        _importStatusTimer.Tick += (_, _) =>
        {
            _importStatusTimer?.Stop();
            ImportStatus = "";
        };
        _importStatusTimer.Start();
    }

    // ---------------------------------------------------------------- confirmation

    [ObservableProperty]
    public partial bool IsConfirmOpen { get; set; }

    [ObservableProperty]
    public partial string ConfirmText { get; set; } = "";

    [ObservableProperty]
    public partial string ConfirmButton { get; set; } = "OK";

    private void Ask(string text, string button, Func<Task> action)
    {
        ConfirmText = text;
        ConfirmButton = button;
        _confirmAction = action;
        IsConfirmOpen = true;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        IsConfirmOpen = false;
        var action = _confirmAction;
        _confirmAction = null;
        if (action is not null) await action();
    }

    [RelayCommand]
    private void CancelConfirm()
    {
        IsConfirmOpen = false;
        _confirmAction = null;
    }
}
