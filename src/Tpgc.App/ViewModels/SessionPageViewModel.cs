using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.App.ViewModels;

/// <summary>One saved run in the list.</summary>
public sealed record SessionRow(string Id, string Title, string When, string Detail);

public partial class SessionPageViewModel : PageViewModel
{
    private readonly SessionStore _store;

    public SessionPageViewModel(SessionStore store)
    {
        _store = store;
        Refresh();
    }

    public override string Title => "Sessions";
    public override string Icon => Icons.Folder;

    public ObservableCollection<SessionRow> Sessions { get; } = [];
    public ObservableCollection<ReadingRow> Readings { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand), nameof(OpenCommand), nameof(StartRenameCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial SessionRow? Selected { get; set; }

    /// <summary>
    /// Opens a run's whole session in Calibration (set by the main view model): every run in the
    /// report, this run on the charts. False when it could not.
    /// </summary>
    public Func<SessionRecord, bool>? OpenInCalibration { get; set; }

    /// <summary>The saved run Calibration merges re-reads into (set by the main view model); it can't be deleted.</summary>
    public Func<string?>? CurrentRunInCalibration { get; set; }

    /// <summary>Told after a run is deleted, so Calibration can forget it.</summary>
    public Action<string>? RunDeleted { get; set; }

    /// <summary>True after the first Delete click: the button asks to confirm and a Cancel button shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteText))]
    public partial bool ConfirmingDelete { get; set; }

    public string DeleteText => ConfirmingDelete ? "Confirm delete" : "Delete";

    [ObservableProperty]
    public partial string DeleteNote { get; set; } = "";

    /// <summary>File pickers (set by the view): suggested name and extension; returns a path or null.</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    public Func<string, Task<string?>>? PickOpenFile { get; set; }

    /// <summary>The run last opened in Calibration.</summary>
    [ObservableProperty]
    public partial string CurrentText { get; set; } = "No run opened yet. Open a saved run to see it in the Calibration charts.";

    private string? _currentId;

    /// <summary>Result of the last HCFR import or export.</summary>
    [ObservableProperty]
    public partial string FormatNote { get; set; } = "";

    [ObservableProperty]
    public partial bool IsRenaming { get; set; }

    [ObservableProperty]
    public partial string RenameText { get; set; } = "";

    [ObservableProperty]
    public partial string SelectedTitle { get; set; } = "";

    [ObservableProperty]
    public partial string SelectedDetail { get; set; } = "";

    [ObservableProperty]
    public partial string EmptyText { get; set; } = "";

    public bool HasSelection => Selected is not null;

    /// <summary>Reads the list of saved runs again, keeping the selection when it still exists.</summary>
    [RelayCommand]
    public void Refresh()
    {
        var keep = Selected?.Id;
        Sessions.Clear();
        foreach (var session in _store.List())
        {
            var state = session.Completed ? "" : ", stopped early";
            Sessions.Add(new SessionRow(
                session.Id,
                session.Id == _currentId ? session.Title + "  (current)" : session.Title,
                session.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                $"{session.ReadingCount} readings{state}. {session.Meter}, {session.Generator}"));
        }
        EmptyText = Sessions.Count == 0 ? "No measurement runs are saved yet. Runs from the Calibration section appear here." : "";
        Selected = Sessions.FirstOrDefault(s => s.Id == keep) ?? Sessions.FirstOrDefault();
        // The run Calibration is using can change with a save while the selection stays.
        DeleteCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedChanged(SessionRow? value)
    {
        IsRenaming = false;
        CancelDelete();
        Readings.Clear();
        SelectedTitle = "";
        SelectedDetail = "";
        if (value is null || _store.Load(value.Id) is not { } record) return;
        SelectedTitle = record.Title;
        SelectedDetail = $"{value.When}. {value.Detail}. Took {record.DurationSeconds:F0} s.";
        foreach (var reading in record.Readings)
        {
            Readings.Add(CalibrationPageViewModel.Row(reading.Name, new Measurement(reading.X, reading.Y, reading.Z)));
        }
    }

    private bool CanRename() => Selected is not null;

    /// <summary>True for the run shown in Calibration or the one it merges re-reads into.</summary>
    private bool IsCurrentRun(string id) => id == _currentId || id == CurrentRunInCalibration?.Invoke();

    private bool CanDelete() => Selected is not null && !IsCurrentRun(Selected.Id);

    /// <summary>Marks the run shown in Calibration (null after a new session).</summary>
    public void MarkCurrent(SessionRecord? record)
    {
        _currentId = record?.Id;
        CurrentText = record is null
            ? "New session: the Calibration charts are empty. Open a saved run to see it there."
            : $"Current: {record.Title} ({record.Started.ToLocalTime():yyyy-MM-dd HH:mm}), shown in the Calibration charts.";
        Refresh();
        OpenCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Starts a new session in Calibration (set by the main view model).</summary>
    public Func<bool>? NewSessionInCalibration { get; set; }

    [RelayCommand]
    private void NewSession()
    {
        if (NewSessionInCalibration?.Invoke() == false) FormatNote = "A new session can't be started while a measurement is running.";
    }

    private bool CanOpen() => Selected is not null && Selected.Id != _currentId;

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void Open()
    {
        if (Selected is not { } row || _store.Load(row.Id) is not { } record || OpenInCalibration is null) return;
        if (!OpenInCalibration(record))
        {
            FormatNote = "The run could not be opened while a measurement is running.";
            return;
        }
        MarkCurrent(record);
    }

    [RelayCommand(CanExecute = nameof(CanRename))]
    private void StartRename()
    {
        if (Selected is null) return;
        RenameText = SelectedTitle;
        IsRenaming = true;
    }

    [RelayCommand]
    private void CancelRename() => IsRenaming = false;

    [RelayCommand]
    private void SaveRename()
    {
        if (Selected is not { } row || _store.Load(row.Id) is not { } record) return;
        var name = (RenameText ?? "").Trim();
        if (name.Length == 0) return;
        if (name.Length > 80) name = name[..80];
        _store.Save(record with { Title = name });
        IsRenaming = false;
        Refresh();
    }

    /// <summary>
    /// Writes the greyscale, saturation and colour runs of the selected run's calibration session (or
    /// HCFR import) in its signal mode to an HCFR .chc file (SDR full range, HDR limited, as TPGC
    /// measures them, unless the runs say otherwise). A run from before sessions is written alone.
    /// </summary>
    [RelayCommand]
    private async Task ExportHcfr()
    {
        if (PickSaveFile is null) return;
        if (Selected is not { } row || _store.Load(row.Id) is not { } selected)
        {
            FormatNote = "Select a run of the session to export to HCFR.";
            return;
        }
        var signal = selected.Signal;
        try
        {
            var records = selected.Session.Length == 0 ? []
                : _store.List().Where(s => s.Signal == signal).Select(s => _store.Load(s.Id)).Where(r => r is not null).Select(r => r!).ToList();
            var export = HcfrSessionMap.Export(HcfrSessionMap.SessionRuns(records, selected), signal, signal == SignalMode.Sdr ? "full" : "limited", DateTimeOffset.Now);
            var path = await PickSaveFile($"tpgc_{signal.ToString().ToLowerInvariant()}_{DateTime.Now:yyyyMMdd-HHmm}.chc", ".chc");
            if (path is null) return;
            await File.WriteAllBytesAsync(path, HcfrChc.Serialize(export.Document));
            FormatNote = $"Exported {export.Document.ValidCount} {(signal == SignalMode.Sdr ? "SDR" : signal.ToString().ToUpperInvariant())} measurements to {Path.GetFileName(path)} (HCFR v17) from: {string.Join(", ", export.Sources)}."
                + (export.Warnings.Count > 0 ? " " + string.Join(" ", export.Warnings) : "");
            Tpgc.App.Services.Toasts.Show($"Exported {Path.GetFileName(path)}.");
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            FormatNote = "HCFR export failed: " + error.Message;
        }
    }

    /// <summary>Reads an HCFR .chc file into new saved runs; the display output is not changed.</summary>
    [RelayCommand]
    private async Task ImportHcfr()
    {
        if (PickOpenFile is null) return;
        var path = await PickOpenFile(".chc");
        if (path is null) return;
        try
        {
            var doc = HcfrChc.Parse(await File.ReadAllBytesAsync(path));
            var import = HcfrSessionMap.Import(doc, Path.GetFileName(path), DateTimeOffset.Now);
            if (import.Records.Count == 0)
            {
                FormatNote = $"{Path.GetFileName(path)} holds no measurements.";
                return;
            }
            SessionRecord? first = null;
            foreach (var record in import.Records)
            {
                var saved = _store.Save(record);
                first ??= saved;
            }
            FormatNote = $"Imported {import.Measurements} HCFR measurements (file v{doc.FileVersion}, measurements v{doc.MeasurementVersion}, {import.Signal.ToString().ToUpperInvariant()}, generator RGB {import.RgbRange ?? "unknown"}) into {import.Records.Count} saved runs. The output was not changed.";
            Refresh();
            if (first is not null) Selected = Sessions.FirstOrDefault(s => s.Id == first.Id) ?? Selected;
        }
        catch (Exception error) when (error is ChcFormatException or IOException or UnauthorizedAccessException)
        {
            FormatNote = "HCFR import failed: " + error.Message;
        }
    }

    /// <summary>The first click asks to confirm; the second deletes the run file. The current run can't be deleted.</summary>
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        if (Selected is not { } row) return;
        if (IsCurrentRun(row.Id))
        {
            CancelDelete();
            return;
        }
        if (!ConfirmingDelete)
        {
            ConfirmingDelete = true;
            DeleteNote = $"Delete \"{SelectedTitle}\"? The saved run file is removed and can't be restored.";
            return;
        }
        CancelDelete();
        _store.Delete(row.Id);
        RunDeleted?.Invoke(row.Id);
        Refresh();
    }

    [RelayCommand]
    private void CancelDelete()
    {
        ConfirmingDelete = false;
        DeleteNote = "";
    }
}
