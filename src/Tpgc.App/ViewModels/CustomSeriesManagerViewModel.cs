using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Series;

namespace Tpgc.App.ViewModels;

/// <summary>One series in the Custom Series manager table.</summary>
public sealed record CustomSeriesRow(CustomPatchSeries Series)
{
    public int Id => Series.Id;
    public string Name => Series.Name;
    public string Category => Series.CategoryLabel;
    public string Mode => Series.Mode.ToUpperInvariant();
    public string Range => Series.RangeLabel;
    public string Patches => Series.Patches.Count == 1 ? "1 patch" : $"{Series.Patches.Count} patches";
}

/// <summary>
/// The Custom Series manager of the PGenerator+ meter card, for one category (greyscale or colour):
/// lists the series for the current signal mode and range (or all of them), and loads, edits,
/// exports, deletes, creates and imports series.
/// </summary>
public sealed partial class CustomSeriesManagerViewModel : ObservableObject
{
    private readonly CustomSeriesLibrary _library;
    private readonly Action _saved;

    public CustomSeriesManagerViewModel(CustomSeriesLibrary library, CustomSeriesCategory category, string modeKey, string rangeKey, Action saved)
    {
        _library = library;
        _saved = saved;
        Category = category;
        ModeKey = modeKey;
        RangeKey = rangeKey;
        Refresh();
    }

    public CustomSeriesCategory Category { get; }
    public string ModeKey { get; }
    public string RangeKey { get; }

    public string Title => (Category == CustomSeriesCategory.Color ? "Color" : "Greyscale") + " Custom Series";
    public bool IsGreyscale => Category == CustomSeriesCategory.Greyscale;
    public bool IsColor => Category == CustomSeriesCategory.Color;

    public ObservableCollection<CustomSeriesRow> Rows { get; } = [];

    /// <summary>Off: only series for the current signal mode and output range. On: every series of the category.</summary>
    [ObservableProperty]
    public partial bool ShowAll { get; set; }

    [ObservableProperty]
    public partial string ScopeText { get; set; } = "";

    [ObservableProperty]
    public partial string EmptyText { get; set; } = "";

    [ObservableProperty]
    public partial bool HasRows { get; set; }

    /// <summary>An error, shown in the red status box.</summary>
    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    /// <summary>What the last action did.</summary>
    [ObservableProperty]
    public partial string InfoText { get; set; } = "";

    /// <summary>The series waiting for the user to confirm its deletion.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingDelete), nameof(DeletePrompt))]
    public partial CustomSeriesRow? PendingDelete { get; set; }

    public bool IsConfirmingDelete => PendingDelete is not null;

    public string DeletePrompt => PendingDelete is { } row ? $"Delete \"{row.Name}\" and all its patches? This cannot be undone." : "";

    /// <summary>Opens the editor as a dialog; true when it saved or deleted.</summary>
    public Func<CustomSeriesEditorViewModel, Task<bool>>? ShowEditor { get; set; }

    /// <summary>Opens the import wizard as a dialog; true when series were imported.</summary>
    public Func<CustomSeriesImportViewModel, Task<bool>>? ShowImport { get; set; }

    /// <summary>Picks a file to save: suggested name and extension.</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    /// <summary>Picks a file to open: title and patterns such as "*.csv".</summary>
    public Func<string, string[], Task<string?>>? PickOpenFile { get; set; }

    /// <summary>Loads a series into the page; returns an error, or null when it is loaded.</summary>
    public Func<int, string?>? LoadSeries { get; set; }

    /// <summary>The user asked for a new 3D LUT lattice; the window closes and the 3D LUT workspace opens its lattice generator.</summary>
    public bool LatticeRequested { get; private set; }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void NewLattice()
    {
        LatticeRequested = true;
        CloseRequested?.Invoke();
    }

    /// <summary>Raised when the manager should close (a series was loaded).</summary>
    public event Action? CloseRequested;

    partial void OnShowAllChanged(bool value) => Refresh();

    private string Label => Category == CustomSeriesCategory.Color ? "Color" : "Greyscale";

