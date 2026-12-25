using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Analysis;

/// <summary>One measured grey level going into the analysis.</summary>
/// <param name="StimulusPercent">The step's place on the scale (its slot), which orders and labels it.</param>
/// <param name="Measured">The reading.</param>
/// <param name="SignalPercent">The level its target and gamma are judged at, when not the stimulus (see SeriesStep.SignalPercent).</param>
public readonly record struct GreyscaleInput(double StimulusPercent, CieXyz Measured, double? SignalPercent = null,
    double? AuthoredLuminance = null, Chromaticity? AuthoredChromaticity = null);

/// <summary>A chart position and its corresponding signal level, both in percent.</summary>
public readonly record struct GreyscaleLevel(double Stimulus, double Signal);

/// <summary>The target luminance and equivalent gamma at a chart position.</summary>
public readonly record struct GreyscaleCurvePoint(double Stimulus, double Luminance, double? Gamma);

/// <summary>The curve a greyscale is judged against.</summary>
public enum GreyscaleCurve
{
    /// <summary>SDR: black + (white - black) * stimulus ^ gamma, from the measured white and black.</summary>
    Power,

    /// <summary>HDR10: the absolute SMPTE ST 2084 (PQ) luminance of the stimulus.</summary>
    Pq,

    /// <summary>
    /// The chart target of the selected EOTF for the signal mode (BT.1886, power 2.2 or 2.4, sRGB,
    /// ST 2084 or HLG), the same curves the measurement charts of PGenerator+ use.
    /// </summary>
    Eotf,
}

/// <summary>What a greyscale is judged against.</summary>
public sealed record GreyscaleTarget
{
    public GreyscaleCurve Curve { get; init; } = GreyscaleCurve.Power;

    /// <summary>Gamma of the power curve.</summary>
    public double Gamma { get; init; } = 2.2;

    /// <summary>
    /// PQ only: peak luminance the content is mastered for. Levels above what the display
    /// reaches are rolled off with BT.2390 from this peak to the measured peak.
    /// </summary>
    public double MasteringPeakNits { get; init; } = 1000;

    /// <summary>PQ only: roll off to the measured peak (true) or follow PQ and clip at the peak (false).</summary>
    public bool RollOff { get; init; } = true;

    /// <summary>How the RGB balance is figured; Absolute L* by default.</summary>
    public RgbBalanceFormula BalanceFormula { get; init; } = RgbBalanceFormula.Absolute;

    /// <summary>PQ only: gain on the PQ targets from an HDR diffuse white override; 1 is off.</summary>
    public double PqScale { get; init; } = 1;

    public RgbColorSpace? Gamut { get; init; }
    public Chromaticity? WhitePoint { get; init; }

    /// <summary>EOTF curve only: the selected curve.</summary>
    public TargetGamma Eotf { get; init; } = TargetGamma.Bt1886;

    /// <summary>EOTF curve only: the signal mode the series was sent in.</summary>
    public SignalMode Mode { get; init; } = SignalMode.Sdr;

    /// <summary>
    /// Dolby Vision only: the map mode the readings were taken in. Absolute follows ST 2084;
    /// Relative, which calibration uses, follows gamma 2.2 to the measured white.
    /// </summary>
    public DvMapMode DvMap { get; init; } = DvMapMode.Relative;

    /// <summary>Target white in cd/m2; null follows the measured white (the peak for PQ).</summary>
    public double? WhiteNits { get; init; }

    /// <summary>Target black in cd/m2; null follows the measured black.</summary>
    public double? BlackNits { get; init; }

    /// <summary>The colour difference formula; ΔE ITP by default.</summary>
    public DeltaEFormula Formula { get; init; } = DeltaEFormula.Itp;

    /// <summary>How each reading is compared with its target; Absolute Y w/o gamma by default.</summary>
    public GreyReference Reference { get; init; } = GreyReference.AbsoluteWithoutGamma;

    /// <summary>
    /// Grey World weight (1 is off, 0.15 grey, 0.05 near black): scales the L*a*b* white down so
    /// near-black luminance errors fall in the linear part of L* and become visible.
    /// </summary>
    public double GrayWorld { get; init; } = 1;

    /// <summary>True when the target curve is absolute PQ.</summary>
    public bool IsPq => Curve == GreyscaleCurve.Pq || (Curve == GreyscaleCurve.Eotf && Eotf == TargetGamma.St2084 && Mode != SignalMode.Sdr && Mode != SignalMode.Hlg);

