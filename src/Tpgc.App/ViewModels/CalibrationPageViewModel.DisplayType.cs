using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.App.Services;
using Tpgc.Core.Meters;
using Tpgc.Meters;
using Tpgc.Meters.Corrections;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The meter's Display type (measurement mode or panel technology, as ArgyllCMS -y/-X picks)
/// and Meter profile (Auto for the technology's own correction, No correction, or a CCSS/CCMX
/// from the library), as the PGenerator+ meter card has them.
/// </summary>
public partial class CalibrationPageViewModel
{
    private const string DefaultDisplayType = DisplayTypeList.DefaultDisplayType;
    private bool _loadingDisplayTypes;

    public ObservableCollection<CorrectionChoice> DisplayTypeChoices { get; } = [];

    [ObservableProperty]
    public partial CorrectionChoice? SelectedDisplayType { get; set; }

    /// <summary>Why the Meter profile list is limited for the chosen meter, or empty.</summary>
    [ObservableProperty]
    public partial string MeterProfileNote { get; set; } = "";

    /// <summary>False for a spectrometer, which measures without a correction.</summary>
    [ObservableProperty]
    public partial bool MeterProfileSelectable { get; set; } = true;

    private void LoadDisplayTypes()
    {
        var (type, profile) = DisplayTypeList.Migrate(_settings.MeterDisplayType, _settings.MeterCorrection,
            token => CorrectionCatalog.Shared.Files.FirstOrDefault(f => f.Token == token)?.Refresh);
        _loadingDisplayTypes = true;
        DisplayTypeChoices.Clear();
        foreach (var c in DisplayTypeList.DisplayTypes) DisplayTypeChoices.Add(new CorrectionChoice(c.Label, c.Key));
        SelectedDisplayType = DisplayTypeChoices.FirstOrDefault(c => c.Key == type) ?? DisplayTypeChoices[0];
        _loadingDisplayTypes = false;
        LoadCorrectionChoices(profile ?? "");
    }

    /// <summary>The Auto entry's label: what the technology uses by itself on this meter.</summary>
    public static string AutoProfileLabel(string typeKey, MeterKind? kind, string? usbId, Func<string, CorrectionFile?> fileAt)
    {
        if (kind == MeterKind.Spectrometer) return "Auto (Spectrophotometer native, no correction)";
        if (SpotreadCommandLine.IsSpyderX(usbId))
            return "Auto (SpyderX native: " + (CorrectionLibrary.SpyderXDisplayType(typeKey) switch
            {
                "e" => "White LED",
                "b" => "RGB LED",
                "i" => "GB-R LED",
                _ => "general",
            }) + ")";
        var (_, file) = CorrectionCatalog.Shared.Library.ResolveDisplayType(typeKey);
        var tech = DisplayTechnologies.Find(typeKey)?.Label ?? (typeKey == "refresh" ? "Refresh display" : "Non-refresh display");
        if (file is null) return typeKey is "non_refresh" or "refresh" ? "Auto (no built-in correction)" : "Auto (" + tech + ", no built-in correction)";
        var found = fileAt(file);
        return "Auto (" + (found is null ? System.IO.Path.GetFileNameWithoutExtension(file) : CorrectionLabels.For(found)) + " (built-in))";
    }

    /// <summary>Fills the Meter profile list, keeping or taking the selection.</summary>
    private void LoadCorrectionChoices(string keep)
    {
        var catalog = CorrectionCatalog.Shared;
        var pending = catalog.TakePendingSelection();
        var wanted = pending ?? keep;
        // A new CCMX names its target colorimeter: measure with that meter, as the device page does.
        if (catalog.TakePendingMeter() is { } meterPath && !IsConnected
            && Meters.FirstOrDefault(m => m.Instrument?.DevicePath == meterPath) is { } target && !ReferenceEquals(target, SelectedMeter))
        {
            _selectingRequestedMeter = true;
            try { SelectedMeter = target; }
            finally { _selectingRequestedMeter = false; }
        }
        // A technology asked for from elsewhere is a display type, not a profile.
        if (wanted.Length > 0 && DisplayTypeChoices.FirstOrDefault(c => c.Key == wanted) is { } type)
        {
            _loadingDisplayTypes = true;
            SelectedDisplayType = type;
            _loadingDisplayTypes = false;
            wanted = "";
        }
        var instrument = (SelectedMeter ?? _meters.CurrentChoice)?.Instrument;
        var kind = instrument?.Kind;
        bool spyderX = SpotreadCommandLine.IsSpyderX(instrument?.UsbId);
        var meterName = instrument is null ? "" : DisplayTechnologies.ArgyllInstrumentName(instrument.Model, instrument.UsbId);
        var typeKey = SelectedDisplayType?.Key ?? DefaultDisplayType;

        _loadingDisplayTypes = true;
        CorrectionChoices.Clear();
        CorrectionChoices.Add(new CorrectionChoice(AutoProfileLabel(typeKey, kind, instrument?.UsbId, path => catalog.Files.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))), ""));
        CorrectionChoices.Add(new CorrectionChoice("No correction", "none", !spyderX));
        foreach (var file in catalog.Files.OrderBy(f => f.Source == CorrectionSource.User ? 0 : 1).ThenBy(CorrectionLabels.For, StringComparer.OrdinalIgnoreCase))
        {
            bool ccmx = file.Format == CorrectionFormat.Ccmx;
            bool enabled = !(spyderX && !ccmx)
                && !(ccmx && meterName.Length > 0 && file.Instrument.Length > 0 && !string.Equals(file.Instrument, meterName, StringComparison.OrdinalIgnoreCase));
            var label = "[" + (ccmx ? "CCMX" : "CCSS") + "] " + CorrectionLabels.For(file) + (file.Source == CorrectionSource.User ? " (custom)" : "");
            CorrectionChoices.Add(new CorrectionChoice(label, file.Token, enabled));
        }
        SelectedCorrection = CorrectionChoices.FirstOrDefault(c => c.Key == wanted && c.Enabled) ?? CorrectionChoices[0];
        // A requested CCMX made for another meter waits until that meter is selected, instead of being dropped.
        if (pending is { Length: > 0 } && SelectedCorrection.Key != pending && CorrectionChoices.Any(c => c.Key == pending))
            catalog.KeepPendingSelection(pending);
        _loadingDisplayTypes = false;

        MeterProfileSelectable = kind != MeterKind.Spectrometer;
        MeterProfileNote = kind == MeterKind.Spectrometer
            ? "A spectrophotometer measures the spectrum itself and needs no correction."
            : spyderX ? "SpyderX supports matching CCMX profiles, but not CCSS profiles." : "";
    }

    partial void OnSelectedDisplayTypeChanged(CorrectionChoice? value)
    {
        OnPropertyChanged(nameof(WizardDisplayTypeSummary));
        OnPropertyChanged(nameof(MeterProfileSummary));
        if (_loadingDisplayTypes || value is null) return;
        // A new technology goes back to its own correction and sets the patch size it measures best at.
        _settings.MeterDisplayType = value.Key;
        _settings.MeterCorrection = null;
        int? window = DisplayTypeList.DefaultPatchWindow(value.Key);
        if (window is { } w)
        {
            _settings.PatchWindowPercent = w;
            _settings.PatchAplPreset = 0;
            MeasurementSettingsWritten?.Invoke();
        }
        LoadCorrectionChoices("");
        try
        {
            _store?.Save(_settings);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            ErrorText = $"The settings could not be saved: {error.Message}";
        }
    }
}
