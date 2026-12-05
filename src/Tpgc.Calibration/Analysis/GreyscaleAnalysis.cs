using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Analysis;

/// <summary>One measured grey level going into the analysis.</summary>
public readonly record struct GreyscaleInput(double StimulusPercent, CieXyz Measured);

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

    public RgbColorSpace? Gamut { get; init; }
    public Chromaticity? WhitePoint { get; init; }

    /// <summary>EOTF curve only: the selected curve.</summary>
    public TargetGamma Eotf { get; init; } = TargetGamma.Bt1886;

    /// <summary>EOTF curve only: the signal mode the series was sent in.</summary>
    public SignalMode Mode { get; init; } = SignalMode.Sdr;

    /// <summary>Target white in cd/m2; null follows the measured white (the peak for PQ).</summary>
    public double? WhiteNits { get; init; }

    /// <summary>Target black in cd/m2; null follows the measured black.</summary>
    public double? BlackNits { get; init; }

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

    /// <summary>Power curve only: gamma of this level against measured white and black; null at 0 and 100 percent.</summary>
    public double? Gamma { get; init; }

    /// <summary>Linear red, green and blue in percent of a neutral grey of the same luminance; null without light.</summary>
    public double? Red { get; init; }
    public double? Green { get; init; }
    public double? Blue { get; init; }

    /// <summary>Correlated colour temperature in kelvin; null when it has no meaning for the reading.</summary>
    public double? Cct { get; init; }

    /// <summary>
    /// Colour error against the target, luminance included: CIEDE2000 relative to the
    /// measured white for the power curve, ΔE ITP on absolute luminance for PQ.
    /// </summary>
    public double? DeltaE { get; init; }
}

/// <summary>The whole greyscale: every level and the summary figures.</summary>
public sealed record GreyscaleReport
{
    public IReadOnlyList<GreyscalePoint> Points { get; init; } = [];
    public double WhiteLuminance { get; init; }
    public double BlackLuminance { get; init; }

    /// <summary>White over black; null when black measured zero.</summary>
    public double? Contrast { get; init; }

    public double? AverageGamma { get; init; }
    public double? AverageDeltaE { get; init; }
    public double? MaxDeltaE { get; init; }

    public GreyscaleTarget Target { get; init; } = new();

    /// <summary>Gamma of the target; kept for the power curve.</summary>
    public double TargetGamma => Target.Gamma;

    /// <summary>Name of the colour error metric used.</summary>
    public string DeltaEName => Target.IsPq ? "ΔE ITP" : "ΔE 2000";
}

/// <summary>Analyses a measured greyscale against an SDR power curve or the HDR10 PQ curve.</summary>
public static class GreyscaleAnalysis
{
    /// <summary>SDR against a power curve, at the chromaticity of the target white point.</summary>
    public static GreyscaleReport Analyze(
        IEnumerable<GreyscaleInput> readings,
        double targetGamma = 2.2,
        RgbColorSpace? gamut = null,
        Chromaticity? whitePoint = null) =>
        Analyze(readings, new GreyscaleTarget { Curve = GreyscaleCurve.Power, Gamma = targetGamma, Gamut = gamut, WhitePoint = whitePoint });

