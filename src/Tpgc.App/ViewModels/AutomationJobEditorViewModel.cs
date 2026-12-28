using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Automation;
using Tpgc.Calibration.Lut;
using Tpgc.Core.Patterns;
using Tpgc.Lg.Capabilities;
using Tpgc.Lg.Display;

namespace Tpgc.App.ViewModels;

/// <summary>One TV picture control in the job editor.</summary>
public sealed partial class AutomationSettingRow(string key, string label, IReadOnlyList<string> options, int minimum, int maximum, bool controllable) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    /// <summary>The choices of a list, or empty for a number.</summary>
    public IReadOnlyList<string> Options { get; } = options;
    public bool IsNumber => Options.Count == 0;
    public bool IsList => Options.Count > 0;
    public decimal Minimum { get; } = minimum;
    public decimal Maximum { get; } = maximum;
    /// <summary>False when this TV does not let the control be set in this mode.</summary>
    public bool Controllable { get; } = controllable;
    public string Note => Controllable ? "" : "Set in the TV menu";

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Number))]
    public partial string? Value { get; set; }

    public decimal? Number
    {
        get => decimal.TryParse(Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : null;
        set
        {
            Value = value?.ToString("0", CultureInfo.InvariantCulture);
            if (value is not null) IsChecked = true;
        }
    }

    public string? Choice
    {
        get => Value;
        set
        {
            if (value is null) return;
            Value = value;
            IsChecked = true;
            OnPropertyChanged();
        }
    }
}

/// <summary>A sweep in the job editor: whether it runs before and after, and its limits.</summary>
public sealed partial class AutomationSweepRow(string key, string label, string patches) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string Patches { get; } = patches;
    [ObservableProperty] public partial bool Before { get; set; }
    [ObservableProperty] public partial bool After { get; set; }
    [ObservableProperty] public partial decimal? Average { get; set; } = 2;
    [ObservableProperty] public partial decimal? Maximum { get; set; } = 5;
}

/// <summary>The job editor: everything one TV setup of a queue holds.</summary>
public sealed partial class AutomationJobEditorViewModel : ObservableObject
{
    private readonly AutomationJob _source;
    private readonly CalibrationPageViewModel _calibration;
    private readonly LgService _lg;
    private bool _loading;

    public AutomationJobEditorViewModel(AutomationJob job, CalibrationPageViewModel calibration, LgService lg, string title, string saveLabel, bool isRecipe)
    {
        (_source, _calibration, _lg) = (job.Copy(false), calibration, lg);
        (Title, SaveLabel, IsRecipe) = (title, saveLabel, isRecipe);
        Sweeps = [new("21", "Greyscale", "21 points"), new("classic", "ColorChecker", "30 patches"), new("sat", "Saturation", "24 patches")];
        DisplayTypes = [new("Keep the Calibration page's choice", ""), .. calibration.DisplayTypeChoices.Select(c => new KeyChoice(c.Label, c.Key))];
        MeterProfiles = [.. calibration.CorrectionChoices.Where(c => c.Enabled).Select(c => new KeyChoice(c.Label, c.Key))];
        Lattices = calibration.FullLatticeSeries?.Invoke().Select(l => new KeyChoice(l.Label, l.Key)).ToList() ?? [];
        Load(_source);
    }

    public string Title { get; }
    public string SaveLabel { get; }
    public bool IsRecipe { get; }
    public bool IsJob => !IsRecipe;

    // ---- Name, signal and mode ----

    public IReadOnlyList<KeyChoice> Signals { get; } = [new("SDR", "sdr"), new("HDR10", "hdr10"), new("HLG", "hlg"), new("Dolby Vision", "dv")];

