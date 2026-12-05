using Tpgc.Core.Patterns;
namespace Tpgc.Core.Color;

/// <summary>Which part of the application asks for a target; each has its own curve conventions.</summary>
public enum TargetCaller
{
    /// <summary>Greyscale (1D) automatic calibration.</summary>
    Autocal1D,

    /// <summary>3D LUT automatic calibration.</summary>
    Autocal3D,

    /// <summary>The measurement charts.</summary>
    Chart,
}

/// <summary>The target curve the user selects.</summary>
public enum TargetGamma
{
    /// <summary>BT.1886.</summary>
    Bt1886,

    /// <summary>Power 2.2.</summary>
    Gamma22,

    /// <summary>Power 2.4.</summary>
    Gamma24,

    /// <summary>sRGB.</summary>
    Srgb,

    /// <summary>SMPTE ST 2084 (PQ).</summary>
    St2084,

    /// <summary>Hybrid Log-Gamma.</summary>
    Hlg,
}

/// <summary>The curve actually evaluated for a context.</summary>
public enum TransferPolicy
{
    /// <summary>sRGB.</summary>
    Srgb,

    /// <summary>Power 2.2.</summary>
    Power22,

    /// <summary>Power 2.4.</summary>
    Power24,

    /// <summary>BT.1886 in its chart form, absolute luminance.</summary>
    Bt1886ChartAb,

    /// <summary>BT.1886 in its greyscale calibration form, absolute luminance.</summary>
    Bt1886OneDAb,

    /// <summary>BT.1886 with black removed, relative, for 3D LUT calibration.</summary>
    Bt1886ThreeDRootBlendRelative,

    /// <summary>PQ in absolute cd/m2.</summary>
    PqAbsolute,

    /// <summary>PQ as a fraction of 10000 cd/m2.</summary>
    PqNormalized,

    /// <summary>HLG reference display.</summary>
    HlgDisplay,

    /// <summary>Dolby Vision tunnel calibrated as power 2.2 although the label says ST 2084.</summary>
    DvGamma22Tunnel,
}

/// <summary>How a target is scaled.</summary>
public enum NormalizationPolicy
{
    /// <summary>Relative, with display black removed.</summary>
    RelativeBlackRemoved,

    /// <summary>Absolute cd/m2.</summary>
    AbsoluteNits,

    /// <summary>Relative curve scaled by the white luminance.</summary>
    WhiteScaled,

    /// <summary>Absolute cd/m2, limited to the white luminance.</summary>
    AbsoluteNitsCappedAtWhite,
}

/// <summary>How a Dolby Vision signal maps to the target curve.</summary>
public enum DvTunnelPolicy
{
    /// <summary>Not applicable.</summary>
    None,

    /// <summary>Power 2.2 when the target label is ST 2084.</summary>
    Gamma22WhenTargetLabelSt2084,

    /// <summary>Absolute mapping: ST 2084.</summary>
    St2084AbsoluteMap,

    /// <summary>Relative mapping: power 2.2.</summary>
    Gamma22RelativeMap,
}

/// <summary>Dolby Vision mapping mode.</summary>
public enum DvMapMode
{
    /// <summary>Not Dolby Vision.</summary>
    None,

    /// <summary>Absolute (PQ).</summary>
    Absolute,

    /// <summary>Relative (power 2.2).</summary>
    Relative,
}

/// <summary>Inputs for <see cref="CalibrationTargetContext.Create"/>. Chart-only values are ignored by the other callers.</summary>
public sealed record CalibrationTargetRequest
{
    /// <summary>Who asks.</summary>
    public required TargetCaller Caller { get; init; }

    /// <summary>Signal mode.</summary>
    public SignalMode Mode { get; init; } = SignalMode.Sdr;

    /// <summary>Selected target curve.</summary>
    public TargetGamma Gamma { get; init; } = TargetGamma.Bt1886;

    /// <summary>Stimulus percentage that represents peak in SDR (1 to 1000000).</summary>
    public double SdrSignalPeak { get; init; } = 100;

