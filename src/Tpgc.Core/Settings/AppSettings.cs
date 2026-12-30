using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tpgc.Core.Settings;

/// <summary>What the user last chose. Saved as JSON in the per-user data folder.</summary>
public sealed class AppSettings
{
    /// <summary>Whether the user has seen the message shown before their first AutoCal.</summary>
    public bool HasSeenAutoCalWelcome { get; set; }

    /// <summary>Check GitHub for a newer TPGC when the app starts (a toast says so; nothing is installed without asking).</summary>
    public bool CheckForUpdatesAtStartup { get; set; } = true;

    /// <summary>Id of the selected pattern generator: builtin, companion, pgenerator, madtpg or lg.</summary>
    public string Generator { get; set; } = "builtin";

    /// <summary>Display the built-in generator uses, by name. Null means not chosen yet.</summary>
    public string? BuiltInDisplay { get; set; }

    public bool BuiltInFullscreen { get; set; } = true;

    /// <summary>Frames prepared from added videos are scaled to video levels (16-235) rather than full range.</summary>
    public bool DiagnosticVideoLimited { get; set; } = true;

    /// <summary>Address of the PGenerator used as a network generator.</summary>
    public string? PGeneratorAddress { get; set; }

    /// <summary>Address of the computer running madTPG. Null means search the local network.</summary>
    public string? MadTpgAddress { get; set; }

    /// <summary>Address ("host" or "host:port") of the TPGC Companion on another computer last used.</summary>
    public string? CompanionAddress { get; set; }

    /// <summary>TPGC Companions on other computers this TPGC paired with. They connect without a code.</summary>
    public List<PairedCompanionSetting> CompanionComputers { get; set; } = [];

    /// <summary>This computer acting as a TPGC Companion: the port it listens on.</summary>
    public int CompanionHostPort { get; set; } = 8090;

    /// <summary>This computer acting as a TPGC Companion: the display the patch window opens on (empty asks).</summary>
    public string? CompanionHostDisplay { get; set; }

    /// <summary>This computer acting as a TPGC Companion: copies of TPGC paired with it.</summary>
    public List<CompanionHostPairingSetting> CompanionHostPaired { get; set; } = [];


    /// <summary>Address of the LG TV last connected to.</summary>
    public string? LgAddress { get; set; }

    /// <summary>Detected LG TVs the operator chose Not Now for ("ssdp:" + address); not offered again.</summary>
    public List<string> LgDismissedDetections { get; set; } = [];

    /// <summary>ArgyllCMS display type selector last used with the meter.</summary>
    public string? MeterDisplayType { get; set; }

    /// <summary>Correction file last used with the meter.</summary>
    public string? MeterCorrection { get; set; }

    public int PatchWindowPercent { get; set; } = 10;

    /// <summary>The library LUT every measurement patch is passed through (Calibration card), or null.</summary>
    public string? CorrectionLut { get; set; }

    /// <summary>
    /// How the TPGC Pattern Generator and Companion treat the display's colour profile when measuring:
    /// "system" (the operating system applies it), "none", "clut" or "matrix" (the generator applies the
    /// active profile's cLUT or matrix itself). Null is "system".
    /// </summary>
    public string? ProfileHandling { get; set; }

    /// <summary>The last 3D LUT choice made by hand for Full Auto Cal (matrix with a fine tune by default).</summary>
    public string? FullAutoCalProfiling { get; set; }

    /// <summary>The last calibration level: "fast", "standard" (null), "thorough" or "advanced".</summary>
    public string? AutoCalLevel { get; set; }

    /// <summary>Whether the before/after reports count the luminance error. Null follows the greyscale setting of the charts.</summary>
    public bool? ReportIncludeLuminance { get; set; }

    /// <summary>The options last chosen by hand on the Advanced level.</summary>
    public bool FullAutoCalDarkDetail { get; set; }
    public bool FullAutoCalShadowFix { get; set; }
    public bool FullAutoCalTuneAfter { get; set; }

    /// <summary>
    /// The APL patch preset (PGenerator+ apl_N): 0 for a plain window; 5 and 10 are that window on
    /// black; 18, 25 and 50 are a 10 % window on a grey surround that holds the frame at that APL.
    /// </summary>
    public int PatchAplPreset { get; set; }

    /// <summary>The constant-APL level a measurement patch asks for, or null for a plain window.</summary>
    public int? MeasurementAplPercent => PatchAplPreset > 10 ? PatchAplPreset : null;

    /// <summary>Time to wait after a patch appears before reading it, in milliseconds.</summary>
    public int SettleMilliseconds { get; set; } = 1000;

