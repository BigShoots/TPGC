using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Series;

namespace Tpgc.App.ViewModels;

/// <summary>
/// One patch row of the custom series editor. The 8-bit and 10-bit codes follow each other as they
/// are typed; a greyscale row has one code of each depth for all three channels.
/// </summary>
public sealed partial class CustomPatchRow : ObservableObject
{
    private readonly int[] _c8 = new int[3];
    private readonly int[] _c10 = new int[3];
    private readonly double?[] _c12 = new double?[3];
    private bool _syncing;

    public CustomPatchRow(CustomSeriesPatch patch, Action changed)
    {
        Changed = changed;
        _syncing = true;
        Name = patch.Name;
        _c8[0] = patch.R8; _c8[1] = patch.G8; _c8[2] = patch.B8;
        _c10[0] = patch.R10; _c10[1] = patch.G10; _c10[2] = patch.B10;
        _c12[0] = patch.R12; _c12[1] = patch.G12; _c12[2] = patch.B12;
        R8 = Text(patch.R8); G8 = Text(patch.G8); B8 = Text(patch.B8);
        R10 = Text(patch.R10); G10 = Text(patch.G10); B10 = Text(patch.B10);
        Grey8 = Text(patch.G8);
        Grey10 = Text(patch.G10);
        TargetX = patch.TargetX?.ToString("R", CultureInfo.InvariantCulture) ?? "";
        TargetY = patch.TargetY?.ToString("R", CultureInfo.InvariantCulture) ?? "";
        TargetNits = patch.TargetNits?.ToString("R", CultureInfo.InvariantCulture) ?? "";
        _syncing = false;
    }

    internal Action Changed { get; set; }

    [ObservableProperty]
    public partial int Number { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty] public partial string R8 { get; set; } = "0";
    [ObservableProperty] public partial string G8 { get; set; } = "0";
    [ObservableProperty] public partial string B8 { get; set; } = "0";
    [ObservableProperty] public partial string R10 { get; set; } = "0";
    [ObservableProperty] public partial string G10 { get; set; } = "0";
    [ObservableProperty] public partial string B10 { get; set; } = "0";
    [ObservableProperty] public partial string Grey8 { get; set; } = "0";
    [ObservableProperty] public partial string Grey10 { get; set; } = "0";

    /// <summary>Explicit target chromaticity; blank means worked out from the codes.</summary>
    [ObservableProperty] public partial string TargetX { get; set; } = "";
    [ObservableProperty] public partial string TargetY { get; set; } = "";

    /// <summary>Explicit HDR target luminance in cd/m2; blank means worked out from the codes.</summary>
    [ObservableProperty] public partial string TargetNits { get; set; } = "";

    private static string Text(int code) => code.ToString(CultureInfo.InvariantCulture);

    partial void OnNameChanged(string value) => Touch();
    partial void OnTargetXChanged(string value) => Touch();
    partial void OnTargetYChanged(string value) => Touch();
    partial void OnTargetNitsChanged(string value) => Touch();
    partial void OnR8Changed(string value) => SetCode(0, value, false);
    partial void OnG8Changed(string value) => SetCode(1, value, false);
    partial void OnB8Changed(string value) => SetCode(2, value, false);
    partial void OnR10Changed(string value) => SetCode(0, value, true);
    partial void OnG10Changed(string value) => SetCode(1, value, true);
    partial void OnB10Changed(string value) => SetCode(2, value, true);
    partial void OnGrey8Changed(string value) => SetCode(-1, value, false);
    partial void OnGrey10Changed(string value) => SetCode(-1, value, true);

    private void Touch()
    {
        if (!_syncing) Changed();
    }

