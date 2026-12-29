using System.Globalization;
using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Series;

/// <summary>
/// Builds the ordered patch list of a measurement series from the user's choices. Code values are
/// final: they are already encoded for the signal mode, range and bit depth.
/// </summary>
public static partial class SeriesBuilder
{
    /// <summary>Luminance of diffuse white for ColorChecker patches in PQ modes, in cd/m2.</summary>
    public const double ColorCheckerReferenceNits = 100;

    /// <summary>Luminance of diffuse white of the HCFR sequences in HDR10, in cd/m2.</summary>
    public const double HcfrPqReferenceNits = 94.37844;

    /// <summary>Builds the series described by <paramref name="options"/>.</summary>
    /// <exception cref="ArgumentException">A value is outside what the series can be built for.</exception>
    public static MeasurementSeries Build(SeriesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var context = new BuildContext(options);
        List<Draft> drafts;
        string type, title;
        SignalCodePolicy? insertionCodes = null;
        switch (options.Type)
        {
            case SeriesType.Greyscale:
                drafts = BuildGreyscale(context, out title, out insertionCodes);
                type = "greyscale";
                break;
            case SeriesType.Colors:
                drafts = BuildColors(context);
                if (context.Mode == SignalMode.Hlg) RetargetHlg(context, drafts);
                if (context.Mode is SignalMode.Hdr10 or SignalMode.DolbyVision) RetargetHdr(context, drafts);
                AddReferenceSteps(context, drafts);
                type = "colors";
                title = options.Colors switch
                {
                    ColorSet.HcfrGcdClassic => "HCFR GCD Classic",
                    ColorSet.MbHueCircle => "MacLeod-Boynton hue circle",
                    ColorSet.MbFocal => "MacLeod-Boynton focal colours",
                    ColorSet.MbOsaUcs => "MacLeod-Boynton OSA-UCS map",
                    _ => "ColorChecker",
                };
                break;
            case SeriesType.Saturations:
                drafts = BuildSaturations(context);
                if (context.Mode == SignalMode.Sdr && options.Saturations == SaturationSet.ConstantLuminance) RetargetConstantSdr(context, drafts);
                if (context.Mode == SignalMode.Hlg) RetargetHlg(context, drafts);
                if (context.Mode is SignalMode.Hdr10 or SignalMode.DolbyVision) RetargetHdr(context, drafts);
                AddReferenceSteps(context, drafts);
                type = "saturations";
                title = options.Saturations == SaturationSet.ConstantLuminance
                    ? "Saturation sweep (constant luminance)" : "Saturation sweep";
                break;
            case SeriesType.Lattice:
                drafts = BuildLattice(context, out title);
                AddReferenceSteps(context, drafts);
                type = "lattice";
                break;
            case SeriesType.Custom:
                drafts = BuildCustom(context, out title, out type);
                break;
            default:
                throw new ArgumentException("Unknown series type.", nameof(options));
        }
        return new MeasurementSeries
        {
            Type = type,
            Title = title,
            Key = KeyOf(options),
            Signal = options.Signal,
            InsertionCodes = insertionCodes,
            Steps = drafts.Select(d => d.ToStep(options, context.PqCoded ? context.PqWhiteReference : null)).ToList(),
        };
    }

    /// <summary>The patch-set key of a built-in series (see <see cref="MeasurementSeries.Key"/>), or "" for lattice and custom series.</summary>
    public static string KeyOf(SeriesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Type switch
        {
            SeriesType.Greyscale => options.Greyscale switch
            {
                GreyscaleSet.TwoPoint => "2",
                GreyscaleSet.Points11 => "11",
                GreyscaleSet.Points30 => "30",
                GreyscaleSet.Points101 => "101",
                GreyscaleSet.Lg26 => "lg26",
                _ => "21",
            },
            SeriesType.Colors => options.Colors switch
            {
                ColorSet.HcfrGcdClassic => options.ColorPrimaries ? "hcfr" : "hcfr24",
                ColorSet.ColorCheckerSg => "sg96",
                ColorSet.ColorCheckerSgSkin => "sgskin",
                ColorSet.HdrContent => "hdrcontent",
                ColorSet.HdrContentExtended => "hdrcontent120",
                ColorSet.MbHueCircle => "mbhue",
                ColorSet.MbFocal => "mbfocal",
                ColorSet.MbOsaUcs => "mbosa",
                _ => options.ColorPrimaries ? "classic" : "classic24",
            },
            SeriesType.Saturations => options.Saturations == SaturationSet.ConstantLuminance ? "satcl" : "sat",
            _ => "",
        };
    }

