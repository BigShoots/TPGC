using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Series;

/// <summary>The kind of series to build.</summary>
public enum SeriesType
{
    /// <summary>Neutral steps from black to white.</summary>
    Greyscale,

    /// <summary>White, black, the ColorChecker patches and the six full primaries and secondaries.</summary>
    Colors,

    /// <summary>White followed by saturation sweeps of the six primaries and secondaries.</summary>
    Saturations,

    /// <summary>A regular RGB lattice (cube), optionally led by a grey ramp.</summary>
    Lattice,

    /// <summary>A user-defined patch list (<see cref="SeriesOptions.Custom"/>).</summary>
    Custom,
}

/// <summary>The greyscale point sets.</summary>
public enum GreyscaleSet
{
    /// <summary>A low and a high point, for two-point white balance.</summary>
    TwoPoint,

    /// <summary>0 to 100 % in steps of 10.</summary>
    Points11,

    /// <summary>0 to 100 % in steps of 5.</summary>
    Points21,

    /// <summary>30 points with extra steps near black. HDR10 only; other modes get the 21-point set.</summary>
    Points30,

    /// <summary>0 to 100 % in steps of 1 (101 patches).</summary>
    Points101,

    /// <summary>
    /// The ladder that follows the white balance slots of LG televisions: 28 patches for limited SDR
    /// (with 99, 105 and 109 %), 28 for full SDR (25 slots, three of them read twice) and black plus
    /// the 20 tabulated slots for HDR10 and Dolby Vision.
    /// </summary>
    Lg26,
}

/// <summary>The patch sets of the colour series.</summary>
public enum ColorSet
{
    /// <summary>ColorChecker Classic references given as xyY and solved for the signal in use.</summary>
    ColorCheckerClassic,

    /// <summary>The same 24 patches given as fixed legal-range video levels (the HCFR GCD disc).</summary>
    HcfrGcdClassic,

    /// <summary>The X-Rite ColorChecker SG (up to 96 patches; references outside the target gamut are dropped).</summary>
    ColorCheckerSg,

    /// <summary>The skin tones of the ColorChecker SG (up to 19 patches with white and black).</summary>
    ColorCheckerSgSkin,

    /// <summary>Colours of real HDR pictures at the brightness they have there (up to 50 patches; PQ signals).</summary>
    HdrContent,

    /// <summary>The same with greys, more skin tones and light and dark surface hues (up to 120 patches).</summary>
    HdrContentExtended,

    /// <summary>
    /// A MacLeod-Boynton equal-luminance hue circle: the gamut's mid neutral and 36 directions
    /// 10° apart, with the 2754/4099 threshold-scaled radii, scaled to stay inside the gamut.
    /// </summary>
    MbHueCircle,

    /// <summary>The eight focal colours of Cao, Pokorny and Smith (2005), each as bright as the gamut allows.</summary>
    MbFocal,

    /// <summary>A deterministic 64-patch reconstruction of the OSA-UCS colour-naming map of the same paper.</summary>
    MbOsaUcs,
}

/// <summary>The saturation sweep variants.</summary>
public enum SaturationSet
{
    /// <summary>25, 50, 75 and 100 % at a fixed drive level below peak.</summary>
    Sweep,

    /// <summary>0 to 100 % in steps of 25 at the luminance of the full primary (the HCFR sequence).</summary>
    ConstantLuminance,
}

/// <summary>Mastering primaries declared with an HDR signal. They pick the automatic target gamut.</summary>
public enum MasteringPrimaries
{
    /// <summary>Not set, or the same as the container.</summary>
    Default,

    /// <summary>P3 with D65 white.</summary>
    P3D65,

    /// <summary>P3 with the DCI white.</summary>
    P3Dci,
}

/// <summary>The order of the lattice nodes.</summary>
public enum LatticeOrder
{
    /// <summary>Nodes are visited with a stride near the golden ratio so neighbours in time are far apart in colour.</summary>
    Spread,

    /// <summary>Red outermost, then green, then blue.</summary>
    Grid,
}

/// <summary>Settings of a lattice series.</summary>
public sealed record LatticeOptions
{
    /// <summary>Nodes per axis, 3 to 50.</summary>
    public int Size { get; init; } = 9;

    /// <summary>Points of the leading grey ramp. Fewer than 2 means none; at most 101.</summary>
    public int GreyPoints { get; init; }

    /// <summary>Nodes whose BT.709 luma is below this percentage are left out. 0 to 50.</summary>
    public double ThresholdPercent { get; init; }

    public LatticeOrder Order { get; init; } = LatticeOrder.Spread;

    /// <summary>Reverses the node order before the corner nodes are moved to the front.</summary>
    public bool Reverse { get; init; }

    /// <summary>Spaces the nodes evenly in light instead of evenly in signal.</summary>
    public bool LightSpacing { get; init; }

    /// <summary>With <see cref="LightSpacing"/>: the signal is PQ, otherwise a 2.4 power law.</summary>
    public bool Pq { get; init; }

    /// <summary>With <see cref="LightSpacing"/> and <see cref="Pq"/>: the luminance of the top node, 100 to 10000 cd/m2.</summary>
    public double PeakNits { get; init; } = 1000;
}

/// <summary>Everything the user chooses that decides which patches a series contains.</summary>
public sealed record SeriesOptions
{
    public SeriesType Type { get; init; } = SeriesType.Greyscale;

    /// <summary>Point set for <see cref="SeriesType.Greyscale"/>.</summary>
    public GreyscaleSet Greyscale { get; init; } = GreyscaleSet.Points21;

    /// <summary>Patch set for <see cref="SeriesType.Colors"/>.</summary>
    public ColorSet Colors { get; init; } = ColorSet.ColorCheckerClassic;