    /// <summary>
    /// The chart target of an EOTF for a signal mode, as the measurement charts of PGenerator+ draw it.
    /// </summary>
    public static GreyscaleTarget ForEotf(SignalMode mode, TargetGamma eotf, RgbColorSpace? gamut = null, Chromaticity? whitePoint = null,
        double? whiteNits = null, double? blackNits = null, bool rollOff = true, double masteringPeakNits = 1000) => new()
    {
        Curve = GreyscaleCurve.Eotf,
        Mode = mode,
        Eotf = eotf,
        Gamut = gamut,
        WhitePoint = whitePoint,
        WhiteNits = whiteNits,
        BlackNits = blackNits,
        RollOff = rollOff,
        MasteringPeakNits = masteringPeakNits,
        Gamma = eotf switch { TargetGamma.Gamma22 => 2.2, TargetGamma.Gamma24 or TargetGamma.Bt1886 => 2.4, _ => 2.2 },
    };

    public static GreyscaleTarget PowerLaw(double gamma) => new() { Curve = GreyscaleCurve.Power, Gamma = gamma };

    public static GreyscaleTarget Hdr10(double masteringPeakNits = 1000, bool rollOff = true) => new()
    {
        Curve = GreyscaleCurve.Pq,
        MasteringPeakNits = masteringPeakNits,
        RollOff = rollOff,
        Gamut = RgbColorSpace.Bt2020,
    };
}

/// <summary>What the analysis says about one grey level.</summary>
public sealed record GreyscalePoint
{
    public double StimulusPercent { get; init; }
    public CieXyz Measured { get; init; }

    /// <summary>Luminance the level should have, in cd/m2.</summary>
    public double TargetLuminance { get; init; }

    /// <summary>Measured luminance against the target, in percent; null when the target is zero.</summary>
    public double? LuminanceErrorPercent { get; init; }

    /// <summary>Gamma of this level: ln(Y/Yw)/ln(V) against the measured white (the power curve takes the light above black); null at 0 and 100 percent.</summary>
    public double? Gamma { get; init; }

    /// <summary>The target's gamma at this level, the same log-ratio exponent of the target curve; null at 0 and 100 percent.</summary>
    public double? TargetGamma { get; init; }

    /// <summary>HDR: at or above the panel clip onset (and below 100 %); the gamma here is left out of the average.</summary>
    public bool AtClip { get; init; }

    /// <summary>Linear red, green and blue in percent of a neutral grey of the same luminance; null without light.</summary>
    public double? Red { get; init; }
    public double? Green { get; init; }
    public double? Blue { get; init; }

    /// <summary>Correlated colour temperature in kelvin; null when it has no meaning for the reading.</summary>
    public double? Cct { get; init; }

    /// <summary>
    /// Colour error against the target with the formula and greyscale reference of the target;
    /// the luminance error counts only with Absolute Y w/gamma.
    /// </summary>
    public double? DeltaE { get; init; }

    /// <summary>
    /// With Absolute Y w/gamma: the same error with the target moved to the measured luminance,
    /// the part that is colour alone. Null with the other references, whose error has no luminance.
    /// </summary>
    public double? DeltaEChroma { get; init; }

    /// <summary>ΔE 2000 against the same target, for reference when another formula is selected; null at 0 %.</summary>
    public double? DeltaE2000 { get; init; }

    /// <summary>What the meter-noise band of the RGB balance is figured from; null without a balance.</summary>
    public BalanceNoiseBasis? BalanceNoise { get; init; }
}

/// <summary>
/// The inputs that turn a meter's luminance noise into the plotted units of the RGB balance.
/// </summary>
/// <param name="Percent">True for the Chromaticity view (plain percentages); false for the L* views.</param>
/// <param name="Y">Measured luminance in cd/m².</param>
/// <param name="WhiteY">Luminance of the white the channels are divided by.</param>
/// <param name="LinR">L* views: the reading's linear red relative to that white.</param>
/// <param name="Gain">The shadow gain the plotted deviation got (1 when none).</param>
public sealed record BalanceNoiseBasis(bool Percent, double Y, double WhiteY, double LinR, double LinG, double LinB, double Gain);

/// <summary>The whole greyscale: every level and the summary figures.</summary>
public sealed record GreyscaleReport
{
    public IReadOnlyList<GreyscalePoint> Points { get; init; } = [];
    /// <summary>Target samples requested for the chart, independent of the measured points.</summary>
    public IReadOnlyList<GreyscaleCurvePoint> TargetCurve { get; init; } = [];