    /// <summary>Peak luminance HDR10 content is assumed mastered for, in cd/m2; targets above the display peak roll off from it.</summary>
    public double HdrMasteringPeakNits { get; set; } = 1000;

    /// <summary>Signal mode measurements are made in: sdr, hdr10, hlg or dv.</summary>
    public string CalibrationSignal { get; set; } = "sdr";

    /// <summary>Target colour space key, or "auto" to follow the signal.</summary>
    public string TargetGamut { get; set; } = "auto";

    /// <summary>Target EOTF: bt1886, 2.2, 2.4, srgb, st2084 or hlg; empty follows the signal.</summary>
    public string TargetEotf { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public Tpgc.Core.Color.Chromaticity? SelectedWhite =>
        CustomWhiteEnabled && CustomWhiteX is double x && CustomWhiteY is double y
        && new Tpgc.Core.Color.Chromaticity(x, y).IsValid ? new(x, y) : null;

    public string DvPatchRange { get; set; } = "auto";
    public Dictionary<string, bool> DvMeasuredRanges { get; set; } = [];

    public string WhiteSource { get; set; } = "";
    public string WhiteObserver { get; set; } = "2015_2";
    public string WhiteDisplay { get; set; } = "";
    public string WhiteReference { get; set; } = "";
    public bool CustomWhiteEnabled { get; set; }
    public double? CustomWhiteX { get; set; }
    public double? CustomWhiteY { get; set; }

    /// <summary>PQ targets roll off (BT.2390) to the display peak instead of clipping.</summary>
    public bool HdrRollOff { get; set; } = true;

    /// <summary>HDR diffuse white in cd/m²; with Auto on it follows the 50 % PQ code.</summary>
    public double HdrDiffuseWhite { get; set; } = 92.2457;

    public bool HdrDiffuseWhiteAuto { get; set; } = true;

    /// <summary>Fixed target white and black in cd/m2; null follows the measured values.</summary>
    public double? TargetWhiteNits { get; set; }
    public double? TargetBlackNits { get; set; }

    /// <summary>Last chosen series: greyscale points ("2", "11", "21", "30", "101") and colour set key.</summary>
    public string GreyscaleSeries { get; set; } = "21";
    public string ColorSeries { get; set; } = "classic";

    /// <summary>Greyscale analysis: reference ("absolute" Relative Y, "eotf" with gamma, "relative" without), Grey World weight and formula key.</summary>
    public string GreyReference { get; set; } = "relative";
    public double GrayWorld { get; set; } = 1;
    public string GreyDeltaE { get; set; } = "deitp";

    /// <summary>ΔE formula of the two-point greyscale result bars.</summary>
    public string TwoPointDeltaE { get; set; } = "deitp";

    /// <summary>The Calibration page meter and target settings are collapsed.</summary>
    public bool MeterSettingsCollapsed { get; set; }

    /// <summary>Colour analysis: formula key and whether the luminance error is included.</summary>
    public string ColorDeltaE { get; set; } = "de2000";
    public bool ColorIncludeLuminance { get; set; }

    /// <summary>Split each ΔE bar into a colour-only base and a luminance cap (grey with w/gamma, colour with luminance).</summary>
    public bool GreySeparateLuminance { get; set; } = true;

    /// <summary>Greyscale RGB balance view: absolute, perceptual or hcfr (chromaticity).</summary>
    public string RgbBalanceFormula { get; set; } = "absolute";

    /// <summary>Meter noise on the RGB balance: "auto" (meter model), "measured" (repeat reads) or "off".</summary>
    public string MeterNoiseSource { get; set; } = "auto";

    public bool ColorSeparateLuminance { get; set; } = true;

    /// <summary>Low and high levels of the 2-point greyscale, in percent.</summary>
    public double TwoPointLow { get; set; } = 30;
    public double TwoPointHigh { get; set; } = 100;

    /// <summary>Custom greyscale values per signal mode, in the PGenerator+ greyscale profile format.</summary>
    public string GreyProfilesJson { get; set; } = "";

    /// <summary>User-defined greyscale and colour patch series, in the PGenerator+ custom series format.</summary>
    public string CustomSeriesJson { get; set; } = "";

    /// <summary>Wait after a new patch appears, before the meter delay starts.</summary>
    public int PatternDelayMilliseconds { get; set; }

    /// <summary>The longest pattern delay, 120 s, as the PGenerator web page allows.</summary>
    public const int MaxPatternDelayMilliseconds = 120_000;

    /// <summary>
    /// Refresh rate handed to the meter, stored as the PGenerator web page stores it: empty is Match Display
    /// Setting (the default: the PGenerator's active mode, else the meter detects), "auto" lets the meter work
    /// it out, else a rate in Hz. See <see cref="Tpgc.Core.Meters.MeterRefreshSetting"/>.
    /// </summary>
    public string MeterRefreshRate { get; set; } = "";

    /// <summary>ArgyllCMS observer for spectrometer readings (1931_2 is the standard observer).</summary>
    public string MeterObserver { get; set; } = "1931_2";

    /// <summary>
    /// Average several readings of patches whose expected luminance is below <see cref="LowLightTrigger"/>
    /// (colorimeters only). Best left off with an i1 Display Pro, which reads dark patches longer by itself.
    /// </summary>
    public bool LowLightEnabled { get; set; }

    /// <summary>
    /// How many readings are averaged: 2 is ArgyllCMS's averaging mode -Y a, 3 is aa and 5 is aaa.
    /// </summary>
    public int LowLightSamples { get; set; } = 3;

    /// <summary>Expected luminance in cd/m² below which readings are averaged.</summary>
    public double LowLightTrigger { get; set; } = 5;

    /// <summary>Start an i1 Display 3 with its AIO mode switched off (I1D3_DISABLE_AIO). Off by default.</summary>
    public bool MeterDisableAio { get; set; }

    /// <summary>
    /// The PGenerator output last used per signal mode (sdr, hdr10, hlg): bit depth, colour format,
    /// quantisation range and colorimetry. Choosing that signal mode again restores them.
    /// </summary>
    public Dictionary<string, int[]> OutputProfiles { get; set; } = [];

    /// <summary>
    /// The 5% Shadow Fix count of the last converged run, per LG model and picture mode ("model|mode"):
    /// the next run starts its first 5% correction there.
    /// </summary>
    public Dictionary<string, int> LgShadowSeeds { get; set; } = [];

    /// <summary>The calibration session new runs are saved under; a new one starts with "Start new session".</summary>
    public string CurrentSession { get; set; } = "";

    /// <summary>The name of <see cref="CurrentSession"/>; each run saved under it carries the name too.</summary>
    public string CurrentSessionName { get; set; } = "";

    /// <summary>Insert neutral patches between measurement patches.</summary>
    public bool PatternInsertion { get; set; } = true;

    public bool TimeInsertEnabled { get; set; } = true;

    /// <summary>How often a timed insert is shown, in seconds, in SDR and in HDR.</summary>
    public double TimeInsertSecondsSdr { get; set; } = 45;
    public double TimeInsertSecondsHdr { get; set; } = 5;
    public double TimeInsertDurationSeconds { get; set; } = 5;
    public double TimeInsertLevel { get; set; } = 25;

    /// <summary>Insert after every so many patches; off in SDR and on in HDR by default.</summary>
    public bool PatchInsertEnabledSdr { get; set; }
    public bool PatchInsertEnabledHdr { get; set; } = true;
    public int PatchInsertEvery { get; set; } = 1;
    public double PatchInsertDurationSeconds { get; set; } = 1;
    public double PatchInsertLevel { get; set; } = 10;

    /// <summary>Leave a neutral patch on screen while no measurement patch is shown.</summary>
    public bool StabilizationEnabled { get; set; }
    public double StabilizationStimulus { get; set; } = 25;
    public int StabilizationWindowPercent { get; set; } = 100;

    /// <summary>The stabilization patch's APL preset, coded like <see cref="PatchAplPreset"/>; 0 for a plain window.</summary>
    public int StabilizationAplPreset { get; set; }

    /// <summary>The constant-APL level the stabilization patch asks for, or null for a plain window.</summary>
    public int? StabilizationAplPercent => StabilizationAplPreset > 10 ? StabilizationAplPreset : null;

    /// <summary>
    /// With the stabilization pattern on: selecting a patch leaves the stabilization patch up and
    /// the measurement patch is shown only while it is being read.
    /// </summary>
    public bool StabilizationMeasurementOnly { get; set; }

    /// <summary>Beep when a measured series finishes.</summary>
    public bool SeriesBeep { get; set; }
    public bool KeepSeriesChartData { get; set; }

    /// <summary>Dim the rest of each Calibration chart when one patch is selected by hand.</summary>
    public bool ChartFocus { get; set; } = true;

    /// <summary>Scale of the whole interface: 0.75 to 1.25, 1 for 100 %.</summary>
    public double InterfaceZoom { get; set; } = 1;

    /// <summary>Application theme: "dark" (default) or "light".</summary>
    public string Theme { get; set; } = "dark";

    /// <summary>The Live Information drawer on the right of the main window is open.</summary>
    public bool LiveInfoOpen { get; set; }

    /// <summary>Calibration overlays of the red, green and blue gamma and EOTF.</summary>
    public bool PerChannelGamma { get; set; }

    /// <summary>HDR gamma chart: plot the steps at the panel clip too.</summary>
    public bool GammaShowAbovePeak { get; set; }

    public bool EotfPerChannel { get; set; }

    /// <summary>Chromaticity chart layers: target squares, gamut triangles, spectral locus.</summary>
    public bool CieShowTargets { get; set; } = true;

    public bool CieShowGamut { get; set; } = true;

    public bool CieShowLocus { get; set; } = true;

    /// <summary>Chromaticity chart view: "xy" (CIE 1931) or "uv" (CIE 1976 u′v′).</summary>
    public string CieDiagram { get; set; } = "xy";

    /// <summary>Luminance-error rings on the chromaticity chart (drawn when the colour ΔE includes luminance).</summary>
    public bool CieShowRings { get; set; } = true;

    /// <summary>3D chromaticity view, its xyY axes and the drop lines to the floor.</summary>
    public bool Cie3D { get; set; }

    public bool Cie3DXyY { get; set; }

    public bool CieDropLines { get; set; } = true;
}

/// <summary>A TPGC Companion on another computer that this TPGC paired with.</summary>
public sealed class PairedCompanionSetting
{
    /// <summary>The address it was reached at when it paired.</summary>
    public string Address { get; set; } = "";