    /// <summary>Chart: nominal signal peak in cd/m2 (0 to 10000). Defaults to 100 for SDR, 1000 otherwise.</summary>
    public double? SignalPeakNits { get; init; }

    /// <summary>Chart: target white in cd/m2.</summary>
    public double WhiteNits { get; init; }

    /// <summary>Chart: target black in cd/m2.</summary>
    public double BlackNits { get; init; }

    /// <summary>Chart: Dolby Vision mapping; defaults to Relative in Dolby Vision mode.</summary>
    public DvMapMode? DvMapMode { get; init; }

    /// <summary>Chart: Dolby Vision interface; defaults to Standard in Dolby Vision mode.</summary>
    public DvInterface? DvInterface { get; init; }

    /// <summary>Chart: target gamut key, or "auto".</summary>
    public string TargetGamut { get; init; } = "auto";

    /// <summary>
    /// PQ only: gain on every decoded PQ target before roll-off, the HDR diffuse white over the
    /// diffuse white the codes are authored at. 1 leaves the targets as encoded.
    /// </summary>
    public double PqScale { get; init; } = 1;
}

/// <summary>
/// A resolved description of which target curve applies and how it is scaled, for one caller,
/// signal mode and selected curve.
/// </summary>
public sealed class CalibrationTargetContext
{
    private CalibrationTargetContext() { }

    /// <summary>Who asked.</summary>
    public TargetCaller Caller { get; private init; }

    /// <summary>Signal mode.</summary>
    public SignalMode Mode { get; private init; }

    /// <summary>Selected target curve.</summary>
    public TargetGamma Gamma { get; private init; }

    /// <summary>Stimulus percentage that represents peak in SDR.</summary>
    public double SdrSignalPeak { get; private init; }

    /// <summary>Curve evaluated.</summary>
    public TransferPolicy Transfer { get; private init; }

    /// <summary>Scaling of the result.</summary>
    public NormalizationPolicy Normalization { get; private init; }

    /// <summary>Dolby Vision mapping rule.</summary>
    public DvTunnelPolicy DvTunnel { get; private init; }

    /// <summary>Chart: 2.2, 2.4 or 0 when the curve is not a power law.</summary>
    public double GammaExponent { get; private init; }

    /// <summary>Chart: target white in cd/m2.</summary>
    public double WhiteNits { get; private init; }

    /// <summary>Chart: target black in cd/m2.</summary>
    public double BlackNits { get; private init; }

    /// <summary>Chart: nominal signal peak in cd/m2.</summary>
    public double SignalPeakNits { get; private init; }

    /// <summary>Chart: Dolby Vision mapping.</summary>
    public DvMapMode DvMapMode { get; private init; }

    /// <summary>Chart: Dolby Vision interface.</summary>
    public DvInterface DvInterface { get; private init; }

    /// <summary>Chart: target gamut key, lower case.</summary>
    public string TargetGamut { get; private init; } = "auto";

    /// <summary>PQ only: gain on the decoded PQ targets (see <see cref="CalibrationTargetRequest.PqScale"/>).</summary>
    public double PqScale { get; private init; } = 1;