    [ObservableProperty] public partial string Name { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSdr), nameof(IsHdr10), nameof(IsDv), nameof(IsHlg), nameof(CanAutoCal), nameof(ShowsAutoCal), nameof(ShowsLut), nameof(ShowsShadowFix), nameof(CanTuneAfter), nameof(LevelHint), nameof(LutHint), nameof(ShowsPanelTarget))]
    public partial KeyChoice? Signal { get; set; }

    [ObservableProperty] public partial IReadOnlyList<KeyChoice> PictureModes { get; set; } = [];
    [ObservableProperty] public partial KeyChoice? PictureMode { get; set; }
    [ObservableProperty] public partial string Compatibility { get; set; } = "";

    private string SignalKey => Signal?.Key ?? "sdr";
    private SignalMode Mode => SignalKey switch { "hdr10" => SignalMode.Hdr10, "hlg" => SignalMode.Hlg, "dv" => SignalMode.DolbyVision, _ => SignalMode.Sdr };
    public bool IsSdr => SignalKey == "sdr";
    public bool IsHdr10 => SignalKey == "hdr10";
    public bool IsHlg => SignalKey == "hlg";
    public bool IsDv => SignalKey == "dv";
    public bool CanAutoCal => !IsHlg;

    partial void OnSignalChanged(KeyChoice? value)
    {
        if (_loading || value is null) return;
        // A new signal starts from its own targets, output and picture settings.
        var job = Build();
        AutomationReference.SetSignal(job, value.Key);
        job.PictureMode = "";
        job.Settings = AutomationReference.PictureDefaults(value.Key, job.Gamma);
        Load(job);
    }

    partial void OnPictureModeChanged(KeyChoice? value)
    {
        if (!_loading) LoadSettings(CheckedSettings());
    }

    // The menu modes of the connected TV; without one, those of a current OLED.
    private void LoadModes(string wanted)
    {
        var modes = _lg.PictureModeOptions(SignalKey, "").Select(m => new KeyChoice(m.Label, m.Value)).ToList();
        if (wanted.Length > 0 && modes.All(m => !m.Key.Equals(wanted, StringComparison.OrdinalIgnoreCase))) modes.Add(new(wanted + " (not on this TV)", wanted));
        PictureModes = modes;
        PictureMode = modes.FirstOrDefault(m => m.Key.Equals(wanted, StringComparison.OrdinalIgnoreCase)) ?? modes.FirstOrDefault(m => m.Label.Contains("Filmmaker", StringComparison.OrdinalIgnoreCase)) ?? modes.FirstOrDefault();
    }

    // ---- Workflow ----

    [ObservableProperty] public partial bool BeforeReadings { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAutoCal), nameof(ShowsLut), nameof(ShowsShadowFix), nameof(CanTuneAfter), nameof(ShowsPanelTarget))]
    public partial bool AutoCal { get; set; }

    [ObservableProperty] public partial bool ApplyToAllInputs { get; set; }
    [ObservableProperty] public partial bool AfterReadings { get; set; }
    public IReadOnlyList<AutomationSweepRow> Sweeps { get; }
    [ObservableProperty] public partial bool PanelProtectionOff { get; set; }

    public bool ShowsAutoCal => AutoCal && CanAutoCal;
    public bool IsAdvanced => Level?.Key == CalibrationLevels.Advanced;
    public bool ShowsLut => ShowsAutoCal && IsAdvanced && !IsDv;
    public bool ShowsDarkDetail => ShowsAutoCal && IsAdvanced;
    public bool ShowsShadowFix => ShowsAutoCal && IsAdvanced && (IsHdr10 || IsDv);
    public bool IsLattice => ShowsLut && Lut?.Key == "lattice";
    public bool CanTuneAfter => ShowsLut && CalibrationLevels.CanTuneAfter(Lut?.Key);
    public string LevelHint => CalibrationLevels.Describe(Mode, Level?.Key ?? "");
    public string LutHint => CalibrationLevels.DescribeLut(Mode, Lut?.Key);

    [ObservableProperty] public partial IReadOnlyList<KeyChoice> Levels { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAdvanced), nameof(ShowsLut), nameof(ShowsDarkDetail), nameof(ShowsShadowFix), nameof(IsLattice), nameof(CanTuneAfter), nameof(LevelHint))]
    public partial KeyChoice? Level { get; set; }

    [ObservableProperty] public partial bool DarkDetail { get; set; }
    [ObservableProperty] public partial bool ShadowFix { get; set; }
    [ObservableProperty] public partial IReadOnlyList<KeyChoice> LutChoices { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLattice), nameof(CanTuneAfter), nameof(LutHint))]
    public partial KeyChoice? Lut { get; set; }

    public IReadOnlyList<KeyChoice> Lattices { get; }
    [ObservableProperty] public partial KeyChoice? Lattice { get; set; }
    [ObservableProperty] public partial bool TuneAfter { get; set; }

    partial void OnLevelChanged(KeyChoice? value)
    {
        if (_loading || value is null || CalibrationLevels.For(Mode, value.Key) is not { } preset) return;
        (DarkDetail, ShadowFix, TuneAfter) = (preset.DarkDetail, preset.ShadowFix, false);
        if (preset.Lut.Length > 0) Lut = LutChoices.FirstOrDefault(l => l.Key == preset.Lut) ?? Lut;
    }

    // ---- Output, meter and targets ----

    public IReadOnlyList<KeyChoice> UseCases { get; } =
    [
        new("Keep this job's output settings", "keep"), new("PC Monitor · RGB Full, 10-bit", "pc"),
        new("TV / Movies · YCbCr 4:4:4 Limited, 10-bit", "tv"), new("Game Console · RGB Full, 10-bit", "console"),
    ];

    [ObservableProperty] public partial KeyChoice? UseCase { get; set; }

    partial void OnUseCaseChanged(KeyChoice? value)
    {
        if (_loading || value is null or { Key: "keep" }) return;
        bool tv = value.Key == "tv";
        ColorFormat = ColorFormats.First(c => c.Key == (tv ? "ycc444" : "rgb"));
        Range = Ranges[tv ? 0 : 1];
        BitDepth = BitDepths.First(c => c.Key == "10");
        if (IsSdr) Gamma = Gammas.First(c => c.Key == (tv ? "bt1886" : "2.2"));
    }

    public IReadOnlyList<KeyChoice> DisplayTypes { get; }
    [ObservableProperty] public partial KeyChoice? DisplayType { get; set; }

    // As the wizard does: a projector is measured with full-field patches, at least 1.5 s after each
    // change, and its SDR contrast is 80.
    partial void OnDisplayTypeChanged(KeyChoice? oldValue, KeyChoice? newValue)
    {
        static bool Projector(KeyChoice? c) => c?.Key.StartsWith("projector", StringComparison.Ordinal) == true;
        if (_loading || Projector(oldValue) == Projector(newValue)) return;
        bool projector = Projector(newValue);
        PatchWindow = projector ? 100 : 10;
        if (projector) DelayMs = Math.Max(DelayMs ?? 0, 1500);
        if (IsSdr && Settings.FirstOrDefault(r => r.Key == "contrast") is { } contrast && contrast.Value == (projector ? "85" : "80")) contrast.Value = projector ? "80" : "85";
    }

    public IReadOnlyList<KeyChoice> MeterProfiles { get; }
    [ObservableProperty] public partial KeyChoice? MeterProfile { get; set; }

    [ObservableProperty] public partial IReadOnlyList<KeyChoice> Gammas { get; set; } = [];
    [ObservableProperty] public partial KeyChoice? Gamma { get; set; }
    public IReadOnlyList<KeyChoice> Gamuts { get; } = [new("BT.709", "bt709"), new("P3-D65", "p3d65"), new("BT.2020", "bt2020")];
    [ObservableProperty] public partial KeyChoice? Gamut { get; set; }

    partial void OnGammaChanged(KeyChoice? value)
    {
        // The TV's own gamma setting follows the target, as it does on the TV after a reset.
        if (_loading || !IsSdr || value is null || AutomationReference.TvGamma(value.Key) is not { } tv) return;
        if (Settings.FirstOrDefault(s => s.Key == "gamma") is { } row) row.Choice = tv;
    }

    public IReadOnlyList<KeyChoice> Whites { get; } =
    [
        new("D65", "d65"), new("D93 (9300 K)", "d93"), new("D60 (ACES)", "d60"), new("D50", "d50"),
        new("From the Calibration page", "page"), new("Custom x / y", "custom"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WhiteIsCustom))]
    public partial KeyChoice? White { get; set; }

    public bool WhiteIsCustom => White?.Key == "custom";
    [ObservableProperty] public partial decimal? WhiteX { get; set; }
    [ObservableProperty] public partial decimal? WhiteY { get; set; }

    partial void OnWhiteChanged(KeyChoice? value)
    {
        if (_loading || value is null) return;
        (double X, double Y)? xy = value.Key switch
        {
            "d65" => (.3127, .3290), "d93" => (.2831, .2971), "d60" => (.3217, .3377), "d50" => (.3457, .3585),
            "page" => (_calibration.TargetWhitePoint.X, _calibration.TargetWhitePoint.Y), _ => null,
        };
        if (xy is { } p) (WhiteX, WhiteY) = ((decimal)Math.Round(p.X, 6), (decimal)Math.Round(p.Y, 6));
    }

    [ObservableProperty] public partial decimal? TargetDeltaE { get; set; } = 0.5m;

    // ---- TV settings and panel light ----

    [ObservableProperty] public partial IReadOnlyList<AutomationSettingRow> Settings { get; set; } = [];
    [ObservableProperty] public partial string SettingsStatus { get; set; } = "";
    [ObservableProperty] public partial bool ReadingTv { get; set; }
    public bool TvConnected => _lg.IsConnected;
    public bool ShowsPanelTarget => IsSdr && ShowsAutoCal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PanelFixed))]
    public partial bool PanelToTarget { get; set; }

    public bool PanelFixed { get => !PanelToTarget; set => PanelToTarget = !value; }
    [ObservableProperty] public partial double PanelValue { get; set; }
    [ObservableProperty] public partial decimal? PanelTarget { get; set; } = 100;
    [ObservableProperty] public partial IReadOnlyList<string> ManualChecks { get; set; } = [];

    private SortedDictionary<string, string> CheckedSettings() =>
        new(Settings.Where(s => s.IsChecked && !string.IsNullOrEmpty(s.Value)).ToDictionary(s => s.Key, s => s.Value!), StringComparer.Ordinal);

    // The controls of the connected TV in this mode. The panel light has its own fields.
    private void LoadSettings(IReadOnlyDictionary<string, string> values)
    {
        var contracts = _lg.Session is { } session ? LgSettingContracts.For(session.Capabilities, LgDisplayControls.Keys, SignalKey, PictureMode?.Key) : null;
        var rows = new List<AutomationSettingRow>();
        foreach (var item in LgDisplayControls.Items.Where(i => !AutomationReference.PanelLightKeys.Contains(i.Key)))
        {
            var contract = contracts?.GetValueOrDefault(item.Key);
            values.TryGetValue(item.Key, out var value);
            if (contract?.Hidden == true && value is null) continue;
            bool controllable = contract is not ({ Hidden: true } or { WriteBlocked: true });
            var options = item.Kind == LgDisplayControlKind.Select ? item.Options ?? [] : [];
            if (options.Count > 0 && value is not null && !options.Contains(value)) options = [value, .. options];
            rows.Add(new(item.Key, item.Label, options, item.Minimum, item.Maximum, controllable) { Value = value, IsChecked = value is not null });
        }
        Settings = rows;
        var manual = rows.Where(r => r.IsChecked && !r.Controllable).Select(r => $"{r.Label}: check that it is “{r.Value}” in the TV menu.");
        ManualChecks = [.. manual, .. _source.ManualChecks];
        Compatibility = _lg.Session is { } tv
            ? $"{tv.ModelName}: {rows.Count(r => r.Controllable)} picture controls can be set in this mode. Every job is checked on the TV again before it runs."
            : "Connect your TV to see which controls it lets TPGC set. Every job is checked on the TV before it runs.";
    }

    [RelayCommand]
    private void RestoreReferenceDefaults()
    {
        LoadSettings(AutomationReference.PictureDefaults(SignalKey, Gamma?.Key ?? ""));
        SettingsStatus = "Reference defaults restored.";
    }

    [RelayCommand]
    private void SelectAllSettings()
    {
        foreach (var row in Settings.Where(r => !string.IsNullOrEmpty(r.Value))) row.IsChecked = true;
    }

    [RelayCommand]
    private void ClearSettings()
    {
        foreach (var row in Settings) row.IsChecked = false;
    }

    /// <summary>Copies the values the TV has now. The TV has to be in this job's mode.</summary>
    [RelayCommand]
    private async Task UseTvSettingsAsync()
    {
        if (ReadingTv) return;
        if (!_lg.IsConnected)
        {
            SettingsStatus = "Connect your TV in Devices, LG TV first.";
            return;
        }
        ReadingTv = true;
        SettingsStatus = "Reading the TV's settings…";
        try
        {
            var tv = await _lg.GetStatusAsync();
            if (tv.PictureMode.Length > 0 && !string.Equals(_lg.CanonicalPictureMode(tv.PictureMode, SignalKey), PictureMode?.Key, StringComparison.OrdinalIgnoreCase))
            {
                SettingsStatus = $"The TV is in {_lg.PictureModeLabel(tv.PictureMode, tv.Signal)}. Switch it to {PictureMode?.Label}, then read again.";
                return;
            }
            var snapshot = await _lg.ReadDisplayControlsAsync(new() { TvInput = tv.InputKey, PictureMode = PictureMode?.Key ?? "", SignalMode = SignalKey });
            var cells = LgDisplayControls.Build(snapshot.Values, snapshot.Contracts, snapshot.PanelLight, snapshot.UnsupportedKeys).Where(c => c.Supported && c.DisplayValue.Length > 0).ToList();
            if (cells.FirstOrDefault(c => c.IsPanelLight) is { } panel) PanelValue = panel.NumberValue;
            LoadSettings(cells.Where(c => !c.IsPanelLight).ToDictionary(c => c.Key, c => c.DisplayValue));
            SettingsStatus = $"{cells.Count} values read from the TV.";
        }
        catch (Exception error)
        {
            SettingsStatus = "The TV's settings could not be read: " + error.Message;
        }
        finally
        {
            ReadingTv = false;
        }
    }

    // ---- Measurement options and limits ----

    public IReadOnlyList<KeyChoice> ColorFormats { get; } = [new("RGB", "rgb"), new("YCbCr 4:4:4", "ycc444"), new("YCbCr 4:2:2", "ycc422")];
    [ObservableProperty] public partial KeyChoice? ColorFormat { get; set; }
    public IReadOnlyList<KeyChoice> Ranges { get; } = [new("Limited", "limited"), new("Full", "full")];
    [ObservableProperty] public partial KeyChoice? Range { get; set; }
    public IReadOnlyList<KeyChoice> BitDepths { get; } = [new("8 bit", "8"), new("10 bit", "10"), new("12 bit", "12")];
    [ObservableProperty] public partial KeyChoice? BitDepth { get; set; }
    [ObservableProperty] public partial decimal? PatchWindow { get; set; }
    [ObservableProperty] public partial decimal? DelayMs { get; set; }
    [ObservableProperty] public partial decimal? SettleSeconds { get; set; }

    [ObservableProperty] public partial bool QualityEnabled { get; set; }
    public IReadOnlyList<KeyChoice> Policies { get; } = [new("Audit only", "audit"), new("Enforce before Apply to All Inputs", "enforce")];
    [ObservableProperty] public partial KeyChoice? Policy { get; set; }

    [ObservableProperty] public partial bool AlsoSaveRecipe { get; set; }
    [ObservableProperty] public partial string Problem { get; set; } = "";

    private void Load(AutomationJob job)
    {
        _loading = true;
        try
        {
            Name = job.Name;
            Signal = Signals.First(s => s.Key == job.Signal);
            LoadModes(job.PictureMode);
            (BeforeReadings, AutoCal, ApplyToAllInputs, AfterReadings, PanelProtectionOff) = (job.BeforeReadings, job.AutoCal, job.ApplyToAllInputs, job.AfterReadings, job.PanelProtectionOff);
            foreach (var sweep in Sweeps)
            {
                (sweep.Before, sweep.After) = (job.BeforeSeries.Contains(sweep.Key), job.AfterSeries.Contains(sweep.Key));
                if (job.Quality.Limits.TryGetValue(sweep.Key, out var limit)) (sweep.Average, sweep.Maximum) = ((decimal)limit.Average, (decimal)limit.Maximum);
            }
            Levels = [.. CalibrationLevels.For(Mode).Select(l => new KeyChoice(l.Label, l.Key))];
            LutChoices = [.. CalibrationPageViewModel.LutChoices(IsHdr10).Select(l => new KeyChoice(l.Label, l.Key))];
            Level = Levels.First(l => l.Key == CalibrationLevels.Normalize(job.Level, Mode));
            Lut = LutChoices.FirstOrDefault(l => l.Key == job.Lut) ?? LutChoices[0];
            Lattice = Lattices.FirstOrDefault(l => l.Key == job.Lattice) ?? Lattices.FirstOrDefault();
            (DarkDetail, ShadowFix, TuneAfter) = (job.DarkDetail, job.ShadowFix, job.TuneAfter);
            UseCase = UseCases[0];
            DisplayType = DisplayTypes.FirstOrDefault(d => d.Key == job.DisplayType) ?? DisplayTypes[0];
            MeterProfile = MeterProfiles.FirstOrDefault(m => m.Key == job.MeterProfile) ?? MeterProfiles.FirstOrDefault();
            Gammas = SignalKey switch
            {
                "sdr" => [new("BT.1886 (2.4) · TV / Movies", "bt1886"), new("Gamma 2.2 · PC / Console", "2.2"), new("sRGB · Desktop", "srgb"), new("Gamma 2.4", "2.4")],
                "hlg" => [new("HLG", "hlg")],
                _ => [new("ST 2084 (PQ)", "st2084")],
            };
            Gamma = Gammas.FirstOrDefault(g => g.Key == job.Gamma) ?? Gammas[0];
            Gamut = Gamuts.FirstOrDefault(g => g.Key == job.Gamut) ?? Gamuts[0];
            White = Whites.FirstOrDefault(w => w.Key == job.White) ?? Whites[^1];
            (WhiteX, WhiteY, TargetDeltaE) = ((decimal)job.WhiteX, (decimal)job.WhiteY, (decimal)job.TargetDeltaE);
            (PanelToTarget, PanelValue, PanelTarget) = (job.PanelToTarget, job.PanelValue, (decimal)job.PanelTarget);
            ColorFormat = ColorFormats.First(c => c.Key == job.ColorFormat);
            Range = Ranges[job.FullRange ? 1 : 0];
            BitDepth = BitDepths.FirstOrDefault(b => b.Key == job.BitDepth.ToString(CultureInfo.InvariantCulture)) ?? BitDepths[1];
            (PatchWindow, DelayMs, SettleSeconds) = (job.PatchWindow, job.DelayMs, job.SettleSeconds);
            QualityEnabled = job.Quality.Enabled;
            Policy = Policies[job.Quality.Enforce ? 1 : 0];
            LoadSettings(job.Settings);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>The job as it is in the editor.</summary>
    public AutomationJob Build()
    {
        var job = _source.Copy(false);
        job.Name = Name.Trim();
        job.Signal = SignalKey;
        job.PictureMode = PictureMode?.Key ?? "";
        (job.BeforeReadings, job.AutoCal, job.AfterReadings, job.PanelProtectionOff) = (BeforeReadings, AutoCal && CanAutoCal, AfterReadings, PanelProtectionOff);
        job.ApplyToAllInputs = ApplyToAllInputs && job.AutoCal;
        job.BeforeSeries = [.. Sweeps.Where(s => s.Before).Select(s => s.Key)];
        job.AfterSeries = [.. Sweeps.Where(s => s.After).Select(s => s.Key)];
        job.Level = Level?.Key ?? CalibrationLevels.Standard;
        (job.DarkDetail, job.ShadowFix, job.TuneAfter) = (DarkDetail, ShadowFix && (IsHdr10 || IsDv), TuneAfter && CalibrationLevels.CanTuneAfter(Lut?.Key));
        job.Lut = Lut?.Key ?? "finetune";
        job.Lattice = Lattice?.Key ?? "cube5";
        (job.DisplayType, job.MeterProfile) = (DisplayType?.Key ?? "", DisplayType?.Key is { Length: > 0 } ? MeterProfile?.Key ?? "" : "");
        (job.Gamma, job.Gamut) = (Gamma?.Key ?? "", Gamut?.Key ?? "bt709");
        job.White = White?.Key is "page" or null ? "custom" : White.Key;
        (job.WhiteX, job.WhiteY, job.TargetDeltaE) = ((double)(WhiteX ?? 0), (double)(WhiteY ?? 0), (double)(TargetDeltaE ?? 0));
        job.Settings = CheckedSettings();
        (job.PanelToTarget, job.PanelValue, job.PanelTarget) = (PanelToTarget && IsSdr && job.AutoCal, (int)Math.Round(PanelValue), (double)(PanelTarget ?? 0));
        (job.ColorFormat, job.FullRange) = (ColorFormat?.Key ?? "ycc444", Range?.Key == "full");
        job.BitDepth = int.Parse(BitDepth?.Key ?? "10", CultureInfo.InvariantCulture);
        (job.PatchWindow, job.DelayMs, job.SettleSeconds) = ((int)(PatchWindow ?? 10), (int)(DelayMs ?? 1000), (int)(SettleSeconds ?? 8));
        job.Quality = new()
        {
            Enabled = QualityEnabled, Enforce = QualityEnabled && Policy?.Key == "enforce",
            Limits = Sweeps.ToDictionary(s => s.Key, s => new AutomationLimit((double)(s.Average ?? 0), (double)(s.Maximum ?? 0))),
        };
        return job;
    }

    /// <summary>The finished job, or null with <see cref="Problem"/> set.</summary>
    public AutomationJob? Accept()
    {
        var job = Build();
        Problem = job.Problem() ?? "";
        return Problem.Length == 0 ? job : null;
    }
}