    /// <summary>The token the companion gave; TPGC presents it to connect without a code.</summary>
    public string Token { get; set; } = "";

    /// <summary>The computer's name, as the companion reported it.</summary>
    public string Computer { get; set; } = "";

    public string Platform { get; set; } = "";

    public DateTime PairedUtc { get; set; }
}

/// <summary>A copy of TPGC that paired with this computer's TPGC Companion.</summary>
public sealed class CompanionHostPairingSetting
{
    public string Token { get; set; } = "";

    /// <summary>The computer TPGC runs on, as it reported it.</summary>
    public string Computer { get; set; } = "";

    public DateTime PairedUtc { get; set; }
}

/// <summary>
/// Loads and saves <see cref="AppSettings"/>. Saving replaces the file in one step and keeps the
/// file it replaces as settings.json.bak. A damaged file is set aside as settings.json.bad-&lt;time&gt;
/// (so the next save cannot overwrite it) and the last good copy, or the defaults, are used.
/// </summary>

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _path;

    public SettingsStore(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "settings.json");
    }

    public string FilePath => _path;

    /// <summary>The copy of the last settings file a save replaced.</summary>
    public string BackupPath => _path + ".bak";

    /// <summary>
    /// What went wrong the last time <see cref="Load"/> could not read the settings, for the app to
    /// tell the user once; null when the file was read or there was none.
    /// </summary>
    public string? LoadProblem { get; private set; }

    /// <summary>Reads the settings. A missing file gives the defaults; a damaged one, the backup or the defaults.</summary>
    public AppSettings Load()
    {
        LoadProblem = null;
        if (!File.Exists(_path)) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options)
                ?? throw new JsonException("The settings file is empty.");
        }
        catch (JsonException error)
        {
            var kept = SetAside();
            var fromBackup = ReadBackup();
            LoadProblem = "The settings file could not be read (" + error.Message + "). "
                + (kept is not null ? "It was kept as " + Path.GetFileName(kept) + ". " : "")
                + (fromBackup is not null ? "The last good settings were restored from " + Path.GetFileName(BackupPath) + "." : "Default settings are in use.");
            return fromBackup ?? new AppSettings();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The file may be fine but locked: leave it alone, and do not let a later save replace it unseen.
            LoadProblem = "The settings file could not be opened (" + error.Message + "). Default settings are in use.";
            return new AppSettings();
        }
    }

    // Renames the damaged file so a save cannot overwrite it; returns the new path, or null when it could not be moved.
    private string? SetAside()
    {
        var stem = _path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var bad = stem;
        for (int n = 2; File.Exists(bad); n++) bad = stem + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            File.Move(_path, bad);
            return bad;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private AppSettings? ReadBackup()
    {
        try
        {
            return File.Exists(BackupPath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(BackupPath), Options) : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(AppSettings settings)
    {
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Options));
        if (File.Exists(_path))
        {
            try
            {
                // Swaps the files in one step and keeps the replaced one as the backup.
                File.Replace(temporary, _path, BackupPath, ignoreMetadataErrors: true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // Some file systems cannot replace in place: copy the backup, then move the new file over.
                File.Copy(_path, BackupPath, overwrite: true);
            }
        }
        File.Move(temporary, _path, overwrite: true);
    }
}
