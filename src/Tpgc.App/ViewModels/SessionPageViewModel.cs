using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Calibration.Sessions;
using Tpgc.Core.Meters;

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
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial SessionRow? Selected { get; set; }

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
                session.Title,
                session.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                $"{session.ReadingCount} readings{state}. {session.Meter}, {session.Generator}"));
        }
        EmptyText = Sessions.Count == 0 ? "No measurement runs are saved yet. Runs from the Calibration section appear here." : "";
        Selected = Sessions.FirstOrDefault(s => s.Id == keep) ?? Sessions.FirstOrDefault();
    }

    partial void OnSelectedChanged(SessionRow? value)
    {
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

    private bool CanDelete() => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void Delete()
    {
        if (Selected is not { } row) return;
        _store.Delete(row.Id);
        Refresh();
    }
}
