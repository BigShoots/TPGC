namespace Tpgc.Calibration.Profiling;

/// <summary>A profile category: what kind of ICC profile is built and for which signal.</summary>
/// <param name="Key">sdr, windows-sdr, kde-hdr or windows-hdr.</param>
/// <param name="Label">Name in the drop-down.</param>
/// <param name="Hdr">True when the category is measured in HDR10 (PQ).</param>
/// <param name="Mhc2">True when the profile carries a Windows MHC2 tag.</param>
/// <param name="ModelDescription">The model description written into the profile.</param>
/// <param name="Description">What the category is.</param>
/// <param name="Compatibility">Where it works.</param>
/// <param name="Install">How it is installed, or empty.</param>
public sealed record IccCategory(string Key, string Label, bool Hdr, bool Mhc2, string ModelDescription,
    string Description, string Compatibility, string Install)
{
    /// <summary>Signal mode key: "sdr" or "hdr10".</summary>
    public string SignalMode => Hdr ? "hdr10" : "sdr";

    /// <summary>Highest code value of the patches: 255 for SDR, 1023 for HDR.</summary>
    public int InputMax => Hdr ? 1023 : 255;

    /// <summary>File name suffix of the category.</summary>
    public string FileSuffix => Key switch
    {
        "windows-sdr" => "SDR-MHC2",
        "kde-hdr" => "KDE-HDR",
        "windows-hdr" => "HDR-MHC2",
        _ => "SDR",
    };

    /// <summary>The help text: description, compatibility and installation.</summary>
    public string Help => string.Join(" ", new[] { Description, Compatibility, Install }.Where(s => s.Length > 0));

    public override string ToString() => Label;
}

/// <summary>A profile model (colprof algorithm).</summary>
/// <param name="Key">clut, xyz_clut, lab_clut, xyz_clut_debug_matrix, matrix, matrix_only, single_curve_matrix, gamma_matrix or single_gamma_matrix.</param>
/// <param name="Label">Name in the drop-down.</param>
/// <param name="ShortLabel">Name used in file names and reports.</param>
/// <param name="Argyll">The colprof -a letter.</param>
/// <param name="Family">"clut" or "matrix": decides the patch presets.</param>
/// <param name="Mhc2">True when the model keeps the matrix and tone-curve tags an MHC2 profile needs.</param>
/// <param name="Note">Help text.</param>
public sealed record IccModel(string Key, string Label, string ShortLabel, string Argyll, string Family, bool Mhc2, string Note)
{
    public bool IsClut => Family == "clut";

    public override string ToString() => Label;
}

/// <summary>A key and label for a drop-down.</summary>
public sealed record IccChoice(string Key, string Label, string Note = "")
{
    public override string ToString() => Label;
}

/// <summary>The fixed option lists of the Display Profiler, as the PGenerator+ WebUI offers them.</summary>
public static class IccCatalog
{
    public static IReadOnlyList<IccCategory> Categories { get; } =
    [
        new("sdr", "SDR", false, false, "SDR display",
            "Standard Dynamic Range ICC display profile built from measured patches with ArgyllCMS. Choose a compact shaper/matrix model or an XYZ cLUT with matrix fallback.",
            "Portable conventional ICC for Linux, Windows, macOS and other ICC-aware software. No MHC2 system-calibration data, so unmanaged desktop output is not corrected.",
            ""),
        new("kde-hdr", "HDR", true, false, "HDR ICC for KDE system-wide color management",
            "HDR display ICC without MHC2. Intended for system-wide HDR color management where the compositor can apply the full BToA cLUT (for example KWin on Plasma).",
            "KDE Plasma 6.7+ on Wayland with HDR enabled. For Windows Advanced Color, use HDR with MHC2 instead.",
            "Plasma 6.7+: enable HDR and select this file as the display HDR ICC profile in System Settings."),
        new("windows-sdr", "SDR with MHC2", false, true, "SDR ICC with MHC2 system calibration",
            "SDR ICC for Windows Advanced Color. With calibration enabled, a measured MHC2 matrix corrects primaries and white while per-channel curves correct response to the selected target. No calibration keeps MHC2 identity for a display already calibrated internally.",
            "Windows 10 version 2004+ Advanced Color, or KDE Plasma 6.5.3+ on Wayland. Apps that ignore MHC2 still get the standard matrix or cLUT fallback.",
            "Windows: Settings > System > Display > Color profile. Plasma 6.5.3+: select the file as the display ICC profile in System Settings."),
        new("windows-hdr", "HDR with MHC2", true, true, "HDR ICC with MHC2 system calibration",
            "HDR ICC for Windows Advanced Color. With calibration enabled, MHC2 uses a measured 3x3 matrix and per-channel response curves. No calibration keeps the MHC2 transform identity while retaining measured luminance metadata for a TV or display already calibrated internally.",
            "Windows Advanced Color or KDE Plasma 6.7+ on Wayland with HDR enabled. Do not use the legacy Color Management dialog for the Windows HDR association.",
            "Windows: enable HDR, then Settings > System > Display > Color profile as the HDR display default. Plasma 6.7+: enable HDR and select the file as the display ICC profile."),
    ];