    /// <summary>Luminance of the target curve at 100% signal.</summary>
    public double TargetWhiteLuminance { get; init; }
    public double WhiteLuminance { get; init; }
    public double BlackLuminance { get; init; }

    /// <summary>White over black; null when black measured zero.</summary>
    public double? Contrast { get; init; }

    public double? AverageGamma { get; init; }
    public double? MinDeltaE { get; init; }
    public double? AverageDeltaE { get; init; }
    public double? MaxDeltaE { get; init; }

    public GreyscaleTarget Target { get; init; } = new();

    /// <summary>
    /// HDR views: the lowest step below 100 % that reads within 2 % of the measured white, where the
    /// panel has reached its peak. Steps from there up to 100 % have no meaningful gamma and are
    /// left out of the average. Null when there is no clip or in SDR.
    /// </summary>
    public double? ClipOnsetPercent { get; init; }

    /// <summary>The measured white every balance is figured against.</summary>
    public CieXyz WhiteReference { get; init; }

    /// <summary>The target white in cd/m² the chroma-only balance divides the target by.</summary>
    public double BalanceTargetWhite { get; init; }

    /// <summary>Gamma of the target; kept for the power curve.</summary>
    public double TargetGamma => Target.Gamma;

    /// <summary>Name of the colour error metric used.</summary>
    public string DeltaEName => DeltaEFormulas.Name(Target.Formula);

    /// <summary>The chart label: formula, reference and Grey World, for example "ΔE ITP (Absolute Y w/o gamma · GW 0.15)".</summary>
    public string DeltaELabel => $"{DeltaEName} ({DeltaEFormulas.Name(Target.Reference)}"
        + (Target.GrayWorld is > 0 and < 1 ? $" · GW {Target.GrayWorld.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : "") + ")";
}

/// <summary>Analyses a measured greyscale against an SDR power curve or the HDR10 PQ curve.</summary>
public static class GreyscaleAnalysis
{
    /// <summary>Expand only when a channel crosses the current balance scale.</summary>
    public static double BalanceHalfRange(double deviation)
    {
        if (!double.IsFinite(deviation) || deviation <= 5) return 5;
        var step = deviation <= 30 ? 5 : deviation <= 100 ? 10 : 25;
        return Math.Ceiling(deviation / step - 1e-9) * step;
    }

    /// <summary>A step below 100 % reading at least this share of the measured white is at the panel clip.</summary>
    public const double ClipFraction = 0.98;

    /// <summary>SDR against a power curve, at the chromaticity of the target white point.</summary>
    public static GreyscaleReport Analyze(
        IEnumerable<GreyscaleInput> readings,
        double targetGamma = 2.2,
        RgbColorSpace? gamut = null,
        Chromaticity? whitePoint = null) =>
        Analyze(readings, new GreyscaleTarget { Curve = GreyscaleCurve.Power, Gamma = targetGamma, Gamut = gamut, WhitePoint = whitePoint });