    public static GreyscaleReport Analyze(IEnumerable<GreyscaleInput> readings, GreyscaleTarget target)
    {
        ArgumentNullException.ThrowIfNull(readings);
        ArgumentNullException.ThrowIfNull(target);
        var gamut = target.Gamut ?? RgbColorSpace.Bt709;
        var white = target.WhitePoint ?? gamut.White;
        var pq = target.IsPq;
        var ordered = readings.OrderBy(r => r.StimulusPercent).ToList();
        if (ordered.Count == 0) return new GreyscaleReport { Target = target };

        var whiteXyz = ordered[^1].Measured;
        var whiteY = whiteXyz.Y;
        var blackY = ordered[0].StimulusPercent <= 0 ? Math.Max(0, ordered[0].Measured.Y) : 0;
        CalibrationTargetContext? eotf = null;
        if (target.Curve == GreyscaleCurve.Eotf)
        {
            eotf = CalibrationTargetContext.Create(new CalibrationTargetRequest
            {
                Caller = TargetCaller.Chart,
                Mode = target.Mode,
                Gamma = target.Eotf,
                TargetGamut = target.Gamut?.Key ?? "auto",
            }) ?? throw new ArgumentException("The target curve does not fit the signal mode.", nameof(target));
        }
        // In PQ the brightest reading is the display's peak, which the roll-off aims at.
        var peakY = ordered.Max(r => r.Measured.Y);
        var targetWhite = target.WhiteNits is > 0 ? target.WhiteNits.Value : pq ? peakY : whiteY;
        var targetBlack = target.BlackNits is >= 0 ? target.BlackNits.Value : blackY;
        // CIEDE2000 is judged against the target white at the measured peak luminance.
        var referenceWhite = white.ToXyz(whiteY);

        var points = new List<GreyscalePoint>(ordered.Count);
        foreach (var reading in ordered)
        {
            var level = Math.Clamp(reading.StimulusPercent / 100.0, 0, 1);
            var targetY = eotf is not null
                ? eotf.ChartTargetLuminance(level, targetWhite, targetBlack, pq && target.RollOff ? target.MasteringPeakNits : null) ?? 0
                : pq ? PqTarget(level, target, targetWhite) : blackY + (whiteY - blackY) * Math.Pow(level, target.Gamma);
            var measured = reading.Measured;
            var lit = measured.Y > 0 && measured.X + measured.Y + measured.Z > 0;

            double? gamma = null;
            if (!pq && level is > 0 and < 1 && whiteY > blackY)
            {
                var relative = (measured.Y - blackY) / (whiteY - blackY);
                if (relative > 0) gamma = Math.Log(relative) / Math.Log(level);
            }

            double? red = null, green = null, blue = null, cct = null, deltaE = null;
            if (lit && whiteY > 0)
            {
                var balance = RgbBalance.UnitLuminance(measured, whiteXyz, null, BalanceReference.ChromaOnly, gamut);
                if (balance.HasChroma)
                {
                    // The balance is against a neutral grey at the target white point.
                    var neutral = gamut.FromXyz(white.ToUnitXyz());
                    red = balance.R / neutral.R;
                    green = balance.G / neutral.G;
                    blue = balance.B / neutral.B;
                }
                if (ColorTemperature.McCamy(measured.ToChromaticity()) is { } kelvin && kelvin is > 1000 and < 25000) cct = kelvin;
                deltaE = pq
                    ? ColorDifference.DeltaEItp(measured, white.ToXyz(targetY))
                    : ColorDifference.DeltaE2000(measured, white.ToXyz(targetY), referenceWhite);
            }

            points.Add(new GreyscalePoint
            {
                StimulusPercent = reading.StimulusPercent,
                Measured = measured,
                TargetLuminance = targetY,
                LuminanceErrorPercent = targetY > 0 ? (measured.Y - targetY) / targetY * 100 : null,
                Gamma = gamma,
                Red = red,
                Green = green,
                Blue = blue,
                Cct = cct,
                DeltaE = deltaE,
            });
        }

        var gammas = points.Where(p => p.Gamma is not null).Select(p => p.Gamma!.Value).ToList();
        var errors = points.Where(p => p.DeltaE is not null && p.StimulusPercent > 0).Select(p => p.DeltaE!.Value).ToList();
        return new GreyscaleReport
        {
            Points = points,
            WhiteLuminance = whiteY,
            BlackLuminance = blackY,
            Contrast = blackY > 0 ? whiteY / blackY : null,
            AverageGamma = gammas.Count > 0 ? gammas.Average() : null,
            AverageDeltaE = errors.Count > 0 ? errors.Average() : null,
            MaxDeltaE = errors.Count > 0 ? errors.Max() : null,
            Target = target,
        };
    }

    /// <summary>PQ luminance of a signal level, rolled off or clipped at the display peak.</summary>
    public static double PqTarget(double signal, GreyscaleTarget target, double displayPeakNits)
    {
        var nits = TransferFunctions.PqDecode(Math.Clamp(signal, 0, 1));
        if (!(displayPeakNits > 0)) return nits;
        return target.RollOff
            ? TransferFunctions.Bt2390ToneMap(nits, target.MasteringPeakNits, displayPeakNits)
            : Math.Min(nits, displayPeakNits);
    }
}