    /// <summary>Resolves a context. Returns null when a value is out of bounds or the combination is not allowed.</summary>
    public static CalibrationTargetContext? Create(CalibrationTargetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var caller = request.Caller;
        var mode = request.Mode;
        var gamma = request.Gamma;
        double peak = request.SdrSignalPeak;
        if (!double.IsFinite(peak) || peak < 1 || peak > 1_000_000) return null;

        TransferPolicy transfer;
        if (caller == TargetCaller.Chart)
        {
            transfer = mode == SignalMode.Hlg || gamma == TargetGamma.Hlg ? TransferPolicy.HlgDisplay
                : gamma == TargetGamma.St2084 ? TransferPolicy.PqAbsolute
                : gamma == TargetGamma.Srgb ? TransferPolicy.Srgb
                : gamma == TargetGamma.Gamma22 ? TransferPolicy.Power22
                : gamma == TargetGamma.Bt1886 ? TransferPolicy.Bt1886ChartAb
                : TransferPolicy.Power24;
        }
        else if (caller == TargetCaller.Autocal1D)
        {
            transfer = gamma == TargetGamma.Srgb ? TransferPolicy.Srgb
                : mode == SignalMode.DolbyVision && gamma == TargetGamma.St2084 ? TransferPolicy.DvGamma22Tunnel
                : gamma == TargetGamma.St2084 ? TransferPolicy.PqNormalized
                : gamma == TargetGamma.Gamma22 ? TransferPolicy.Power22
                : gamma == TargetGamma.Bt1886 ? TransferPolicy.Bt1886OneDAb
                : TransferPolicy.Power24;
        }
        else
        {
            transfer = gamma == TargetGamma.Bt1886 ? TransferPolicy.Bt1886ThreeDRootBlendRelative
                : gamma == TargetGamma.Srgb ? TransferPolicy.Srgb
                : gamma == TargetGamma.St2084 ? TransferPolicy.PqNormalized
                : gamma == TargetGamma.Gamma22 ? TransferPolicy.Power22
                : TransferPolicy.Power24;
        }

        var normalization = caller == TargetCaller.Autocal3D ? NormalizationPolicy.RelativeBlackRemoved
            : caller == TargetCaller.Chart
                ? (transfer is TransferPolicy.PqAbsolute or TransferPolicy.HlgDisplay
                    ? NormalizationPolicy.AbsoluteNits : NormalizationPolicy.WhiteScaled)
                : (mode == SignalMode.Hdr10 && gamma == TargetGamma.St2084
                    ? NormalizationPolicy.AbsoluteNitsCappedAtWhite : NormalizationPolicy.WhiteScaled);
        var tunnel = mode == SignalMode.DolbyVision && gamma == TargetGamma.St2084
            ? DvTunnelPolicy.Gamma22WhenTargetLabelSt2084 : DvTunnelPolicy.None;

        double signalPeak = 0, white = 0, black = 0, exponent = 0;
        var dvMap = Color.DvMapMode.None;
        var dvInterface = Color.DvInterface.None;
        string gamut = "auto";
        if (caller == TargetCaller.Chart)
        {
            signalPeak = request.SignalPeakNits ?? (mode == SignalMode.Sdr ? 100 : 1000);
            white = request.WhiteNits;
            black = request.BlackNits;
            if (!double.IsFinite(signalPeak) || signalPeak < 0 || signalPeak > 10_000) return null;
            if (!double.IsFinite(white) || white < 0 || white > 1_000_000) return null;
            if (!double.IsFinite(black) || black < 0 || black > 1_000_000) return null;
            dvMap = request.DvMapMode
                ?? (mode == SignalMode.DolbyVision ? Color.DvMapMode.Relative : Color.DvMapMode.None);
            if (mode != SignalMode.DolbyVision && dvMap != Color.DvMapMode.None) return null;
            dvInterface = request.DvInterface
                ?? (mode == SignalMode.DolbyVision ? Color.DvInterface.Standard : Color.DvInterface.None);
            if (mode != SignalMode.DolbyVision && dvInterface != Color.DvInterface.None) return null;
            exponent = gamma == TargetGamma.Gamma22 ? 2.2
                : gamma is TargetGamma.Gamma24 or TargetGamma.Bt1886 ? 2.4 : 0;
            tunnel = mode == SignalMode.DolbyVision
                ? (dvMap == Color.DvMapMode.Absolute ? DvTunnelPolicy.St2084AbsoluteMap : DvTunnelPolicy.Gamma22RelativeMap)
                : DvTunnelPolicy.None;
            gamut = string.IsNullOrEmpty(request.TargetGamut) ? "auto" : request.TargetGamut.ToLowerInvariant();
        }

        return new CalibrationTargetContext
        {
            Caller = caller,
            Mode = mode,
            Gamma = gamma,
            SdrSignalPeak = peak,
            Transfer = transfer,
            Normalization = normalization,
            DvTunnel = tunnel,
            GammaExponent = exponent,
            WhiteNits = white,
            BlackNits = black,
            SignalPeakNits = signalPeak,
            DvMapMode = dvMap,
            DvInterface = dvInterface,
            TargetGamut = gamut,
            PqScale = request.PqScale is > 0 and < 100 ? request.PqScale : 1,
        };
    }