    public static GreyscaleReport Analyze(IEnumerable<GreyscaleInput> readings, GreyscaleTarget target,
        IReadOnlyList<GreyscaleLevel>? chartLevels = null)
    {
        ArgumentNullException.ThrowIfNull(readings);
        ArgumentNullException.ThrowIfNull(target);
        var gamut = target.Gamut ?? RgbColorSpace.Bt709;
        var white = target.WhitePoint ?? gamut.White;
        var pq = target.IsPq;
        var ordered = readings.OrderBy(r => r.StimulusPercent).ToList();
        if (ordered.Count == 0 && chartLevels is null) return new GreyscaleReport { Target = target };

        var whiteStepIndex = chartLevels is null ? -1
            : ordered.FindLastIndex(r => Math.Abs(r.StimulusPercent - 100) < 1e-6);
        var whiteXyz = whiteStepIndex >= 0 ? ordered[whiteStepIndex].Measured : ordered.LastOrDefault().Measured;
        var whiteY = whiteXyz.Y;
        var first = ordered.FirstOrDefault();
        var blackY = first.StimulusPercent <= 0 ? Math.Max(0, first.Measured.Y) : 0;
        CalibrationTargetContext? eotf = null;
        if (target.Curve == GreyscaleCurve.Eotf)
        {
            eotf = CalibrationTargetContext.Create(new CalibrationTargetRequest
            {
                Caller = TargetCaller.Chart,
                Mode = target.Mode,
                Gamma = target.Eotf,
                TargetGamut = target.Gamut?.Key ?? "auto",
                PqScale = target.PqScale,
                DvMapMode = target.Mode == SignalMode.DolbyVision ? target.DvMap : null,
            }) ?? throw new ArgumentException("The target curve does not fit the signal mode.", nameof(target));
        }
        // In PQ the brightest reading is the display's peak, which the roll-off aims at.
        var peakY = ordered.Select(r => r.Measured.Y).DefaultIfEmpty().Max();
        var measuredTargetWhite = pq ? peakY : whiteY;
        // Use the signal's reference white until the meter reads the white endpoint.
        bool hasWhite = whiteStepIndex >= 0 && whiteY > 0;
        if (chartLevels is not null && !hasWhite)
            measuredTargetWhite = eotf?.SignalPeakNits ?? (pq ? 1000 : 100);
        var targetWhite = target.WhiteNits is > 0 ? target.WhiteNits.Value : measuredTargetWhite;
        var targetBlack = target.BlackNits is >= 0 ? target.BlackNits.Value : blackY;
        // L*a*b* is taken against the measured white, scaled by the Grey World weight.
        var gw = target.GrayWorld is > 0 and <= 1 ? target.GrayWorld : 1;
        var labWhite = whiteXyz.Y > 0 ? new CieXyz(whiteXyz.X * gw, whiteXyz.Y * gw, whiteXyz.Z * gw) : white.ToXyz(Math.Max(1, targetWhite) * gw);
        // The reference ΔE 2000 normalizes to the target white point at the same white luminance.
        var referenceLabWhite = white.ToXyz(labWhite.Y);

        double TargetAt(double level) => eotf is not null
            ? eotf.ChartTargetLuminance(level, targetWhite, targetBlack, pq && target.RollOff ? target.MasteringPeakNits : null) ?? 0
            : pq ? PqTarget(level, target, targetWhite)
            : chartLevels is null ? blackY + (whiteY - blackY) * Math.Pow(level, target.Gamma)
            : targetBlack + (targetWhite - targetBlack) * Math.Pow(level, target.Gamma);
        // HDR views (PQ, HLG, Dolby Vision) can roll off into the panel's peak; the gamma there is no gamma.
        var hdrView = pq || (target.Curve == GreyscaleCurve.Eotf && target.Mode != SignalMode.Sdr);
        double? clipOnset = null;
        if (hdrView && whiteY > 0)
        {
            foreach (var r in ordered)
                if (r.StimulusPercent is > 0 and < 100 && r.Measured.Y >= ClipFraction * whiteY)
                    clipOnset = clipOnset is { } c ? Math.Min(c, r.StimulusPercent) : r.StimulusPercent;
        }
        var targetTop = TargetAt(1);
        // The SDR target-gamma line is the exponent of the target curve drawn to the measured white,
        // the same reference as the measured gamma; a manual Target White moves only the luminance targets.
        bool gammaOnMeasured = !hdrView && eotf is not null && whiteY > 0
            && (chartLevels is null || hasWhite) && Math.Abs(targetWhite - whiteY) > 1e-9;
        double GammaTargetAt(double level) => gammaOnMeasured ? eotf!.ChartTargetLuminance(level, whiteY, targetBlack, null) ?? 0 : TargetAt(level);
        var gammaTop = gammaOnMeasured ? GammaTargetAt(1) : targetTop;
        double? TargetGammaAt(double level)
        {
            if (level is <= 0 or >= 1) return null;
            if (target.Curve == GreyscaleCurve.Power || (chartLevels is null && !hdrView && targetBlack <= 0.001))
                return target.Gamma;
            var gammaY = GammaTargetAt(level);
            var gamma = gammaY > 0 && gammaTop > 0 ? Math.Log(gammaY / gammaTop) / Math.Log(level) : double.NaN;
            return double.IsFinite(gamma) ? gamma : null;
        }

        var points = new List<GreyscalePoint>(ordered.Count);
        foreach (var reading in ordered)
        {
            var level = Math.Clamp((reading.SignalPercent ?? reading.StimulusPercent) / 100.0, 0, 1);
            var targetY = reading.AuthoredLuminance ?? TargetAt(level);
            var patchWhite = reading.AuthoredChromaticity ?? white;
            var measured = reading.Measured;
            var lit = measured.Y > 0 && measured.X + measured.Y + measured.Z > 0;

            double? gamma = null;
            if (level is > 0 and < 1 && whiteY > 0)
            {
                if (target.Curve == GreyscaleCurve.Power)
                {
                    // The plain power curve: gamma of the light above black.
                    var relative = whiteY > blackY ? (measured.Y - blackY) / (whiteY - blackY) : 0;
                    if (relative > 0) gamma = Math.Log(relative) / Math.Log(level);
                }
                else
                {
                    // The log-ratio exponent ln(Y/Yw)/ln(V) against the measured white, in SDR and HDR.
                    if (measured.Y > 0) gamma = Math.Log(measured.Y / whiteY) / Math.Log(level);
                }
                if (gamma is { } g && !double.IsFinite(g)) gamma = null;
            }
            var atClip = clipOnset is { } onset && reading.StimulusPercent >= onset && reading.StimulusPercent < 100;

            double? red = null, green = null, blue = null, cct = null, deltaE = GreyDeltaE(measured, targetY, patchWhite, labWhite, target);
            BalanceNoiseBasis? basis = null;
            if (lit && whiteY > 0)
            {
                if (BalanceAt(measured, reading.StimulusPercent, targetY, whiteXyz, targetWhite, target, gamut, white) is { } bal)
                    (red, green, blue, basis) = (bal.R, bal.G, bal.B, bal.Basis);
                if (ColorTemperature.McCamy(measured.ToChromaticity()) is { } kelvin && kelvin is > 1000 and < 25000) cct = kelvin;
            }

            // When a patch produces no light, any difference from a lit target is luminance error.
            double? chromaError = null;
            if (target.Reference == GreyReference.AbsoluteWithGamma)
                chromaError = measured.Y <= 0 ? 0
                    : GreyDeltaE(measured, targetY, patchWhite, labWhite, target with { Reference = GreyReference.AbsoluteWithoutGamma });

            points.Add(new GreyscalePoint
            {
                StimulusPercent = reading.StimulusPercent,
                Measured = measured,
                TargetLuminance = targetY,
                LuminanceErrorPercent = targetY > 0 ? (measured.Y - targetY) / targetY * 100 : null,
                Gamma = gamma,
                TargetGamma = whiteY > 0 || chartLevels is not null ? TargetGammaAt(level) : null,
                AtClip = atClip,
                Red = red,
                Green = green,
                Blue = blue,
                Cct = cct,
                BalanceNoise = basis,
                DeltaE = deltaE,
                DeltaE2000 = target.Formula == DeltaEFormula.De2000 ? deltaE : GreyDeltaE(measured, targetY, white, referenceLabWhite, target with { Formula = DeltaEFormula.De2000 }),
                DeltaEChroma = chromaError,
            });
        }

        var gammas = points.Where(p => p.Gamma is not null && !p.AtClip).Select(p => p.Gamma!.Value).ToList();
        var errors = points.Where(p => p.DeltaE is not null && p.StimulusPercent > 0).Select(p => p.DeltaE!.Value).ToList();
        return new GreyscaleReport
        {
            Points = points,
            TargetCurve = chartLevels?.Select(p =>
            {
                var level = Math.Clamp(p.Signal / 100, 0, 1);
                return new GreyscaleCurvePoint(p.Stimulus, TargetAt(level), TargetGammaAt(level));
            }).ToList() ?? [],
            TargetWhiteLuminance = targetTop,
            WhiteLuminance = whiteY,
            BlackLuminance = blackY,
            Contrast = blackY > 0 ? whiteY / blackY : null,
            AverageGamma = gammas.Count > 0 ? gammas.Average() : null,
            MinDeltaE = errors.Count > 0 ? errors.Min() : null,
            AverageDeltaE = errors.Count > 0 ? errors.Average() : null,
            MaxDeltaE = errors.Count > 0 ? errors.Max() : null,
            Target = target,
            WhiteReference = whiteXyz,
            ClipOnsetPercent = clipOnset,
            BalanceTargetWhite = targetWhite,
        };
    }

