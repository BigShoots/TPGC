using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Lut;

namespace Tpgc.App.ViewModels;

/// <summary>One entry of the Correction LUT list: a library file name, or "" for None.</summary>
public sealed record CorrectionLutChoice(string Name, string Label)
{
    public override string ToString() => Label;
}

public partial class CalibrationPageViewModel
{
    private bool _loadingCorrectionLuts;
    private CorrectionLutChoice? _appliedCorrectionLut;

    /// <summary>The LUT library the Correction LUT list is read from (the LUT Tools folder).</summary>
    public Func<LutLibrary>? CorrectionLutLibrary { get; set; }

    private LutLibrary Library() => CorrectionLutLibrary?.Invoke() ?? new LutLibrary(Path.Combine(AppPaths.DataDirectory, "luts"));

    /// <summary>"None", then every .cube and madVR .3dlut in the library, newest first.</summary>
    public ObservableCollection<CorrectionLutChoice> CorrectionLutChoices { get; } = [];

    [ObservableProperty]
    public partial CorrectionLutChoice? SelectedCorrectionLut { get; set; }

    [ObservableProperty]
    public partial string CorrectionLutStatus { get; set; } = "";

    public bool CorrectionLutActive => SelectedCorrectionLut is { Name.Length: > 0 };

    /// <summary>Re-reads the library, keeping the selection when the file is still there.</summary>
    [RelayCommand]
    private void RefreshCorrectionLuts() => LoadCorrectionLuts(SelectedCorrectionLut?.Name ?? _settings.CorrectionLut);

    private void LoadCorrectionLuts(string? keep)
    {
        _loadingCorrectionLuts = true;
        try
        {
            CorrectionLutChoices.Clear();
            var entries = Library().List();
            CorrectionLutChoices.Add(new CorrectionLutChoice("", entries.Count == 0 ? "None (no LUTs in the library)" : "None"));
            foreach (var e in entries)
                CorrectionLutChoices.Add(new CorrectionLutChoice(e.Name, e.Format == "3dlut" ? "madVR: " + e.Name : e.Name));
            var chosen = CorrectionLutChoices.FirstOrDefault(c => c.Name == (keep ?? "")) ?? CorrectionLutChoices[0];
            SelectedCorrectionLut = chosen;
            Apply(chosen, save: false);
        }
        finally
        {
            _loadingCorrectionLuts = false;
        }
    }

    partial void OnSelectedCorrectionLutChanged(CorrectionLutChoice? value)
    {
        OnPropertyChanged(nameof(CorrectionLutActive));
        if (_loadingCorrectionLuts || value is null || value == _appliedCorrectionLut) return;
        if (IsBusy || IsRunningSeries || IsContinuous)
        {
            // Blocked while a measurement runs: put the old choice back.
            CorrectionLutStatus = "The correction LUT can't be changed while a measurement is running.";
            var back = _appliedCorrectionLut;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _loadingCorrectionLuts = true;
                SelectedCorrectionLut = back;
                _loadingCorrectionLuts = false;
            });
            return;
        }
        Apply(value, save: true);
    }

    private void Apply(CorrectionLutChoice choice, bool save)
    {
        CubeLut? cube = null;
        if (choice.Name.Length > 0)
        {
            try
            {
                var lib = Library();
                if (choice.Name.EndsWith(".3dlut", StringComparison.OrdinalIgnoreCase))
                    cube = CubeFile.From3dlut(File.ReadAllBytes(lib.PathOf(choice.Name) ?? throw new FileNotFoundException("LUT file not found")));
                else
                {
                    cube = CubeFile.Parse(lib.ReadCube(choice.Name));
                    if (!cube.Ok) throw new InvalidDataException(cube.Errors.FirstOrDefault() ?? "The .cube did not parse");
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                CorrectionLutStatus = "Could not load " + choice.Name + ": " + error.Message;
                cube = null;
                choice = CorrectionLutChoices.FirstOrDefault() ?? choice;
                _loadingCorrectionLuts = true;
                SelectedCorrectionLut = choice;
                _loadingCorrectionLuts = false;
            }
        }
        _generators.SetCorrectionLut(choice.Name, cube);
        _appliedCorrectionLut = choice;
        UpdateProfileHandlingNote();
        if (cube is not null)
            CorrectionLutStatus = "Every measurement patch goes through " + choice.Name + " (" + cube.Size + "-point) before it is shown.";
        else if (choice.Name.Length == 0 && !CorrectionLutStatus.StartsWith("Could not", StringComparison.Ordinal))
            CorrectionLutStatus = "";
        if (save)
        {
            _settings.CorrectionLut = choice.Name.Length > 0 ? choice.Name : null;
            _store?.Save(_settings);
        }
    }
}