    /// <summary>Parses a signal mode name ("sdr", "hdr", "hdr10", "hlg", "dv"). Empty means SDR.</summary>
    public static SignalMode? ParseSignalMode(string? text) => (text ?? string.Empty).ToLowerInvariant() switch
    {
        "" or "sdr" => SignalMode.Sdr,
        "hdr" or "hdr10" => SignalMode.Hdr10,
        "hlg" => SignalMode.Hlg,
        "dv" => SignalMode.DolbyVision,
        _ => null,
    };

    /// <summary>Parses a target curve name ("bt1886", "1886", "2.2", "2.4", "srgb", "st2084", "pq", "smpte2084", "hlg"). Empty means BT.1886.</summary>
    public static TargetGamma? ParseTargetGamma(string? text) => (text ?? string.Empty).ToLowerInvariant() switch
    {
        "" or "bt1886" or "1886" => TargetGamma.Bt1886,
        "2.2" => TargetGamma.Gamma22,
        "2.4" => TargetGamma.Gamma24,
        "srgb" => TargetGamma.Srgb,
        "st2084" or "pq" or "smpte2084" => TargetGamma.St2084,
        "hlg" => TargetGamma.Hlg,
        _ => null,
    };

    /// <summary>
    /// The relative linear value of a signal on this context's curve. The 3D caller limits the signal
    /// to 0..1; the others clip below zero, clip above one outside SDR, and return 0 at zero.
    /// Curves without a relative form (BT.1886, HLG, absolute PQ) fall back to power 2.4.
    /// </summary>
    public double TargetLinear(double signal)
    {
        if (double.IsNaN(signal)) signal = 0;
        if (Caller == TargetCaller.Autocal3D)
        {
            signal = TransferFunctions.Clamp01(signal);
        }
        else
        {
            if (signal < 0) signal = 0;
            if (signal > 1 && Mode != SignalMode.Sdr) signal = 1;
            if (signal <= 0) return 0;
        }
        return Transfer switch
        {
            TransferPolicy.Srgb => TransferFunctions.SrgbDecode(signal),
            TransferPolicy.Power22 or TransferPolicy.DvGamma22Tunnel => Math.Pow(signal, 2.2),
            TransferPolicy.PqNormalized => TransferFunctions.PqDecodeNormalized(signal),
            _ => Math.Pow(signal, 2.4),
        };
    }

    /// <summary>
    /// Greyscale calibration target luminance in cd/m2 for a stimulus percentage. Only valid for the
    /// 1D caller; returns null otherwise or when white is not positive.
    /// </summary>
    public double? TargetLuminance(double stimulusPercent, double whiteNits, double blackNits = 0)
    {
        if (Caller != TargetCaller.Autocal1D || !double.IsFinite(stimulusPercent) || !(whiteNits > 0)) return null;
        double signalPeak = Mode == SignalMode.Sdr ? SdrSignalPeak : 100;
        double signal = stimulusPercent / signalPeak;
        if (signal > 1 && (Mode != SignalMode.Sdr || signalPeak == 100)) signal = 1;
        if (Mode == SignalMode.Sdr && Transfer == TransferPolicy.Bt1886OneDAb && blackNits > 0)
            return TransferFunctions.Bt1886Luminance1D(Math.Max(0, signal), whiteNits, blackNits);
        if (stimulusPercent <= 0) return 0;
        if (signal > 1 && Mode != SignalMode.Sdr) signal = 1;
        if (Mode == SignalMode.Hdr10 && Gamma == TargetGamma.St2084)
            return Math.Min(whiteNits, TransferFunctions.PqDecode(signal));
        return whiteNits * TargetLinear(signal);
    }