    /// <summary>
    /// The point set the older product selects for a requested point count: 2, 11, 100 (also asked
    /// for as 256), 30 in HDR10, 26 when the LG ladder is asked for, and 21 for everything else.
    /// </summary>
    public static GreyscaleSet GreyscaleSetForPoints(int points, SignalMode signal, bool lgLadder = false)
    {
        if (points == 256) points = 100;
        return points switch
        {
            2 => GreyscaleSet.TwoPoint,
            11 => GreyscaleSet.Points11,
            100 => GreyscaleSet.Points101,
            30 when signal == SignalMode.Hdr10 => GreyscaleSet.Points30,
            26 when lgLadder => GreyscaleSet.Lg26,
            _ => GreyscaleSet.Points21,
        };
    }

    /// <summary>Colour patch set for a requested point count: 29 is the fixed-level set, anything else the classic one.</summary>
    public static ColorSet ColorSetForPoints(int points)
        => points == 29 ? ColorSet.HcfrGcdClassic : ColorSet.ColorCheckerClassic;

    /// <summary>Saturation variant for a requested point count: 25 is constant luminance, anything else the sweep.</summary>
    public static SaturationSet SaturationSetForPoints(int points)
        => points == 25 ? SaturationSet.ConstantLuminance : SaturationSet.Sweep;

    // Rounds a non-negative value to the nearest integer, halves up.
    private static double Round(double value) => Math.Floor(value + 0.5);

    private static double Clamp01(double value) => !(value > 0) ? 0 : value > 1 ? 1 : value;

