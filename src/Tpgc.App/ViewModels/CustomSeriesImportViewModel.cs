using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Series;

namespace Tpgc.App.ViewModels;

/// <summary>Choices of the import review: bit depth, signal mode and range.</summary>
public static class ImportChoices
{
    public static IReadOnlyList<KeyChoice> Bits { get; } = [new("8-bit", "8"), new("10-bit", "10"), new("12-bit", "12")];
    public static IReadOnlyList<KeyChoice> Modes { get; } = [new("SDR", "sdr"), new("HDR", "hdr"), new("Dolby Vision", "dv")];
    public static IReadOnlyList<KeyChoice> Ranges { get; } = [new("Limited (legal)", "limited"), new("Full", "full")];

    public static KeyChoice Find(IReadOnlyList<KeyChoice> list, string key) => list.FirstOrDefault(c => c.Key == key) ?? list[0];
}

/// <summary>One colour set of a CCFX file in the import review table.</summary>
public sealed partial class ImportSetRow : ObservableObject
{
    public ImportSetRow(CcfxColorSet set)
    {
        Set = set;
        Name = set.Name;
        Bits = ImportChoices.Find(ImportChoices.Bits, CustomSeriesFiles.DetectBits(set.Name).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Mode = ImportChoices.Find(ImportChoices.Modes, CustomSeriesFiles.DetectMode(set.Name));
        Range = ImportChoices.Find(ImportChoices.Ranges, CustomSeriesFiles.DetectRange(set.Name));
    }

    public CcfxColorSet Set { get; }
    public int PatchCount => Set.Patches.Count;
    public IReadOnlyList<KeyChoice> BitChoices => ImportChoices.Bits;
    public IReadOnlyList<KeyChoice> ModeChoices => ImportChoices.Modes;
    public IReadOnlyList<KeyChoice> RangeChoices => ImportChoices.Ranges;

    [ObservableProperty]
    public partial bool Import { get; set; } = true;

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial KeyChoice Bits { get; set; }

    [ObservableProperty]
    public partial KeyChoice Mode { get; set; }

    [ObservableProperty]
    public partial KeyChoice Range { get; set; }
}

/// <summary>
/// The Import Patch Series wizard: CalMAN CSV or ColourSpace CSV (one series, with name, bit depth,
/// mode and range detected from the file and editable) or CalMAN CCFX (many series, each picked and
/// set up in a table).
/// </summary>
public sealed partial class CustomSeriesImportViewModel : ObservableObject
{
    public const string CalmanCsv = "calman_csv";
    public const string ColourSpaceCsv = "colourspace_csv";
    public const string CalmanCcfx = "calman_ccfx";

    private readonly CustomSeriesLibrary _library;
    private readonly string _csvModeFallback;
    private string? _csvText;
    private bool _settingAll;

    public CustomSeriesImportViewModel(CustomSeriesLibrary library, string mode = "sdr")
    {
        _library = library;
        _csvModeFallback = mode == "dv" ? "dv" : "sdr";
        CsvBits = ImportChoices.Bits[1];
        CsvMode = ImportChoices.Modes[0];
        CsvRange = ImportChoices.Ranges[0];
    }

    public IReadOnlyList<KeyChoice> BitChoices => ImportChoices.Bits;
    public IReadOnlyList<KeyChoice> ModeChoices => ImportChoices.Modes;
    public IReadOnlyList<KeyChoice> RangeChoices => ImportChoices.Ranges;

    /// <summary>The parser: calman_csv, colourspace_csv or calman_ccfx.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCalmanCsv), nameof(IsColourSpaceCsv), nameof(IsCcfx))]
    public partial string Format { get; set; } = CalmanCsv;

    public bool IsCalmanCsv
    {
        get => Format == CalmanCsv;
        set { if (value) Format = CalmanCsv; }
    }

    public bool IsColourSpaceCsv
    {
        get => Format == ColourSpaceCsv;
        set { if (value) Format = ColourSpaceCsv; }
    }

    public bool IsCcfx
    {
        get => Format == CalmanCcfx;
        set { if (value) Format = CalmanCcfx; }
    }

    [ObservableProperty]
    public partial string FileName { get; set; } = "";

    [ObservableProperty]
    public partial string HintText { get; set; } = "Pick a format above, then choose a file.";

    /// <summary>A CSV file is loaded and its review is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit), nameof(CommitLabel), nameof(ShowHint))]
    public partial bool HasCsv { get; set; }

    /// <summary>A CCFX file is loaded and its sets are listed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCommit), nameof(CommitLabel), nameof(ShowHint))]
    public partial bool HasCcfx { get; set; }

    public bool CanCommit => HasCsv || HasCcfx;
    public bool ShowHint => !CanCommit;
    public string CommitLabel => HasCcfx ? "Import checked series" : "Import series";

    [ObservableProperty] public partial string CsvName { get; set; } = "";
    [ObservableProperty] public partial KeyChoice CsvBits { get; set; }
    [ObservableProperty] public partial KeyChoice CsvMode { get; set; }
    [ObservableProperty] public partial KeyChoice CsvRange { get; set; }

    public ObservableCollection<ImportSetRow> Sets { get; } = [];

    [ObservableProperty]
    public partial string SetsText { get; set; } = "";

    [ObservableProperty]
    public partial bool SelectAll { get; set; } = true;

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    /// <summary>What the import did, for the manager to show.</summary>
    public string ResultText { get; private set; } = "";

    public Func<string, string[], Task<string?>>? PickOpenFile { get; set; }