    public static IReadOnlyList<IccModel> Models { get; } =
    [
        new("clut", "XYZ cLUT + matrix (recommended)", "XYZ cLUT + matrix", "X", "clut", true,
            "Recommended for detailed characterization. Creates an XYZ cLUT plus accurate matrix/TRC fallback tags so software without cLUT support can still use the profile."),
        new("xyz_clut", "XYZ cLUT only", "XYZ cLUT only", "x", "clut", false,
            "Creates only an XYZ lookup-table transform. Can model nonlinear color interactions, but has no matrix fallback for software that ignores display cLUT tags."),
        new("lab_clut", "Lab cLUT only", "L*a*b* cLUT only", "l", "clut", false,
            "Creates a Lab PCS lookup-table profile. Mainly useful for compatibility testing and specialized color-managed workflows. No matrix fallback."),
        new("xyz_clut_debug_matrix", "XYZ cLUT + debug matrix", "XYZ cLUT + debug matrix", "Y", "clut", false,
            "ArgyllCMS display XYZ cLUT with a debug matrix (colprof -aY). Useful for comparing matrix versus cLUT behavior. Not a production MHC2 fallback path."),
        new("matrix", "Shaper + matrix", "Curves + matrix", "s", "matrix", true,
            "Independent RGB shaper curves and a 3x3 colorant matrix. Compact, broadly compatible, and a good choice for displays with mostly separable channel behavior."),
        new("matrix_only", "Matrix only", "Matrix only", "m", "matrix", false,
            "A 3x3 colorant matrix with identity tone curves, so the profile describes the display as linear light. Smallest model; only meaningful when the signal path is already linearised."),
        new("single_curve_matrix", "Single shaper + matrix", "Single curve + matrix", "S", "matrix", true,
            "One shared shaper curve for all three channels plus a 3x3 matrix. Preserves neutral balance but cannot model different per-channel tone responses."),
        new("gamma_matrix", "Gamma + matrix", "Gamma + matrix", "g", "matrix", true,
            "A separate simple gamma exponent for each RGB channel plus a 3x3 matrix. Smaller but less flexible than full shaper curves."),
        new("single_gamma_matrix", "Single gamma + matrix", "Single gamma + matrix", "G", "matrix", true,
            "One shared gamma exponent plus a 3x3 matrix. Highly compatible, but only suitable for displays with a simple shared channel response."),
    ];

    public static IReadOnlyList<IccChoice> TargetTransfers { get; } =
    [
        new("srgb", "sRGB (Windows default)", "Recommended for a normal SDR desktop and standard PC content. Validate it with sRGB selected as Target Gamma."),
        new("gamma22", "Gamma 2.2", "Calibrates the raw SDR output to a pure 2.2 power response. Validate it with Gamma 2.2."),
        new("gamma24", "Gamma 2.4", "Calibrates the raw SDR output to a pure 2.4 power response. This is mainly useful in a controlled dark-room workflow."),
        new("bt1886", "BT.1886", "Uses the measured black and white levels to build a display-relative BT.1886 response. Validate it with BT.1886 and the same black reference."),
    ];

    public static IReadOnlyList<IccChoice> TableResolutions { get; } =
    [
        new("low", "Low"),
        new("medium", "Medium"),
        new("high", "High"),
        new("ultra", "Ultra"),
    ];

    public static IReadOnlyList<IccChoice> CalibrationModes { get; } =
    [
        new("vcgt", "Calibration with VCGT"),
        new("profile", "Calibration without VCGT"),
        new("none", "No calibration"),
    ];

    public static IReadOnlyList<IccChoice> IccVersions { get; } =
    [
        new("auto", "Automatic (recommended)"),
        new("2.2", "ICC v2.2"),
        new("4.4", "ICC v4.4 with CICP"),
    ];

    public static IReadOnlyList<IccChoice> B2aGrids { get; } = [new("33", "33³"), new("65", "65³")];

    public static IReadOnlyList<IccChoice> CicpPrimaries { get; } =
    [
        new("1", "1 - BT.709"), new("5", "5 - BT.470 BG"), new("6", "6 - SMPTE 170M"),
        new("9", "9 - BT.2020"), new("11", "11 - DCI-P3"), new("12", "12 - Display P3 D65"),
    ];