    /// <summary>
    /// The RGB balance of one reading in the view of the target, with the inputs the meter-noise
    /// conversion needs; null without light or white.
    /// </summary>
    private static (double R, double G, double B, BalanceNoiseBasis Basis)? BalanceAt(CieXyz measured, double stimulus, double targetY,
        CieXyz whiteXyz, double targetWhite, GreyscaleTarget target, RgbColorSpace gamut, Chromaticity white)
    {
        if (!(measured.Y > 0) || !(whiteXyz.Y > 0) || measured.X + measured.Y + measured.Z <= 0) return null;
        var reference = target.Reference == GreyReference.AbsoluteWithGamma ? BalanceReference.TargetCurve : BalanceReference.ChromaOnly;
        if (target.BalanceFormula != RgbBalanceFormula.Chromaticity)
        {
            var gain = target.BalanceFormula == RgbBalanceFormula.Perceptual ? RgbBalance.ShadowGain(stimulus) : 1;
            var lstar = RgbBalance.Lstar(measured, whiteXyz, targetY, targetWhite, reference, gamut, white, gain);
            if (!lstar.HasChroma) return null;
            var lin = gamut.FromXyz(new CieXyz(measured.X / whiteXyz.Y, measured.Y / whiteXyz.Y, measured.Z / whiteXyz.Y));
            return (lstar.R, lstar.G, lstar.B, new BalanceNoiseBasis(false, measured.Y, whiteXyz.Y, lin.R, lin.G, lin.B, gain));
        }
        var balance = RgbBalance.UnitLuminance(measured, whiteXyz, targetY, reference, gamut);
        if (!balance.HasChroma) return null;
        // The balance is against a neutral grey at the target white point.
        var neutral = gamut.FromXyz(white.ToUnitXyz());
        return (balance.R / neutral.R, balance.G / neutral.G, balance.B / neutral.B,
            new BalanceNoiseBasis(true, measured.Y, whiteXyz.Y, 0, 0, 0, 1));
    }

