using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Core.Color;
using Tpgc.Meters;
using Tpgc.Meters.Corrections;

namespace Tpgc.App.ViewModels;

public partial class CalibrationPageViewModel
{
    public IReadOnlyList<KeyChoice> WhiteSources { get; } =
    [
        new("Colour space default", "auto"), new("D65", "d65"), new("D93", "d93"),
        new("D60", "d60"), new("D50", "d50"), new("Alternative (AWP)", "awp"),
        new("Measured", "measured"), new("Custom", "custom")
    ];
    public IReadOnlyList<KeyChoice> WhiteObservers { get; } =
    [
        new("CIE 170-2 2\u00b0", "2015_2"), new("CIE 170-2 10\u00b0", "2015_10"),
        new("CIE 1964 10\u00b0", "1964_10"), new("Judd-Vos 2\u00b0", "1978_2")
    ];

    [ObservableProperty] public partial IReadOnlyList<KeyChoice> WhiteDisplays { get; set; } = [];
    [ObservableProperty] public partial IReadOnlyList<KeyChoice> WhiteReferences { get; set; } = [];
    [ObservableProperty] public partial KeyChoice? WhiteObserver { get; set; }
    [ObservableProperty] public partial KeyChoice? WhiteDisplay { get; set; }
    [ObservableProperty] public partial KeyChoice? WhiteReference { get; set; }
    [ObservableProperty] public partial string WhiteError { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAlternativeWhite), nameof(IsManualWhite), nameof(IsMeasuredWhite))]
    public partial KeyChoice? WhiteSource { get; set; }
    public bool IsAlternativeWhite => WhiteSource?.Key == "awp";
    public bool IsManualWhite => WhiteSource?.Key == "custom";
    public bool IsMeasuredWhite => WhiteSource?.Key == "measured";

    public Action? OpenWhiteProfiler { get; set; }

    [RelayCommand]
    private void CreateWhiteDisplay() => OpenWhiteProfiler?.Invoke();

    internal void SelectWhiteDisplay(string token)
    {
        LoadWhiteChoices(token);
    }

    private bool _loadingWhite;
    private void LoadWhiteChoices(string? createdDisplay = null)
    {
        // A first-time AWP choice may still be waiting for a spectrum. Refreshing the
        // catalog must keep those pending choices even though the saved target is older.
        var display = createdDisplay ?? WhiteDisplay?.Key ?? CorrectionLibrary.CurrentToken(_settings.WhiteDisplay);
        var reference = WhiteReference?.Key ?? CorrectionLibrary.CurrentToken(_settings.WhiteReference);
        _loadingWhite = true;
        try
        {
            var profiles = CorrectionCatalog.Shared.Files.Where(f => f.Format == CorrectionFormat.Ccss)
                .Select(f => new KeyChoice(f.DisplayName + (f.Reference.Length > 0 ? " \u00b7 " + f.Reference : ""), f.Token))
                .OrderBy(f => f.Label).ToList();
            // Keep missing profiles identifiable until the user chooses a replacement.
            foreach (var token in new[] { display, reference })
                if (!string.IsNullOrEmpty(token) && profiles.All(p => p.Key != token))
                    profiles.Add(new("Unavailable: " + token, token));
            WhiteDisplays = [new("Follow meter profile", ""), .. profiles];
            WhiteReferences = [new("D65 daylight", ""), .. profiles];
            WhiteDisplay = WhiteDisplays.FirstOrDefault(x => x.Key == display) ?? WhiteDisplays[0];
            WhiteReference = WhiteReferences.FirstOrDefault(x => x.Key == reference) ?? WhiteReferences[0];
            WhiteObserver ??= WhiteObservers.FirstOrDefault(x => x.Key == _settings.WhiteObserver) ?? WhiteObservers[0];
            WhiteSource ??= WhiteSources.FirstOrDefault(x => x.Key == _settings.WhiteSource)
                ?? (_settings.CustomWhiteEnabled ? WhiteSources[^1] : WhiteSources[0]);
        }
        finally { _loadingWhite = false; }
        ResolveAlternative();
    }

    partial void OnWhiteSourceChanged(KeyChoice? value)
    {
        if (_loadingWhite || value is null) return;
        if (value.Key is not ("measured" or "awp")) _settings.WhiteSource = value.Key;
        WhiteError = "";
        switch (value.Key)
        {
            case "auto":
                if (CustomWhiteEnabled) CustomWhiteEnabled = false;
                else SaveTargets();
                break;
            case "awp": ResolveAlternative(); break;
            case "measured": WhiteError = "Measure white to update the target."; break;
            case "custom": SetWhite(TargetWhitePoint); break;
            case "d93": SetWhite(new(.2831,.2971)); break;
            case "d60": SetWhite(new(.3217,.3377)); break;
            case "d50": SetWhite(new(.3457,.3585)); break;
            case "d65": SetWhite(new(.3127,.329)); break;
        }
    }

    private void SetWhite(Chromaticity xy)
    {
        _loadingTargets = true;
        try
        {
            _settings.WhiteSource = WhiteSource?.Key ?? "custom";
            CustomWhiteX = Math.Round(xy.X, 6);
            CustomWhiteY = Math.Round(xy.Y, 6);
            CustomWhiteEnabled = true;
            WhiteError = "";
        }
        finally { _loadingTargets = false; }
        TargetsChanged(true);
    }

    partial void OnWhiteDisplayChanged(KeyChoice? value) => ResolveAlternative();
    partial void OnWhiteReferenceChanged(KeyChoice? value) => ResolveAlternative();
    partial void OnWhiteObserverChanged(KeyChoice? value) => ResolveAlternative();

    private void ResolveAlternative()
    {
        if (_loadingWhite || !IsAlternativeWhite || WhiteDisplay is null || WhiteReference is null || WhiteObserver is null) return;
        try
        {
            static SpectralCorrection Load(string? token)
            {
                var file = CorrectionCatalog.Shared.Files.FirstOrDefault(f => f.Token == token && f.Format == CorrectionFormat.Ccss);
                if (file is null) throw new InvalidOperationException("Choose a CCSS display profile.");
                return SpectralCorrection.Load(file.Path);
            }
            var display = Load(WhiteDisplay.Key == "" ? SelectedCorrection?.Key : WhiteDisplay.Key);
            var xy = AlternativeWhite.Match(display, WhiteObserver.Key, WhiteReference.Key == "" ? null : Load(WhiteReference.Key));
            _settings.WhiteDisplay = WhiteDisplay.Key;
            _settings.WhiteReference = WhiteReference.Key;
            _settings.WhiteObserver = WhiteObserver.Key;
            SetWhite(xy);
        }
        catch (Exception e) { WhiteError = e.Message + " The previous white remains active."; }
    }

    [RelayCommand(CanExecute = nameof(CanMeasureTarget))]
    private Task ReadWhitePointAsync() => MeasureLevelAsync(100, _ => { }, () =>
    {
        if (_lastXyz is { Y: > 0 } xyz && xyz.ToChromaticity() is { IsValid: true } xy) SetWhite(xy);
        else WhiteError = "No valid white reading. Check the meter and try again.";
    });
}