    /// <summary>
    /// 3D LUT calibration target as a fraction of the white-minus-black range. Only valid for the 3D
    /// caller; returns null otherwise.
    /// </summary>
    public double? TargetRelativeLuminance(double signal, double whiteNits, double blackNits)
    {
        if (Caller != TargetCaller.Autocal3D) return null;
        if (Transfer == TransferPolicy.Bt1886ThreeDRootBlendRelative)
            return TransferFunctions.Bt1886Relative3D(signal, whiteNits, blackNits);
        return TargetLinear(signal);
    }

    /// <summary>
    /// Chart target luminance in cd/m2 for a neutral signal 0..1. Only valid for the chart caller.
    /// </summary>
    /// <param name="signal">Signal fraction; limited to 0..1.</param>
    /// <param name="peakNits">Target white. When not positive: the signal peak for HDR modes, else 1.</param>
    /// <param name="blackNits">Target black. BT.1886 and HLG bend into it; the other curves are floored at it.</param>
    /// <param name="masterPeakNits">
    /// PQ only: when given and above <paramref name="peakNits"/>, the BT.2390 roll-off from this
    /// mastering peak replaces the hard clip at the target white.
    /// </param>
    public double? ChartTargetLuminance(double signal, double peakNits, double blackNits = 0, double? masterPeakNits = null)
    {
        if (Caller != TargetCaller.Chart) return null;
        double v = TransferFunctions.Clamp01(signal);
        double lb = Math.Max(0, TransferFunctions.Finite(blackNits));
        bool hdr = Mode != SignalMode.Sdr;
        if (Mode == SignalMode.DolbyVision && DvMapMode == Color.DvMapMode.Absolute)
        {
            double peak = peakNits > 0 ? peakNits : 100;
            return v >= TransferFunctions.PqEncode(peak) ? peak : Math.Min(peak, TransferFunctions.PqDecode(v));
        }
        if (Mode == SignalMode.DolbyVision && DvMapMode == Color.DvMapMode.Relative)
        {
            double peak = peakNits > 0 ? peakNits : 100;
            return Math.Min(peak, TransferFunctions.GammaDecode(v, 2.2) * peak);
        }
        double lw = peakNits > 0 ? peakNits : (hdr ? SignalPeakNits : 1);
        switch (Transfer)
        {
            case TransferPolicy.PqAbsolute:
            {
                if (v <= 0) return lb;
                double raw = TransferFunctions.PqDecode(v) * PqScale;
                double y = masterPeakNits is { } master && lw < master
                    ? TransferFunctions.Bt2390ToneMap(Math.Min(raw, master), master, lw)
                    : Math.Min(raw, lw);
                return Math.Max(y, lb);
            }
            case TransferPolicy.HlgDisplay:
                return Math.Min(TransferFunctions.HlgEotf(v, lb, lw), lw);
            case TransferPolicy.Bt1886ChartAb:
                return TransferFunctions.Bt1886Decode(v, lw, lb);
            case TransferPolicy.Srgb:
                return TransferFunctions.SrgbTargetLuminance(v, lw, lb);
            case TransferPolicy.Power22:
                return TransferFunctions.PowerTargetLuminance(v, lw, 2.2, lb);
            default:
                return TransferFunctions.PowerTargetLuminance(v, lw, 2.4, lb);
        }
    }