    public static IReadOnlyList<IccChoice> CicpTransfers { get; } =
    [
        new("1", "1 - BT.709"), new("4", "4 - Gamma 2.2"), new("5", "5 - Gamma 2.8"), new("8", "8 - Linear"),
        new("13", "13 - sRGB"), new("14", "14 - BT.2020 10-bit"), new("15", "15 - BT.2020 12-bit"),
        new("16", "16 - ST 2084 PQ"), new("18", "18 - HLG"),
    ];

    public static IReadOnlyList<IccChoice> CicpMatrices { get; } =
    [
        new("0", "0 - Identity RGB"), new("1", "1 - BT.709 YCbCr"), new("5", "5 - BT.470 BG YCbCr"),
        new("6", "6 - SMPTE 170M YCbCr"), new("9", "9 - BT.2020 non-constant"), new("10", "10 - BT.2020 constant"),
    ];

    public static IReadOnlyList<IccChoice> CicpRanges { get; } = [new("1", "1 - Full range"), new("0", "0 - Narrow range")];

    public static IReadOnlyList<IccChoice> PatchSizes { get; } =
    [
        new("2", "2% Window"), new("5", "5% Window"), new("10", "10% Window"), new("18", "18% Window"),
        new("25", "25% Window"), new("50", "50% Window"), new("75", "75% Window"), new("100", "100% Full Field"),
        new("apl_5", "5% APL (window on black)"), new("apl_10", "10% APL (window on black)"),
        new("apl_18", "18% APL (window on grey)"), new("apl_25", "25% APL (window on grey)"),
        new("apl_50", "50% APL (window on grey)"),
    ];

    /// <summary>The category with the key, or SDR.</summary>
    public static IccCategory Category(string? key) => Categories.FirstOrDefault(c => c.Key == key) ?? Categories[0];

    /// <summary>The model with the key, or the recommended cLUT model.</summary>
    public static IccModel Model(string? key) => Models.FirstOrDefault(m => m.Key == key) ?? Models[0];

    /// <summary>The target transfer with the key, or sRGB.</summary>
    public static IccChoice TargetTransfer(string? key) => TargetTransfers.FirstOrDefault(t => t.Key == key) ?? TargetTransfers[0];

    /// <summary>Display label of a target transfer without the "(Windows default)" note.</summary>
    public static string TransferShortLabel(string? key) => key switch
    {
        "gamma22" => "Gamma 2.2",
        "gamma24" => "Gamma 2.4",
        "bt1886" => "BT.1886",
        _ => "sRGB",
    };

    /// <summary>The ICC version used: automatic means v4.4 for KDE HDR and v2.2 for the others.</summary>
    public static string EffectiveIccVersion(string? requested, string categoryKey) => requested switch
    {
        "2.2" => "2.2",
        "4.4" => "4.4",
        _ => categoryKey == "kde-hdr" ? "4.4" : "2.2",
    };

    /// <summary>The colprof -q letter of a table resolution.</summary>
    public static string QualityLetter(string? resolution) => resolution switch
    {
        "low" => "l",
        "high" => "h",
        "ultra" => "u",
        _ => "m",
    };
}

/// <summary>The four CICP code points of an ICC v4.4 profile (ITU-T H.273).</summary>
public sealed record Cicp(int ColourPrimaries, int TransferCharacteristics, int MatrixCoefficients, int FullRange)
{
    /// <summary>Defaults for a category: BT.2020 / PQ for HDR, BT.709 / sRGB for SDR, identity RGB, full range.</summary>
    public static Cicp DefaultFor(string categoryKey) => IccCatalog.Category(categoryKey).Hdr
        ? new Cicp(9, 16, 0, 1)
        : new Cicp(1, 13, 0, 1);

    /// <summary>True when every code point is one the profiler offers.</summary>
    public bool IsSupported =>
        IccCatalog.CicpPrimaries.Any(c => c.Key == ColourPrimaries.ToString(System.Globalization.CultureInfo.InvariantCulture))
        && IccCatalog.CicpTransfers.Any(c => c.Key == TransferCharacteristics.ToString(System.Globalization.CultureInfo.InvariantCulture))
        && IccCatalog.CicpMatrices.Any(c => c.Key == MatrixCoefficients.ToString(System.Globalization.CultureInfo.InvariantCulture))
        && FullRange is 0 or 1;

    public override string ToString() => $"{ColourPrimaries}/{TransferCharacteristics}/{MatrixCoefficients}/{FullRange}";
}