    /// <summary>
    /// Another reading of one level, judged against the same white, targets and view as the
    /// report: the R, G and B balance it would plot. Null when the level is not in the report
    /// or the reading has no light. Used to turn repeat reads into a spread in plotted units.
    /// </summary>
    public static (double R, double G, double B)? SampleBalance(GreyscaleReport report, double stimulusPercent, CieXyz sample)
    {
        ArgumentNullException.ThrowIfNull(report);
        var point = report.Points.FirstOrDefault(p => Math.Abs(p.StimulusPercent - stimulusPercent) < 1e-6);
        if (point is null) return null;
        var target = report.Target;
        var gamut = target.Gamut ?? RgbColorSpace.Bt709;
        var white = target.WhitePoint ?? gamut.White;
        return BalanceAt(sample, stimulusPercent, point.TargetLuminance, report.WhiteReference, report.BalanceTargetWhite, target, gamut, white)
            is { } b ? (b.R, b.G, b.B) : null;
    }

    /// <summary>
    /// The greyscale colour error of one reading. The target is the target white at the
    /// target luminance; without gamma it is moved to the measured luminance, and Relative Y
    /// also moves the L*a*b* white to it. Black measured against a black target is no error.
    /// </summary>
    public static double GreyDeltaE(CieXyz measured, double targetY, Chromaticity white, CieXyz labWhite, GreyscaleTarget target)
    {
        var measuredY = Math.Max(0, measured.Y);
        if (!(measuredY > 0) && !(targetY > 0)) return 0;
        if (!(measuredY > 0)) measured = new CieXyz(0, 0, 0);
        var targetXyz = white.ToXyz(Math.Max(0, targetY));
        if (target.Reference != GreyReference.AbsoluteWithGamma && measuredY > 0) targetXyz = white.ToXyz(measuredY);
        if (target.Reference == GreyReference.RelativeY)
        {
            var stepY = Math.Max(measuredY, targetXyz.Y);
            if (stepY > 0 && labWhite.Y > 0)
            {
                var scale = stepY / labWhite.Y;
                labWhite = new CieXyz(labWhite.X * scale, stepY, labWhite.Z * scale);
            }
        }
        return DeltaEFormulas.Compute(target.Formula, measured, targetXyz, labWhite, white);
    }

    /// <summary>PQ luminance of a signal level, rolled off or clipped at the display peak.</summary>
    public static double PqTarget(double signal, GreyscaleTarget target, double displayPeakNits)
    {
        var nits = TransferFunctions.PqDecode(Math.Clamp(signal, 0, 1)) * (target.PqScale is > 0 ? target.PqScale : 1);
        if (!(displayPeakNits > 0)) return nits;
        return target.RollOff
            ? TransferFunctions.Bt2390ToneMap(nits, target.MasteringPeakNits, displayPeakNits)
            : Math.Min(nits, displayPeakNits);
    }
}