    /// <summary>
    /// The XYZ (cd/m2) a display on target should produce for an R'G'B' stimulus. Only valid for the
    /// chart caller; returns null otherwise.
    /// </summary>
    /// <remarks>
    /// A neutral stimulus is a greyscale sample: the white point at <see cref="ChartTargetLuminance"/>.
    /// A coloured stimulus is decoded per channel and converted with the matrix of
    /// <paramref name="encodingGamut"/>, the gamut the RGB values are expressed in. For BT.1886 the
    /// black level bends each channel; power and sRGB curves take no black for coloured patches; PQ
    /// channels are limited to the target white; HLG applies its OOTF to the triplet in BT.2020 and
    /// scales peak to the target white.
    /// </remarks>
    /// <param name="signal">R'G'B' signal fractions, 0..1 per channel.</param>
    /// <param name="encodingGamut">Gamut of the RGB values (the container for PQ, the target gamut otherwise).</param>
    /// <param name="whiteNits">Target white in cd/m2.</param>
    /// <param name="blackNits">Target black in cd/m2.</param>
    /// <param name="whitePoint">White chromaticity for neutral stimuli; defaults to the gamut white.</param>
    public CieXyz? ExpectedXyz(LinearRgb signal, RgbColorSpace encodingGamut, double whiteNits, double blackNits = 0,
        Chromaticity? whitePoint = null)
    {
        ArgumentNullException.ThrowIfNull(encodingGamut);
        if (Caller != TargetCaller.Chart) return null;
        double r = TransferFunctions.Clamp01(signal.R), g = TransferFunctions.Clamp01(signal.G), b = TransferFunctions.Clamp01(signal.B);
        if (r == g && g == b)
        {
            double y = ChartTargetLuminance(r, whiteNits, blackNits) ?? 0;
            var wp = (whitePoint ?? encodingGamut.White).ToUnitXyzOrD65();
            return new CieXyz(wp.X * y, y, wp.Z * y);
        }
        if (Transfer == TransferPolicy.HlgDisplay)
        {
            double peak = SignalPeakNits > 0 ? SignalPeakNits : 1000;
            double scale = whiteNits > 0 ? whiteNits / peak : 1;
            var d = TransferFunctions.HlgRgbEotf(new LinearRgb(r, g, b), blackNits, peak);
            return RgbColorSpace.Bt2020.ToXyz(new LinearRgb(d.R * scale, d.G * scale, d.B * scale));
        }
        bool bends = Transfer == TransferPolicy.Bt1886ChartAb && Mode != SignalMode.DolbyVision;
        double lb = bends ? blackNits : 0;
        return encodingGamut.ToXyz(new LinearRgb(
            ChartTargetLuminance(r, whiteNits, lb) ?? 0,
            ChartTargetLuminance(g, whiteNits, lb) ?? 0,
            ChartTargetLuminance(b, whiteNits, lb) ?? 0));
    }
}

/// <summary>Result of <see cref="SaturationStimulus.Solve"/>.</summary>
/// <param name="Rgb">Linear RGB in the transport gamut, negatives clipped to zero.</param>
/// <param name="TargetY">Relative luminance of the stimulus.</param>
public readonly record struct SaturationStimulusResult(LinearRgb Rgb, double TargetY);

/// <summary>Solves the linear RGB of a saturation-sweep patch.</summary>
public static class SaturationStimulus
{
    /// <summary>
    /// Finds the luminance at which a chromaticity reaches <paramref name="level"/> on its strongest
    /// channel in the target gamut, then expresses that colour in the transport gamut. Returns null
    /// when the chromaticity or level is out of bounds.
    /// </summary>
    /// <param name="chromaticity">Target xy.</param>
    /// <param name="level">Linear drive level of the strongest target-gamut channel, 0..1.</param>
    /// <param name="targetXyzToRgb">XYZ to RGB of the target gamut.</param>
    /// <param name="transportXyzToRgb">XYZ to RGB of the gamut the signal is sent in.</param>
    public static SaturationStimulusResult? Solve(Chromaticity chromaticity, double level, Matrix3 targetXyzToRgb,
        Matrix3 transportXyzToRgb)
    {
        double x = chromaticity.X, y = chromaticity.Y;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(level)) return null;
        if (x < 0 || x > 1 || y <= 0 || y > 1 || x + y > 1 + 1e-12 || level < 0 || level > 1) return null;
        double ux = x / y, uz = (1 - x - y) / y;
        if (!double.IsFinite(ux) || !double.IsFinite(uz)) return null;
        var axis = targetXyzToRgb.Transform(ux, 1, uz);
        double axisMax = Math.Max(Math.Max(axis.A, axis.B), Math.Max(axis.C, 1e-9));
        double targetY = level / axisMax;
        var t = transportXyzToRgb.Transform(ux, 1, uz);
        return new SaturationStimulusResult(
            new LinearRgb(Math.Max(0, t.A * targetY), Math.Max(0, t.B * targetY), Math.Max(0, t.C * targetY)),
            targetY);
    }
}