    private static string Number(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>Values derived once from the options and shared by the builders.</summary>
    private sealed class BuildContext
    {
        public BuildContext(SeriesOptions options)
        {
            Options = options;
            if (options.BitDepth != 8 && options.BitDepth != 10 && options.BitDepth != 12)
                throw new ArgumentException("Bit depth must be 8, 10 or 12.", nameof(options));
            if (options.ColorFormat < 0 || options.ColorFormat > 2)
                throw new ArgumentException("Colour format must be 0, 1 or 2.", nameof(options));
            if (options.WindowPercent < 1 || options.WindowPercent > 100)
                throw new ArgumentException("Window size must be 1 to 100 percent.", nameof(options));
            if (options.TargetGamut is { } gamut && RgbColorSpace.FromKey(gamut) is null)
                throw new ArgumentException("Unknown target gamut.", nameof(options));
            Mode = options.Signal;
            DvAbsolute = Mode == SignalMode.DolbyVision && options.DvMapMode == DvMapMode.Absolute;
            DvRelative = Mode == SignalMode.DolbyVision && !DvAbsolute;
            // Dolby Vision fixes the curve by its mapping; HLG and unset curves fall back to BT.1886.
            Gamma = Mode == SignalMode.DolbyVision
                ? (DvAbsolute ? TargetGamma.St2084 : TargetGamma.Gamma22)
                : options.Gamma == TargetGamma.Hlg ? TargetGamma.Bt1886 : options.Gamma;
            Exponent = Gamma == TargetGamma.Gamma22 ? 2.2 : 2.4;
            double max = options.MaxLuminance;
            MaxLuminance = !(max > 0) ? 1000 : Math.Min(max, 10000);
            WhiteNits = options.TargetWhiteNits is { } white && white > 0 ? white : 0;
        }

        public SeriesOptions Options { get; }
        public SignalMode Mode { get; }
        public bool DvAbsolute { get; }
        public bool DvRelative { get; }
        public TargetGamma Gamma { get; }
        public double Exponent { get; }
        public double MaxLuminance { get; }

        /// <summary>Known display white in cd/m2, or 0.</summary>
        public double WhiteNits { get; }

        /// <summary>True when colour codes are PQ: HDR10 and Dolby Vision with absolute mapping.</summary>
        public bool PqCoded => Mode == SignalMode.Hdr10 || DvAbsolute;

        /// <summary>The white that PQ targets are relative to: the known display white, else the signal peak.</summary>
        public double PqWhiteReference => WhiteNits > 0 ? WhiteNits : MaxLuminance;

        /// <summary>Relative linear light to signal on the target curve.</summary>
        public double LinearToSignal(double linear)
        {
            if (!(linear > 0)) return 0;
            if (linear > 1) linear = 1;
            if (Mode == SignalMode.DolbyVision)
                return DvAbsolute ? TransferFunctions.PqEncode(linear * 10000) : linear;
            if (Gamma == TargetGamma.Srgb) return TransferFunctions.SrgbEncode(linear);
            if (Mode == SignalMode.Hdr10 && Gamma == TargetGamma.St2084)
                return TransferFunctions.PqEncode(linear * 10000);
            return Math.Pow(linear, 1 / Exponent);
        }

        /// <summary>Signal to relative linear light on the target curve.</summary>
        public double SignalToLinear(double signal)
        {
            if (!(signal > 0)) return 0;
            if (signal > 1) signal = 1;
            if (Mode == SignalMode.DolbyVision)
                return DvAbsolute ? TransferFunctions.PqDecodeNormalized(signal) : signal;
            if (Gamma == TargetGamma.Srgb) return TransferFunctions.SrgbDecode(signal);
            if (Mode == SignalMode.Hdr10 && Gamma == TargetGamma.St2084)
                return TransferFunctions.PqDecodeNormalized(signal);
            return Math.Pow(signal, Exponent);
        }
    }

    /// <summary>A step while it is being built.</summary>
    private sealed class Draft
    {
        public required string Name { get; init; }
        public double R { get; set; }
        public double G { get; set; }
        public double B { get; set; }
        public int InputMax { get; init; } = 255;
        public SignalRange Range { get; init; }
        public SeriesStepKind Kind { get; init; } = SeriesStepKind.Custom;
        public double? Stimulus { get; init; }
        public double? Nominal { get; init; }
        public double? Signal { get; init; }
        public double? Saturation { get; init; }
        public Chromaticity? Target { get; set; }
        public double? RelativeLuminance { get; set; }
        public double? AuthoredLuminance { get; init; }
        public double? ExpectedLuminance { get; set; }
        public double? ExpectedRelativeLuminance { get; set; }
        public bool HasAuthoredChromaticity { get; init; }
        public bool IsWhite { get; set; }
        public bool IsBlack { get; set; }
        public TimeSpan? Settle { get; set; }

        public bool IsNeutral => R == G && G == B;

        /// <param name="pqWhiteReference">
        /// PQ modes: the cd/m2 that relative colour targets are scaled to, so their absolute
        /// target can be given. Greyscale steps are relative to the PQ peak instead and get none.
        /// </param>
        public SeriesStep ToStep(SeriesOptions options, double? pqWhiteReference = null) => new()
        {
            TargetLuminance = AuthoredLuminance ?? (pqWhiteReference is > 0 && RelativeLuminance is { } relative && !IsWhite && !IsBlack
                && Kind is SeriesStepKind.Primary or SeriesStepKind.Secondary or SeriesStepKind.Saturation or SeriesStepKind.ColorChecker
                ? relative * pqWhiteReference.Value : null),
            HasAuthoredLuminance = AuthoredLuminance.HasValue,
            HasAuthoredChromaticity = HasAuthoredChromaticity,
            Name = Name,
            Kind = Kind,
            StimulusPercent = Stimulus,
            NominalPercent = Nominal,
            SignalPercent = Signal,
            SaturationPercent = Saturation,
            TargetChromaticity = Target,
            TargetRelativeLuminance = RelativeLuminance,
            ExpectedLuminance = ExpectedLuminance,
            ExpectedRelativeLuminance = ExpectedRelativeLuminance,
            IsWhiteReference = IsWhite,
            IsBlackReference = IsBlack,
            SettleOverride = Settle,
            Patch = new PatchRequest
            {
                R = R,
                G = G,
                B = B,
                InputMax = InputMax,
                WindowPercent = options.WindowPercent,
                AplPercent = options.AplPercent,
                Signal = options.Signal,
                Range = Range,
                MaxLuminance = options.MaxLuminance,
                MinLuminance = options.MinLuminance,
                MaxCll = options.MaxCll ?? (int)Math.Round(Math.Clamp(options.MaxLuminance, 1, 10000)),
                MaxFall = options.MaxFall,
                Name = Name,
            },
        };
    }

    /// <summary>Code range of colour, saturation and lattice patches.</summary>
    private readonly record struct ChromaRange(double Min, double Span, double Max, int InputMax, SignalRange Range);

    // Colour patches use 8-bit or 10-bit codes in the output range. Dolby Vision uses 12-bit
    // limited codes.
    private static ChromaRange ResolveChromaRange(BuildContext c)
    {
        var o = c.Options;
        bool dv = c.Mode == SignalMode.DolbyVision;
        var policy = SignalCodePolicy.Create(new SignalCodeRequest
        {
            Mode = c.Mode,
            PatternRange = o.Range,
            MaxBpc = o.BitDepth >= 10 ? 10 : 8,
            Strategy = dv ? CodeStrategy.DvSeries : CodeStrategy.Standard,
            DvSeriesCodeBits = dv ? 12 : null,
            DvSeriesFullRange = dv && o.DvFullRange && o.DvMapMode != DvMapMode.Absolute,
            DvInterface = o.DvInterface == DvInterface.None ? DvInterface.Standard : o.DvInterface,
        }) ?? throw new ArgumentException("The signal settings do not give a code range.");
        return new ChromaRange(policy.LegalMin, policy.NominalWhiteCode - policy.LegalMin, policy.NominalWhiteCode,
            policy.InputMax, policy.PatternRange);
    }

    /// <summary>The gamut a series with these options scores its colour patches against
    /// (its "Auto" rule: P3 for HDR10 and Dolby Vision, the container for HLG, BT.709 for SDR).</summary>
    public static RgbColorSpace TargetGamut(SeriesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new GamutSetup(new BuildContext(options)).Target;
    }

    /// <summary>The gamuts a colour series works in.</summary>
    private sealed class GamutSetup
    {
        public GamutSetup(BuildContext c)
        {
            var o = c.Options;
            var container = c.Mode != SignalMode.Sdr || o.Bt2020Container ? RgbColorSpace.Bt2020 : RgbColorSpace.Bt709;
            var auto = container;
            if (c.Mode == SignalMode.DolbyVision) auto = RgbColorSpace.P3D65;
            else if (c.Mode == SignalMode.Hdr10)
                auto = o.Primaries == MasteringPrimaries.P3Dci ? RgbColorSpace.P3Dci : RgbColorSpace.P3D65;
            else if (c.Mode == SignalMode.Hlg)
                auto = o.Primaries switch
                {
                    MasteringPrimaries.P3D65 => RgbColorSpace.P3D65,
                    MasteringPrimaries.P3Dci => RgbColorSpace.P3Dci,
                    _ => container,
                };
            Target = o.TargetGamut is { } key ? RgbColorSpace.FromKey(key)! : auto;
            // PQ and HLG signals travel in the container, so the stimulus is solved there. SDR and
            // Dolby Vision with relative mapping are solved in the target gamut itself.
            Solve = c.Mode == SignalMode.Hlg || c.PqCoded ? container : Target;
            Chromaticity? custom = o.CustomWhite is { } w && w.X > 0 && w.Y > 0 && w.X < 1 && w.Y < 1 && w.X + w.Y < 1
                // P3-DCI has a white of its own, so a custom white is not in force there at all.
                && AcceptsCustomWhite(Target) ? w : null;
            TargetWhite = custom ?? Target.White;
            SolveWhite = custom is not null && AcceptsCustomWhite(Solve) ? TargetWhite : Solve.White;
            Target = Target.WithWhite(TargetWhite);
            Solve = Solve.WithWhite(SolveWhite);
        }

        /// <summary>The gamut patches are scored against.</summary>
        public RgbColorSpace Target { get; }

        /// <summary>The gamut the RGB values are sent in.</summary>
        public RgbColorSpace Solve { get; }
        public Chromaticity TargetWhite { get; }
        public Chromaticity SolveWhite { get; }

        private static bool AcceptsCustomWhite(RgbColorSpace space) => space.Key is "bt709" or "bt2020" or "p3d65";
    }

    private static Draft WhiteStep(ChromaRange range, Chromaticity white, SeriesStepKind kind) => new()
    {
        Name = "White",
        R = range.Max,
        G = range.Max,
        B = range.Max,
        InputMax = range.InputMax,
        Range = range.Range,
        Kind = kind,
        Stimulus = 100,
        Target = white,
        RelativeLuminance = 1,
        IsWhite = true,
    };

    // HLG codes carry scene light. A display applies the system gamma to the scene luminance of the
    // whole triplet, so the targets are worked out again from the codes that are sent: luminance
    // relative to peak white, and for coloured patches the chromaticity the display shows.
    private static void RetargetHlg(BuildContext c, List<Draft> drafts)
    {
        var range = ResolveChromaRange(c);
        if (!(range.Span > 0)) return;
        var container = new GamutSetup(c).Solve;
        foreach (var d in drafts)
        {
            if (d.RelativeLuminance is null) continue;
            var signal = new LinearRgb((d.R - range.Min) / range.Span, (d.G - range.Min) / range.Span,
                (d.B - range.Min) / range.Span);
            var display = TransferFunctions.HlgDisplayRgbRelative(signal, c.MaxLuminance, 0);
            var xyz = container.ToXyz(display);
            d.RelativeLuminance = xyz.Y > 0 ? xyz.Y : 0;
            double sum = xyz.X + xyz.Y + xyz.Z;
            if (sum > 0 && !d.IsNeutral) d.Target = new Chromaticity(xyz.X / sum, xyz.Y / sum);
        }
    }

    // HDR10 and Dolby Vision codes stand for light, so a coloured patch asks for the luminance its codes
    // decode to: PQ in the container, or for Dolby Vision with relative mapping gamma 2.2 in the target
    // gamut. Some patches are authored with their strongest container channel at the reference
    // white, which is brighter than the gamut corner itself: a P3 red sent that way asks for 30.4
    // cd/m2, not 22.9. White and black keep their own targets.
    private static void RetargetHdr(BuildContext c, List<Draft> drafts)
    {
        var range = ResolveChromaRange(c);
        if (!(range.Span > 0) || !(c.PqWhiteReference > 0)) return;
        var container = new GamutSetup(c).Solve;
        foreach (var d in drafts)
        {
            if (d.RelativeLuminance is null || (d.IsNeutral && (d.R <= range.Min || d.R >= range.Max))) continue;
            double Light(double code)
            {
                double signal = Clamp01((code - range.Min) / range.Span);
                return c.DvRelative ? Math.Pow(signal, 2.2) : TransferFunctions.PqDecode(signal) / c.PqWhiteReference;
            }
            double r = Light(d.R), g = Light(d.G), b = Light(d.B);
            double y = container.ToXyz(new LinearRgb(r, g, b)).Y;
            if (c.DvRelative && c.Options.WrgbDisplay) y = WrgbRelativeLuminance(c, range, container, d, r, g, b, y);
            d.RelativeLuminance = Math.Max(0, y);
        }
    }

    // With relative mapping a WRGB OLED shows saturated colours dimmer than their light level: its filtered
    // primaries reach about 65% of what the white subpixel gives. The sweep runs at one fixed drive, so it
    // takes that in full; other patches move towards it with their saturation and drive.
    private static double WrgbRelativeLuminance(BuildContext c, ChromaRange range, RgbColorSpace gamut, Draft d, double r, double g, double b, double full)
    {
        double common = Math.Min(r, Math.Min(g, b));
        var m = gamut.RgbToXyz;
        double commonY = common * (m.M10 + m.M11 + m.M12);
        double chromaticY = m.M10 * (r - common) + m.M11 * (g - common) + m.M12 * (b - common);
        double most = Math.Max(r, Math.Max(g, b));
        if (c.Options.Type == SeriesType.Saturations)
        {
            bool cyan = most > 0 && g > r && b > r && Math.Abs(g - b) <= most * 0.002;
            return commonY + (0.65 + (cyan ? 0.2 * common / most : 0)) * chromaticY;
        }
        double hi = Clamp01((Math.Max(d.R, Math.Max(d.G, d.B)) - range.Min) / range.Span);
        double lo = Clamp01((Math.Min(d.R, Math.Min(d.G, d.B)) - range.Min) / range.Span);
        if (!(hi > 0)) return full;
        double drive = hi / ((2813.0 - 256) / 3504);
        double weight = Clamp01((hi - lo) / hi * drive * drive);
        return full + (commonY + 0.65 * chromaticY - full) * weight;
    }

    // HCFR encodes the constant-luminance patches with a fixed 2.22 power on the 219 steps of 8-bit video.
    // The display shows them on the target curve, so that light is their target.
    private static void RetargetConstantSdr(BuildContext c, List<Draft> drafts)
    {
        var range = ResolveChromaRange(c);
        if (!(range.Span > 0)) return;
        var gamut = new GamutSetup(c).Solve;
        foreach (var d in drafts)
        {
            if (d.RelativeLuminance is null || (d.IsNeutral && (d.R <= range.Min || d.R >= range.Max))) continue;
            double Light(double code) => c.SignalToLinear(Clamp01((code - range.Min) / range.Span));
            var xyz = gamut.ToXyz(new LinearRgb(Light(d.R), Light(d.G), Light(d.B)));
            if (!(xyz.Y > 0)) continue;
            d.RelativeLuminance = xyz.Y;
            if (!d.IsNeutral) d.Target = xyz.ToChromaticity();
        }
    }

    // When the display's own white or black is to be measured, those readings come first. A white or
    // black patch already in the series is moved to the front; otherwise a reference patch is added.
    private static void AddReferenceSteps(BuildContext c, List<Draft> drafts)
    {
        var o = c.Options;
        bool wantWhite = o.UseMeasuredWhite && !o.HasSavedWhiteReference;
        bool wantBlack = o.UseMeasuredBlack && !o.HasSavedBlackReference;
        if (!wantWhite && !wantBlack) return;
        var range = ResolveChromaRange(c);
        int whiteIndex = -1, blackIndex = -1;
        for (int i = 0; i < drafts.Count; i++)
        {
            var d = drafts[i];
            if (!d.IsNeutral) continue;
            string name = d.Name.ToLowerInvariant();
            if (whiteIndex < 0 && (d.R == range.Max || name is "white" or "100% white" or "white ref")) whiteIndex = i;
            if (blackIndex < 0 && (d.R == range.Min || name is "black" or "0% black" or "black ref")) blackIndex = i;
        }
        var lead = new List<Draft>();
        if (wantWhite)
        {
            if (whiteIndex >= 0)
            {
                var white = drafts[whiteIndex];
                drafts.RemoveAt(whiteIndex);
                white.IsWhite = true;
                lead.Add(white);
                if (blackIndex > whiteIndex) blackIndex--;
            }
            else
            {
                lead.Add(new Draft
                {
                    Name = "White Ref",
                    R = range.Max,
                    G = range.Max,
                    B = range.Max,
                    InputMax = range.InputMax,
                    Range = range.Range,
                    Kind = SeriesStepKind.Reference,
                    Stimulus = 100,
                    IsWhite = true,
                });
            }
        }
        if (wantBlack)
        {
            if (blackIndex >= 0)
            {
                var black = drafts[blackIndex];
                drafts.RemoveAt(blackIndex);
                black.IsBlack = true;
                lead.Add(black);
            }
            else
            {
                lead.Add(new Draft
                {
                    Name = "Black Ref",
                    R = range.Min,
                    G = range.Min,
                    B = range.Min,
                    InputMax = range.InputMax,
                    Range = range.Range,
                    Kind = SeriesStepKind.Reference,
                    Stimulus = 0,
                    IsBlack = true,
                });
            }
        }
        drafts.InsertRange(0, lead);
    }
}
