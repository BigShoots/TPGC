using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Lg.Calibration;

namespace Tpgc.App.ViewModels;

/// <summary>One calibration in the history list.</summary>
public sealed record LgHistoryRow(LgCalibrationRecord Record, string Title, string Detail, string Note)
{
    public bool CanTune => Record.Lut3d is { Length: > 0 } && Record.Signal is "sdr" or "hdr10";
    public bool HasNote => Note.Length > 0;
}

/// <summary>A section of the history: 1D LUTs, 3D LUTs or DV Configs.</summary>
public sealed record LgHistoryGroup(string Title, ObservableCollection<LgHistoryRow> Rows)
{
    public bool IsEmpty => Rows.Count == 0;
}

public partial class LgPageViewModel
{
    /// <summary>Where the calibrations written to the TV are kept (set by the main view model).</summary>
    public LgCalibrationArchive? Archive
    {
        get => _archive;
        set
        {
            if (_archive is not null) _archive.Changed -= OnArchiveChanged;
            _archive = value;
            if (_archive is not null) _archive.Changed += OnArchiveChanged;
            RefreshHistory();
        }
    }

    private LgCalibrationArchive? _archive;

    private void OnArchiveChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshHistory);

    /// <summary>Picks a file to save to (suggested name, extension); set by the view.</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    public ObservableCollection<LgHistoryGroup> CalibrationHistory { get; } = [];

    [ObservableProperty]
    public partial bool HasCalibrationHistory { get; set; }

    [ObservableProperty]
    public partial string HistoryStatus { get; set; } = "";

    [RelayCommand]
    private void RefreshHistory()
    {
        CalibrationHistory.Clear();
        var records = _archive?.List() ?? [];
        foreach (var (key, title) in new[] { ("1d", "1D LUTs"), ("3d", "3D LUTs"), ("dv", "DV Configs") })
        {
            var rows = records.Where(r => LgCalibrationArchive.Group(r) == key).Select(Row).ToList();
            CalibrationHistory.Add(new LgHistoryGroup($"{title} ({rows.Count})", new ObservableCollection<LgHistoryRow>(rows)));
        }
        HasCalibrationHistory = records.Any(r => LgCalibrationArchive.Group(r).Length > 0);
    }

    private static string KindLabel(string kind) => kind switch
    {
        "greyscale" => "Greyscale Auto Cal",
        "full" => "Full Auto Cal",
        "shadow_fix" => "Tone Mapping Shadow Fix",
        "3d_lut" => "3D LUT",
        "dv_config" => "Dolby Vision configuration",
        _ => kind,
    };

    private static string SignalLabel(string signal) => signal switch
    {
        "hdr10" => "HDR10",
        "dv" => "Dolby Vision",
        "sdr" => "SDR",
        _ => signal.ToUpperInvariant(),
    };

    public static LgHistoryRow Row(LgCalibrationRecord r)
    {
        var parts = new System.Collections.Generic.List<string>
        {
            r.Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture),
            SignalLabel(r.Signal),
        };
        if (r.PictureMode.Length > 0) parts.Add(r.PictureMode);
        if (r.Model.Length > 0) parts.Add(r.Model);
        if (r.Peak > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"peak {r.Peak:0} cd/m²"));
        if (LgCalibrationArchive.Group(r) == "1d" && r.Lut3d is { Length: > 0 }) parts.Add("with 3D LUT");
        return new LgHistoryRow(r, KindLabel(r.Kind), string.Join(" · ", parts), r.Note);
    }

    public Func<LgCalibrationRecord,Action<string>,Task<string>>? TuneHistory { get; set; }

    /// <summary>Stops the fine tune that <see cref="TuneHistory"/> runs.</summary>
    public Action? StopTune { get; set; }

    [ObservableProperty]
    public partial bool IsTuningHistory { get; set; }

    [RelayCommand]
    private void StopTuneHistory()
    {
        HistoryStatus = "Stopping the fine tune...";
        StopTune?.Invoke();
    }

    [RelayCommand]
    private void FineTuneHistory(LgHistoryRow? row)
    {
        if (row?.CanTune != true || TuneHistory is not { } tune) return;
        Ask("Fine tune 3D LUT", $"Replace the current LUT with {row.Detail}, then measure and correct it? Select the matching signal and picture mode first. It usually takes 5 to 20 minutes in SDR and 15 to 25 minutes in HDR10.",
            "Fine tune", async () =>
            {
                IsBusy = true;
                try
                {
                    if (ReadGeneratorState != null && await ReadGeneratorState() is { Signal.Length: > 0 } output
                        && !string.Equals(output.Signal, row.Record.Signal, StringComparison.OrdinalIgnoreCase))
                    {
                        HistoryStatus = "Switch the generator to the saved signal first.";
                        return;
                    }
                    IsTuningHistory = true;
                    HistoryStatus = await tune(row.Record, text => HistoryStatus = text);
                }
                catch (Exception e) { HistoryStatus = "Fine tune failed. " + e.Message; }
                finally { IsTuningHistory = IsBusy = false; }
            });
    }

    [RelayCommand]
    private void Reupload(LgHistoryRow? row)
    {
        if (row is null) return;
        var r = row.Record;
        if (!IsConnected)
        {
            HistoryStatus = "Connect to the TV first.";
            return;
        }
        var what = LgCalibrationArchive.Group(r) switch
        {
            "dv" => "the Dolby Vision configuration",
            "3d" => "the 3D LUT",
            _ => r.Lut3d is { Length: > 0 } ? "the 3D LUT and the 1D curve" : "the 1D curve",
        };
        Ask("Reupload calibration",
            $"Write {what} of {KindLabel(r.Kind)} ({row.Detail}) to the {(r.PictureMode.Length > 0 ? r.PictureMode : "current")} picture mode? Select the matching signal on the generator first. The TV enters calibration mode for the upload and leaves it afterwards, also when the upload fails; whatever that picture mode holds now is replaced.",
            "Reupload", () => ReuploadCoreAsync(r));
    }

    /// <summary>
    /// Reads what the pattern generator is sending (signal and Dolby Vision map mode) for the
    /// reupload checks; null when no generator reports it. Set by the main view model.
    /// </summary>
    public Func<Task<LgRestoreGeneratorState?>>? ReadGeneratorState { get; set; }

    private async Task ReuploadCoreAsync(LgCalibrationRecord r)
    {
        IsBusy = true;
        HistoryStatus = "Uploading...";
        try
        {
            LgRestoreGeneratorState? generator = null;
            if (ReadGeneratorState is { } read)
            {
                try
                {
                    generator = await read();
                }
                catch (Exception)
                {
                    // An unreadable generator is treated as unknown; its checks are skipped.
                }
            }
            // Refusals that need no TV traffic are reported before the TV lane is taken.
            if (LgCalibrationRestore.Validate(r, generator) is { } refusal)
            {
                HistoryStatus = "Reupload refused: " + refusal.Message;
                return;
            }
            var session = _lg.Session ?? throw new InvalidOperationException("The TV is not connected.");
            var result = await _lg.RunAsync("Reuploading a saved calibration", _ => LgCalibrationRestore.RestoreAsync(session, r, generator));
            HistoryStatus = result.Ok ? $"{KindLabel(r.Kind)} reuploaded to {(r.PictureMode.Length > 0 ? r.PictureMode : "the picture mode")}." : "Reupload failed: " + result.Message;
        }
        catch (Exception error)
        {
            HistoryStatus = "Reupload failed: " + error.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DownloadHistory(LgHistoryRow? row)
    {
        if (row is null || PickSaveFile is null) return;
        var r = row.Record;
        var stem = string.Join("_", new[] { r.Model, r.PictureMode, r.Kind, r.Time.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) }
            .Where(p => p.Length > 0)).Replace(' ', '-');
        try
        {
            switch (LgCalibrationArchive.Group(r))
            {
                case "3d":
                {
                    var path = await PickSaveFile(stem + ".cube", ".cube");
                    if (path is null) return;
                    var text = LgCalibrationArchive.CubeText(r.Lut3d!, KindLabel(r.Kind) + " " + r.PictureMode);
                    if (text is null) throw new InvalidDataException("The saved 3D LUT is not a cube.");
                    await File.WriteAllTextAsync(path, text);
                    HistoryStatus = "Saved " + Path.GetFileName(path) + ".";
                    Tpgc.App.Services.Toasts.Show(HistoryStatus);
                    break;
                }
                case "dv":
                {
                    var path = await PickSaveFile(stem + ".json", ".json");
                    if (path is null) return;
                    await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(r.DvConfig, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                    HistoryStatus = "Saved " + Path.GetFileName(path) + ".";
                    Tpgc.App.Services.Toasts.Show(HistoryStatus);
                    break;
                }
                default:
                {
                    var path = await PickSaveFile(stem + "_dpg.json", ".json");
                    if (path is null) return;
                    await File.WriteAllTextAsync(path, LgCalibrationArchive.DpgJson(r));
                    if (r.Lut3d is { Length: > 0 } lut && LgCalibrationArchive.CubeText(lut, KindLabel(r.Kind) + " " + r.PictureMode) is { } cube)
                        await File.WriteAllTextAsync(Path.ChangeExtension(path, null) + "_3dlut.cube", cube);
                    HistoryStatus = "Saved " + Path.GetFileName(path) + (r.Lut3d is { Length: > 0 } ? " and its 3D LUT as a .cube." : ".");
                    Tpgc.App.Services.Toasts.Show(HistoryStatus);
                    break;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            HistoryStatus = "Could not save: " + error.Message;
        }
    }

    [RelayCommand]
    private void DeleteHistory(LgHistoryRow? row)
    {
        if (row is null || _archive is null) return;
        Ask("Delete from history", $"Remove {KindLabel(row.Record.Kind)} ({row.Detail}) from the history? The TV keeps whatever it holds.", "Delete", () =>
        {
            _archive.Delete(row.Record.Id);
            return Task.CompletedTask;
        });
    }
}