    // A code typed at one depth: clamped, converted to the other depth, and the other box updated.
    // Text that is not a whole number is left alone until it is one.
    private void SetCode(int channel, string text, bool tenBit)
    {
        if (_syncing) return;
        Changed();
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var raw)) return;
        int[] channels = channel < 0 ? [0, 1, 2] : [channel];
        foreach (var ch in channels)
        {
            if (tenBit)
            {
                _c10[ch] = CustomSeriesCodes.Clamp(raw, 1023);
                _c8[ch] = CustomSeriesCodes.To8(_c10[ch]);
            }
            else
            {
                _c8[ch] = CustomSeriesCodes.Clamp(raw, 255);
                _c10[ch] = CustomSeriesCodes.To10(_c8[ch]);
            }
            if (_c12[ch].HasValue) _c12[ch] = CustomSeriesCodes.To12(_c10[ch]);
        }
        _syncing = true;
        try
        {
            if (channel < 0)
            {
                if (tenBit) Grey8 = Text(_c8[1]);
                else Grey10 = Text(_c10[1]);
                R8 = Text(_c8[0]); G8 = Text(_c8[1]); B8 = Text(_c8[2]);
                R10 = Text(_c10[0]); G10 = Text(_c10[1]); B10 = Text(_c10[2]);
            }
            else
            {
                switch (channel, tenBit)
                {
                    case (0, true): R8 = Text(_c8[0]); break;
                    case (1, true): G8 = Text(_c8[1]); break;
                    case (2, true): B8 = Text(_c8[2]); break;
                    case (0, false): R10 = Text(_c10[0]); break;
                    case (1, false): G10 = Text(_c10[1]); break;
                    default: B10 = Text(_c10[2]); break;
                }
                Grey8 = Text(_c8[1]);
                Grey10 = Text(_c10[1]);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private static double? Parse(string text) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

    /// <summary>The row as a stored patch, cleaned the way the store does.</summary>
    public CustomSeriesPatch ToPatch(int index) => CustomSeriesPatch.Sanitize(Name, index,
        [_c8[0], _c8[1], _c8[2]], [_c10[0], _c10[1], _c10[2]], Parse(TargetNits), Parse(TargetX), Parse(TargetY), _c12);
}

/// <summary>
/// The Custom Series editor: name, range, and the patch table (codes at both depths, optional
/// target x/y for colour series and target luminance for HDR). Save writes to the store.
/// </summary>
public sealed partial class CustomSeriesEditorViewModel : ObservableObject
{
    private readonly CustomSeriesLibrary _library;
    private readonly CustomPatchSeries? _existing;

    public CustomSeriesEditorViewModel(CustomSeriesLibrary library, CustomPatchSeries? existing, CustomSeriesCategory category,
        string modeKey, string rangeKey)
    {
        _library = library;
        _existing = existing;
        Category = existing?.Category ?? category;
        ModeKey = existing?.Mode ?? CustomSeriesKeys.Mode(modeKey);
        Name = existing?.Name ?? "";
        var range = CustomSeriesKeys.Range(existing?.Range ?? rangeKey) == "full" ? "full" : "limited";
        SelectedRange = RangeChoices.First(c => c.Key == range);
        var patches = existing?.Patches ?? [CustomSeriesPatch.Sanitize("", 0, [0, 0, 0], [null, null, null])];
        foreach (var p in patches) Rows.Add(new CustomPatchRow(p, MarkChanged));
        Renumber();
        IsDirty = false;
    }

    public CustomSeriesCategory Category { get; }
    public string ModeKey { get; }
    public bool IsColor => Category == CustomSeriesCategory.Color;
    public bool IsGreyscale => !IsColor;
    public bool IsHdr => ModeKey is "hdr" or "dv";
    public bool IsExisting => _existing is not null;

    public string Title => (IsExisting ? "Edit " : "New ") + "Custom " + (IsColor ? "Color" : "Greyscale") + " Series";
    public string ModeLabel => ModeKey.ToUpperInvariant() + " · saved per signal mode";

    public IReadOnlyList<KeyChoice> RangeChoices { get; } = [new("Limited (legal)", "limited"), new("Full", "full")];

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial KeyChoice? SelectedRange { get; set; }

    public ObservableCollection<CustomPatchRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string ErrorText { get; set; } = "";

    [ObservableProperty]
    public partial string InfoText { get; set; } = "";

    /// <summary>Patches were added, removed, moved or edited since the editor opened.</summary>
    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    /// <summary>Waiting for the user to confirm discarding unsaved changes.</summary>
    [ObservableProperty]
    public partial bool IsConfirmingDiscard { get; set; }

    /// <summary>Waiting for the user to confirm deleting the series.</summary>
    [ObservableProperty]
    public partial bool IsConfirmingDelete { get; set; }

    /// <summary>The id the series was saved under.</summary>
    public int? SavedId { get; private set; }

    public bool Deleted { get; private set; }

    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    /// <summary>Raised with true (saved or deleted) or false (cancelled) when the editor should close.</summary>
    public event Action<bool>? CloseRequested;

    partial void OnNameChanged(string value) => MarkChanged();
    partial void OnSelectedRangeChanged(KeyChoice? value) => MarkChanged();

    private void MarkChanged() => IsDirty = true;

    private void Renumber()
    {
        for (var i = 0; i < Rows.Count; i++) Rows[i].Number = i + 1;
    }

    [RelayCommand]
    private void AddPatch()
    {
        ErrorText = "";
        if (Rows.Count >= CustomSeriesLibrary.MaxPatches)
        {
            ErrorText = $"Patch limit reached ({CustomSeriesLibrary.MaxPatches}).";
            return;
        }
        Rows.Add(new CustomPatchRow(CustomSeriesPatch.Sanitize("", Rows.Count, [0, 0, 0], [null, null, null]), MarkChanged));
        Renumber();
        MarkChanged();
    }

    [RelayCommand]
    private void RemovePatch(CustomPatchRow row)
    {
        if (!Rows.Remove(row)) return;
        Renumber();
        MarkChanged();
    }

    /// <summary>Moves a patch to another position, for drag reordering.</summary>
    public void Move(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= Rows.Count || to >= Rows.Count) return;
        Rows.Move(from, to);
        Renumber();
        MarkChanged();
    }

    private string RangeKey => SelectedRange?.Key == "full" ? "full" : "limited";

    private CustomPatchSeries Draft() => new()
    {
        Id = _existing?.Id ?? 0,
        Name = CustomSeriesLibrary.CleanSeriesName(Name),
        Category = Category,
        Mode = ModeKey,
        Range = RangeKey,
        Patches = Rows.Select((r, i) => r.ToPatch(i)).ToList(),
    };

    /// <summary>Stores the series; false (with a message) when it has no name or no patches.</summary>
    public bool Save()
    {
        ErrorText = "";
        var draft = Draft();
        if (draft.Name.Length == 0)
        {
            ErrorText = "Enter a series name.";
            return false;
        }
        if (draft.Patches.Count == 0)
        {
            ErrorText = "Add at least one patch.";
            return false;
        }
        if (_existing is not null)
        {
            if (!_library.Update(draft))
            {
                ErrorText = "This series no longer exists.";
                return false;
            }
            SavedId = draft.Id;
        }
        else
        {
            SavedId = _library.Add(draft).Id;
        }
        IsDirty = false;
        return true;
    }

    [RelayCommand]
    private void SaveAndClose()
    {
        if (Save()) CloseRequested?.Invoke(true);
    }

    /// <summary>Cancel: closes at once, or asks first when there are unsaved changes.</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (IsDirty)
        {
            IsConfirmingDelete = false;
            IsConfirmingDiscard = true;
            return;
        }
        CloseRequested?.Invoke(false);
    }

    [RelayCommand]
    private void Discard()
    {
        IsDirty = false;
        IsConfirmingDiscard = false;
        CloseRequested?.Invoke(false);
    }

    [RelayCommand]
    private void KeepEditing() => IsConfirmingDiscard = false;

    [RelayCommand]
    private void Delete()
    {
        IsConfirmingDiscard = false;
        IsConfirmingDelete = true;
    }

    public string DeletePrompt => $"Delete \"{_existing?.Name}\" and all its patches? This cannot be undone.";

    [RelayCommand]
    private void ConfirmDelete()
    {
        IsConfirmingDelete = false;
        if (_existing is null) return;
        _library.Remove(_existing.Id);
        Deleted = true;
        IsDirty = false;
        CloseRequested?.Invoke(true);
    }

    [RelayCommand]
    private void KeepSeries() => IsConfirmingDelete = false;

    [RelayCommand]
    private Task ExportCalmanAsync() => ExportAsync(CustomSeriesExportFormat.CalmanCsv);

    [RelayCommand]
    private Task ExportColourSpaceAsync() => ExportAsync(CustomSeriesExportFormat.ColourSpaceCsv);

    private async Task ExportAsync(CustomSeriesExportFormat format)
    {
        ErrorText = "";
        var draft = Draft();
        if (draft.Name.Length == 0) draft = draft with { Name = "custom-series" };
        InfoText = await CustomSeriesManagerViewModel.WriteExportAsync(PickSaveFile, draft, format, message => ErrorText = message);
    }
}