    /// <summary>Raised when series were imported and the wizard should close.</summary>
    public event Action? Imported;

    partial void OnFormatChanged(string value)
    {
        Reset();
        HintText = "Choose a file to continue.";
    }

    partial void OnSelectAllChanged(bool value)
    {
        if (_settingAll) return;
        foreach (var s in Sets) s.Import = value;
    }

    private void Reset()
    {
        _csvText = null;
        HasCsv = false;
        HasCcfx = false;
        Sets.Clear();
        FileName = "";
        ErrorText = "";
    }

    [RelayCommand]
    private async Task ChooseFileAsync()
    {
        if (PickOpenFile is null) return;
        var ccfx = Format == CalmanCcfx;
        var path = await PickOpenFile(ccfx ? "Import CalMAN CCFX" : "Import patch list CSV", ccfx ? ["*.ccfx", "*.xml"] : ["*.csv", "*.txt"]);
        if (string.IsNullOrEmpty(path)) return;
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ErrorText = $"Could not read that file: {e.Message}";
            return;
        }
        LoadFile(Path.GetFileName(path), bytes);
    }

    /// <summary>Reads a chosen file with the parser of the selected format and shows its review.</summary>
    public void LoadFile(string fileName, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        Reset();
        FileName = fileName;
        var text = CustomSeriesFiles.DecodeText(bytes);
        if (Format == CalmanCcfx)
        {
            IReadOnlyList<CcfxColorSet> sets;
            try
            {
                sets = CustomSeriesFiles.ParseCcfx(text);
            }
            catch (FormatException)
            {
                ErrorText = "Could not parse that CCFX file.";
                return;
            }
            if (sets.Count == 0)
            {
                ErrorText = "No color sets found in that CCFX file.";
                return;
            }
            foreach (var set in sets)
            {
                var row = new ImportSetRow(set);
                row.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != nameof(ImportSetRow.Import)) return;
                    _settingAll = true;
                    SelectAll = Sets.All(s => s.Import);
                    _settingAll = false;
                };
                Sets.Add(row);
            }
            SelectAll = true;
            SetsText = $"{sets.Count} series found. Check the ones to import; edit name / bit depth / mode / range as needed (auto-set from the set name).";
            HasCcfx = true;
            return;
        }
        _csvText = text;
        CsvName = CustomSeriesLibrary.CleanSeriesName(Path.GetFileNameWithoutExtension(fileName));
        var bits = CustomSeriesFiles.ParseCsv(text, CustomSeriesFiles.DetectBits(fileName, 0)).Bits;
        CsvBits = ImportChoices.Find(ImportChoices.Bits, bits.ToString(System.Globalization.CultureInfo.InvariantCulture));
        CsvMode = ImportChoices.Find(ImportChoices.Modes, CustomSeriesFiles.DetectMode(fileName, _csvModeFallback));
        CsvRange = ImportChoices.Find(ImportChoices.Ranges, CustomSeriesFiles.DetectRange(text, fileName));
        HasCsv = true;
    }

    /// <summary>Adds the reviewed series to the store; false (with a message) when there is nothing to add.</summary>
    public bool Commit()
    {
        ErrorText = "";
        var created = 0;
        var notes = new List<string>();
        if (HasCsv && _csvText is not null)
        {
            var bits = int.Parse(CsvBits.Key, System.Globalization.CultureInfo.InvariantCulture);
            var parsed = CustomSeriesFiles.ParseCsv(_csvText, bits);
            if (parsed.Patches.Count == 0)
            {
                ErrorText = "No patches found in that CSV.";
                return false;
            }
            var added = Add(CsvName, CsvMode.Key, CsvRange.Key, parsed.Patches);
            if (parsed.Truncated) notes.Add($"{(CsvName.Trim().Length > 0 ? CsvName.Trim() : "CSV")}: {parsed.SourceCount} → {added.Patches.Count}");
            created = 1;
        }
        else if (HasCcfx)
        {
            foreach (var row in Sets.Where(s => s.Import))
            {
                var bits = int.Parse(row.Bits.Key, System.Globalization.CultureInfo.InvariantCulture);
                var full = row.Range.Key == "full";
                var patches = row.Set.Patches.Select((p, i) => CustomSeriesFiles.ToPatch(p, bits, full, i)).ToList();
                var name = row.Name.Trim().Length > 0 ? row.Name.Trim() : row.Set.Name;
                var added = Add(name, row.Mode.Key, row.Range.Key, patches);
                if (patches.Count > added.Patches.Count) notes.Add($"{name}: {patches.Count} → {added.Patches.Count}");
                created++;
            }
            if (created == 0)
            {
                ErrorText = "Check at least one series to import.";
                return false;
            }
        }
        else
        {
            ErrorText = "Choose a file first.";
            return false;
        }
        ResultText = notes.Count > 0
            ? $"Imported {created} series (capped at {CustomSeriesLibrary.MaxPatches} patches: {string.Join("; ", notes)})."
            : $"Imported {created} series.";
        return true;
    }

    private CustomPatchSeries Add(string name, string mode, string range, IReadOnlyList<CustomSeriesPatch> patches) =>
        _library.Add(new CustomPatchSeries
        {
            Name = name,
            Category = CustomSeriesFiles.CategoryOf(patches.Take(CustomSeriesLibrary.MaxPatches).ToList()),
            Mode = CustomSeriesKeys.Mode(mode),
            Range = range == "full" ? "full" : "limited",
            Patches = patches,
        });

    [RelayCommand]
    private void CommitAndClose()
    {
        if (Commit()) Imported?.Invoke();
    }
}