    /// <summary>Fills the table and the scope text from the store.</summary>
    public void Refresh()
    {
        var scoped = _library.Series.Where(s => s.Category == Category).ToList();
        var listed = ShowAll ? scoped : scoped.Where(s => s.Matches(ModeKey, RangeKey)).ToList();
        var rangeLabel = RangeKey == "full" ? "Full" : "Limited";
        var hidden = scoped.Count - listed.Count;
        ScopeText = ShowAll
            ? $"Showing all {scoped.Count} {Label} series (every mode and range)."
            : $"Showing {ModeKey.ToUpperInvariant()} · {rangeLabel} {Label} series for your current output"
              + (hidden > 0 ? $" — {hidden} other-mode/range series hidden (tick \"Show all\")." : ".");
        var hint = Category == CustomSeriesCategory.Color ? "Use New Color or Import to create one." : "Use New Greyscale or Import to create one.";
        EmptyText = ShowAll
            ? $"No {Label} custom series yet. {hint}"
            : $"No {Label} custom series match your current output ({ModeKey.ToUpperInvariant()} · {rangeLabel}). Tick \"Show all modes & ranges\" to see series for other displays, or create one.";
        Rows.Clear();
        foreach (var s in listed) Rows.Add(new CustomSeriesRow(s));
        HasRows = Rows.Count > 0;
    }

    [RelayCommand]
    private void Load(CustomSeriesRow row)
    {
        ErrorText = "";
        if (_library.ById(row.Id) is null)
        {
            ErrorText = "Series not found.";
            return;
        }
        if (LoadSeries?.Invoke(row.Id) is { } problem)
        {
            ErrorText = problem;
            return;
        }
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    private Task NewSeriesAsync() => OpenEditorAsync(null);

    [RelayCommand]
    private Task EditAsync(CustomSeriesRow row) => OpenEditorAsync(_library.ById(row.Id));

    private async Task OpenEditorAsync(CustomPatchSeries? existing)
    {
        if (ShowEditor is null) return;
        ErrorText = "";
        InfoText = "";
        var editor = new CustomSeriesEditorViewModel(_library, existing, Category, ModeKey, RangeKey)
        {
            PickSaveFile = PickSaveFile,
        };
        if (!await ShowEditor(editor)) return;
        _saved();
        Refresh();
        if (editor.Deleted)
        {
            InfoText = "Custom series deleted.";
            return;
        }
        // A saved series is loaded into the charts straight away, as the WebUI does.
        if (editor.SavedId is { } id)
        {
            var problem = LoadSeries?.Invoke(id);
            InfoText = problem is null ? "Custom series saved and loaded." : "Custom series saved. " + problem;
        }
    }

    [RelayCommand]
    private Task ExportCalmanAsync(CustomSeriesRow row) => ExportAsync(row, CustomSeriesExportFormat.CalmanCsv);

    [RelayCommand]
    private Task ExportColourSpaceAsync(CustomSeriesRow row) => ExportAsync(row, CustomSeriesExportFormat.ColourSpaceCsv);

    private async Task ExportAsync(CustomSeriesRow row, CustomSeriesExportFormat format)
    {
        ErrorText = "";
        InfoText = "";
        if (_library.ById(row.Id) is not { } series)
        {
            ErrorText = "Series not found.";
            return;
        }
        InfoText = await WriteExportAsync(PickSaveFile, series, format, message => ErrorText = message);
    }

    /// <summary>Asks for a file name and writes the export; returns what was done, or "".</summary>
    internal static async Task<string> WriteExportAsync(Func<string, string, Task<string?>>? pick, CustomPatchSeries series,
        CustomSeriesExportFormat format, Action<string> error)
    {
        if (series.Patches.Count == 0)
        {
            error("Add at least one patch before exporting.");
            return "";
        }
        if (pick is null) return "";
        var path = await pick(CustomSeriesFiles.ExportFileName(series.Name, format), ".csv");
        if (string.IsNullOrEmpty(path)) return "";
        try
        {
            await File.WriteAllTextAsync(path, CustomSeriesFiles.Write(series, format));
            return $"Exported to {Path.GetFileName(path)}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error($"The file could not be written: {e.Message}");
            return "";
        }
    }

    [RelayCommand]
    private void Delete(CustomSeriesRow row)
    {
        ErrorText = "";
        InfoText = "";
        PendingDelete = row;
    }

    [RelayCommand]
    private void ConfirmDelete()
    {
        if (PendingDelete is not { } row) return;
        PendingDelete = null;
        if (_library.Remove(row.Id))
        {
            _saved();
            InfoText = "Custom series deleted.";
        }
        Refresh();
    }

    [RelayCommand]
    private void CancelDelete() => PendingDelete = null;

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (ShowImport is null) return;
        ErrorText = "";
        InfoText = "";
        var wizard = new CustomSeriesImportViewModel(_library) { PickOpenFile = PickOpenFile };
        if (!await ShowImport(wizard)) return;
        _saved();
        Refresh();
        InfoText = wizard.ResultText;
    }
}