    /// <summary>The MacLeod-Boynton series use the CIE 170-2 10° cone fundamentals instead of 2°.</summary>
    public bool ConeTenDegree { get; init; }

    /// <summary>
    /// Ends a ColorChecker Classic or HCFR GCD series with the six gamut corners (the 30-patch
    /// sets); off gives the 24-patch sets. The SG sets never add them.
    /// </summary>
    public bool ColorPrimaries { get; init; } = true;

    /// <summary>Variant for <see cref="SeriesType.Saturations"/>.</summary>
    public SaturationSet Saturations { get; init; } = SaturationSet.Sweep;

    /// <summary>Settings for <see cref="SeriesType.Lattice"/>; defaults apply when null.</summary>
    public LatticeOptions? Lattice { get; init; }

    /// <summary>The patch list for <see cref="SeriesType.Custom"/>.</summary>
    public CustomPatchSeries? Custom { get; init; }

    public SignalMode Signal { get; init; } = SignalMode.Sdr;

    /// <summary>Range of the output signal. Colour, saturation and lattice codes are written in it.</summary>
    public SignalRange Range { get; init; } = SignalRange.Full;

    /// <summary>
    /// Range the SDR greyscale codes are written in when it differs from <see cref="Range"/>.
    /// The LG ladder ignores it and follows <see cref="Range"/>.
    /// </summary>
    public SignalRange? PatternRange { get; init; }

    /// <summary>
    /// Output bit depth: 8, 10 or 12. Twelve-bit links use 10-bit codes. Dolby Vision always uses
    /// 12-bit limited codes whatever is set here.
    /// </summary>
    public int BitDepth { get; init; } = 8;

    /// <summary>Output colour format: 0 = RGB, 1 or 2 = YCbCr.</summary>
    public int ColorFormat { get; init; }

    /// <summary>
    /// Target curve. Dolby Vision replaces it with power 2.2 (relative mapping) or ST 2084 (absolute
    /// mapping). HDR10 patches are PQ coded only when this is <see cref="TargetGamma.St2084"/>.
    /// </summary>
    public TargetGamma Gamma { get; init; } = TargetGamma.Bt1886;

    public bool DvFullRange { get; init; }

    /// <summary>Dolby Vision mapping. <see cref="DvMapMode.None"/> is read as relative.</summary>
    public DvMapMode DvMapMode { get; init; } = DvMapMode.Relative;

    /// <summary>Dolby Vision interface. <see cref="DvInterface.None"/> is read as standard.</summary>
    public DvInterface DvInterface { get; init; } = DvInterface.Standard;

    /// <summary>Window area as a percentage of the screen, 1 to 100.</summary>
    public int WindowPercent { get; init; } = 10;

    /// <summary>True for an OLED with a white subpixel, whose saturated colours are dimmer under relative Dolby Vision mapping.</summary>
    public bool WrgbDisplay { get; init; }

    /// <summary>Average picture level for constant-APL patches, or null for a plain window.</summary>
    public int? AplPercent { get; init; }

    /// <summary>HDR static metadata, in cd/m2. The maximum also serves as the signal peak for targets.</summary>
    public double MaxLuminance { get; init; } = 1000;
    public double MinLuminance { get; init; } = 0.005;
    /// <summary>Content light level; null follows <see cref="MaxLuminance"/>, as the device does when its settings have none.</summary>
    public int? MaxCll { get; init; }
    public int MaxFall { get; init; } = 400;

    /// <summary>Target gamut key ("bt709", "bt2020", "p3d65", "p3dci"), or null to follow the signal.</summary>
    public string? TargetGamut { get; init; }

    /// <summary>True when the SDR signal is sent with BT.2020 colorimetry.</summary>
    public bool Bt2020Container { get; init; }

    public MasteringPrimaries Primaries { get; init; } = MasteringPrimaries.Default;

    /// <summary>A white point that replaces the white of the target gamut. Not used with the DCI gamut.</summary>
    public Chromaticity? CustomWhite { get; init; }

    /// <summary>
    /// Luminance of display white in cd/m2 when known (measured earlier or entered by hand). PQ
    /// targets are expressed relative to it. Null falls back to <see cref="MaxLuminance"/>.
    /// </summary>
    public double? TargetWhiteNits { get; init; }

    /// <summary>The white of the display is to be measured in this run.</summary>
    public bool UseMeasuredWhite { get; init; }

    /// <summary>The black of the display is to be measured in this run.</summary>
    public bool UseMeasuredBlack { get; init; }

    /// <summary>A white reading is already at hand, so none is added.</summary>
    public bool HasSavedWhiteReference { get; init; }

    /// <summary>A black reading is already at hand, so none is added.</summary>
    public bool HasSavedBlackReference { get; init; }

    /// <summary>Low point of the two-point set, in percent.</summary>
    public double TwoPointLow { get; init; } = 30;

    /// <summary>High point of the two-point set, in percent.</summary>
    public double TwoPointHigh { get; init; } = 100;

    /// <summary>
    /// Stimulus percentages that replace the nominal ones, one per slot in the order of
    /// <see cref="SeriesBuilder.GreyscaleSlots(SeriesOptions)"/>. Used only when the count equals the
    /// number of slots; not used by the two-point set. Targets stay on the nominal slots.
    /// </summary>
    public IReadOnlyList<double>? CustomStimulus { get; init; }

    /// <summary>Per-channel replacements for <see cref="CustomStimulus"/>, same rules.</summary>
    public IReadOnlyList<double>? CustomStimulusR { get; init; }
    public IReadOnlyList<double>? CustomStimulusG { get; init; }
    public IReadOnlyList<double>? CustomStimulusB { get; init; }
}
