namespace Tpgc.Core.Color;

/// <summary>
/// Transfer functions in both directions. "Signal" is a non-linear value in 0..1; luminance is in
/// cd/m2 unless a member says it is relative.
/// </summary>
public static class TransferFunctions
{
    // ---- SMPTE ST 2084 (PQ) ----

    /// <summary>ST 2084 constant m1 = 2610/16384.</summary>
    public const double PqM1 = 2610.0 / 16384.0;

    /// <summary>ST 2084 constant m2 = 2523/32.</summary>
    public const double PqM2 = 2523.0 / 32.0;

    /// <summary>ST 2084 constant c1 = 3424/4096.</summary>
    public const double PqC1 = 3424.0 / 4096.0;

    /// <summary>ST 2084 constant c2 = 2413/128.</summary>
    public const double PqC2 = 2413.0 / 128.0;

    /// <summary>ST 2084 constant c3 = 2392/128.</summary>
    public const double PqC3 = 2392.0 / 128.0;

    /// <summary>The PQ peak, 10000 cd/m2.</summary>
    public const double PqPeakNits = 10000.0;

    /// <summary>
    /// PQ inverse EOTF: cd/m2 to signal 0..1. Input is limited to 0..10000 and a non-positive or
    /// non-numeric input gives exactly 0.
    /// </summary>
    public static double PqEncode(double nits)
    {
        if (double.IsNaN(nits) || nits <= 0) return 0;
        if (nits > PqPeakNits) nits = PqPeakNits;
        double p = Math.Pow(nits / PqPeakNits, PqM1);
        return Math.Pow((PqC1 + PqC2 * p) / (1 + PqC3 * p), PqM2);
    }

    /// <summary>PQ EOTF: signal 0..1 to a fraction of 10000 cd/m2. The signal is limited to 0..1.</summary>
    public static double PqDecodeNormalized(double signal)
    {
        if (double.IsNaN(signal) || signal <= 0) return 0;
        if (signal > 1) signal = 1;
        double p = Math.Pow(signal, 1 / PqM2);
        double den = PqC2 - PqC3 * p;
        if (den <= 0) return 0;
        double lin = (p - PqC1) / den;
        if (lin < 0) lin = 0;
        lin = Math.Pow(lin, 1 / PqM1);
        return lin > 1 ? 1 : lin;
    }

    /// <summary>PQ EOTF: signal 0..1 to cd/m2.</summary>
    public static double PqDecode(double signal) => PqDecodeNormalized(signal) * PqPeakNits;

    // ---- Power law and sRGB ----

    /// <summary>Power-law EOTF: max(0, signal) raised to <paramref name="gamma"/>.</summary>
    public static double GammaDecode(double signal, double gamma) => Math.Pow(Math.Max(0, signal), gamma);

    /// <summary>Inverse power law: max(0, linear) raised to 1/<paramref name="gamma"/>.</summary>
    public static double GammaEncode(double linear, double gamma) => Math.Pow(Math.Max(0, linear), 1 / gamma);

    /// <summary>sRGB EOTF without clipping. Values at or below 0.04045 use the linear segment.</summary>
    public static double SrgbDecode(double signal)
    {
        if (!double.IsFinite(signal)) return double.NaN;
        return signal <= 0.04045 ? signal / 12.92 : Math.Pow((signal + 0.055) / 1.055, 2.4);
    }

    /// <summary>sRGB EOTF after limiting the signal to 0..1.</summary>
    public static double SrgbDecodeBounded(double signal) => SrgbDecode(Clamp01(signal));

    /// <summary>sRGB inverse EOTF without clipping. Values at or below 0.0031308 use the linear segment.</summary>
    public static double SrgbEncode(double linear)
    {
        if (!double.IsFinite(linear)) return double.NaN;
        return linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
    }

    /// <summary>sRGB inverse EOTF after limiting the input to 0..1.</summary>
    public static double SrgbEncodeBounded(double linear) => SrgbEncode(Clamp01(linear));

    // ---- BT.1886 ----

    /// <summary>
    /// BT.1886 EOTF as drawn on the charts: L = a * max(0, V + b)^2.4 with a and b from white and
    /// black. A white that is not positive becomes 100, a black that is not positive becomes 0, and
    /// black at or above white returns white.
    /// </summary>
    public static double Bt1886Decode(double signal, double whiteNits, double blackNits)
    {
        double lw = whiteNits > 0 ? whiteNits : 100;
        double lb = blackNits > 0 ? blackNits : 0;
        if (lb >= lw) return lw;
        const double g = 2.4;
        double root = Math.Pow(lw, 1 / g) - Math.Pow(lb, 1 / g);
        double a = Math.Pow(root, g);
        double b = Math.Pow(lb, 1 / g) / root;
        return a * Math.Pow(Math.Max(0, signal + b), g);
    }

    /// <summary>Inverse of <see cref="Bt1886Decode"/>: luminance to signal, limited to 0..1.</summary>
    public static double Bt1886Encode(double nits, double whiteNits, double blackNits)
    {
        double lw = whiteNits > 0 ? whiteNits : 100;
        double lb = blackNits > 0 ? blackNits : 0;
        if (lb >= lw) return 1;
        const double g = 2.4;
        double root = Math.Pow(lw, 1 / g) - Math.Pow(lb, 1 / g);
        double v = (Math.Pow(Math.Max(0, nits), 1 / g) - Math.Pow(lb, 1 / g)) / root;
        return Clamp01(v);
    }

    /// <summary>
    /// BT.1886 absolute luminance as used by the greyscale (1D) calibration. With no black it is
    /// white * signal^2.4 with no clamp on the signal. Returns null when white is not positive.
    /// </summary>
    public static double? Bt1886Luminance1D(double signal, double whiteNits, double blackNits)
    {
        if (!double.IsFinite(signal) || !double.IsFinite(whiteNits) || !(whiteNits > 0)) return null;
        if (!double.IsFinite(blackNits) || blackNits < 0) blackNits = 0;
        if (blackNits <= 0) return whiteNits * Math.Pow(signal, 2.4);
        if (blackNits >= whiteNits) return whiteNits;
        const double g = 2.4;
        double whiteRoot = Math.Pow(whiteNits, 1 / g);
        double blackRoot = Math.Pow(blackNits, 1 / g);
        double den = whiteRoot - blackRoot;
        if (den <= 0) return whiteNits * Math.Pow(signal, g);
        double a = Math.Pow(den, g);
        double b = blackRoot / den;
        return a * Math.Pow(Math.Max(0, signal + b), g);
    }

    /// <summary>
    /// BT.1886 with the display black removed and the result scaled to 0..1, as used by the 3D LUT
    /// calibration: ((Lw^(1/2.4) - Lb^(1/2.4)) * V + Lb^(1/2.4))^2.4, minus black, over (white - black).
    /// </summary>
    public static double Bt1886Relative3D(double signal, double whiteNits, double blackNits)
    {
        signal = Clamp01(signal);
        if (!(whiteNits > 0)) whiteNits = 100;
        if (!double.IsFinite(blackNits) || blackNits < 0) blackNits = 0;
        double range = whiteNits - blackNits;
        if (range <= 1e-9) return Math.Pow(signal, 2.4);
        double curveBlack = blackNits >= whiteNits ? 0 : blackNits;
        const double g = 2.4;
        double lum = Math.Pow(
            (Math.Pow(whiteNits, 1 / g) - Math.Pow(curveBlack, 1 / g)) * signal + Math.Pow(curveBlack, 1 / g), g);
        return Clamp01((lum - blackNits) / range);
    }

    // ---- Chart targets with a hard black floor ----

    /// <summary>
    /// Power-law target luminance: signal limited to 0..1, scaled to <paramref name="peakNits"/>, then
    /// raised to <paramref name="blackNits"/> when a positive black is given.
    /// </summary>
    public static double PowerTargetLuminance(double signal, double peakNits, double gamma, double blackNits)
    {
        double p = peakNits > 0 ? peakNits : 0;
        double y = GammaDecode(Clamp01(signal), gamma) * p;
        double floor = Math.Max(0, Finite(blackNits));
        return floor > 0 ? Math.Max(y, floor) : y;
    }

    /// <summary>sRGB target luminance with the same peak scaling and black floor as the power target.</summary>
    public static double SrgbTargetLuminance(double signal, double peakNits, double blackNits)
    {
        double p = peakNits > 0 ? peakNits : 0;
        double y = SrgbDecode(Clamp01(signal)) * p;
        double floor = Math.Max(0, Finite(blackNits));
        return floor > 0 ? Math.Max(y, floor) : y;
    }

    // ---- Hybrid Log-Gamma (BT.2100) ----

    private const double HlgA = 0.17883277;
    private const double HlgB = 0.28466892;
    private const double HlgC = 0.55991073;

    /// <summary>
    /// HLG system gamma for a display peak: 1.2 + 0.42 * log10(Lw/1000) from 400 to 2000 cd/m2, and
    /// 1.2 * 1.111^log2(Lw/1000) outside that range. A peak that is not positive is treated as 1000.
    /// </summary>
    public static double HlgSystemGamma(double peakNits)
    {
        double peak = peakNits > 0 ? peakNits : 1000;
        if (peak < 400 || peak > 2000) return 1.2 * Math.Pow(1.111, Math.Log(peak / 1000) / Math.Log(2));
        return 1.2 + 0.42 * Math.Log10(peak / 1000);
    }

    /// <summary>HLG OETF: scene light (0..1) to signal. Negative input is treated as 0.</summary>
    public static double HlgOetf(double sceneLinear)
    {
        double x = Math.Max(0, Finite(sceneLinear)) * 12;
        if (x <= 1) return 0.5 * Math.Sqrt(x);
        return HlgA * Math.Log(x - HlgB) + HlgC;
    }

    /// <summary>HLG inverse OETF: signal (limited to 0..1) to scene light 0..1.</summary>
    public static double HlgInverseOetf(double signal)
    {
        double v = Clamp01(signal);
        if (v <= 0.5) return v * v / 3;
        return (Math.Exp((v - HlgC) / HlgA) + HlgB) / 12;
    }

    /// <summary>
    /// HLG black lift beta = sqrt(3 * (Lb/Lw)^(1/gamma)), applied to the signal so that signal 0
    /// lands on the display black. Zero when black is not positive.
    /// </summary>
    public static double HlgBlackLift(double blackNits, double peakNits, double gamma)
    {
        double peak = peakNits > 0 ? peakNits : 1000;
        double black = Math.Max(0, Finite(blackNits));
        if (!(black > 0)) return 0;
        return Math.Sqrt(3 * Math.Pow(black / peak, 1 / gamma));
    }

    /// <summary>HLG EOTF for a neutral signal: display luminance in cd/m2.</summary>
    public static double HlgEotf(double signal, double blackNits, double peakNits)
    {
        double peak = peakNits > 0 ? peakNits : 1000;
        double gamma = HlgSystemGamma(peak);
        double beta = HlgBlackLift(blackNits, peak, gamma);
        double e = HlgInverseOetf(Math.Max(0, (1 - beta) * Clamp01(signal) + beta));
        return peak * Math.Pow(e, gamma);
    }

    /// <summary>Inverse of <see cref="HlgEotf"/>: display luminance to signal 0..1.</summary>
    public static double HlgInverseEotf(double nits, double blackNits, double peakNits)
    {
        double peak = peakNits > 0 ? peakNits : 1000;
        double gamma = HlgSystemGamma(peak);
        double beta = HlgBlackLift(blackNits, peak, gamma);
        if (!(beta < 1)) return 0;
        double e = Math.Pow(Math.Max(0, Finite(nits)) / peak, 1 / gamma);
        double lifted = HlgOetf(Math.Min(1, e));
        return Clamp01((lifted - beta) / (1 - beta));
    }

    /// <summary>
    /// HLG EOTF of an R'G'B' triplet in the BT.2020 container. Each channel is lifted and decoded to
    /// scene light, then all three are scaled by Lw * Ys^(gamma-1), where
    /// Ys = 0.2627 R + 0.6780 G + 0.0593 B. Returns display RGB in cd/m2.
    /// </summary>
    public static LinearRgb HlgRgbEotf(LinearRgb signal, double blackNits, double peakNits)
    {
        double peak = peakNits > 0 ? peakNits : 1000;
        double gamma = HlgSystemGamma(peak);
        double beta = HlgBlackLift(blackNits, peak, gamma);
        double er = HlgInverseOetf(Math.Max(0, (1 - beta) * Clamp01(signal.R) + beta));
        double eg = HlgInverseOetf(Math.Max(0, (1 - beta) * Clamp01(signal.G) + beta));
        double eb = HlgInverseOetf(Math.Max(0, (1 - beta) * Clamp01(signal.B) + beta));
        double ys = 0.2627 * er + 0.6780 * eg + 0.0593 * eb;
        if (!(ys > 0)) return default;
        double k = peak * Math.Pow(ys, gamma - 1);
        return new LinearRgb(er * k, eg * k, eb * k);
    }

    /// <summary>
    /// The same as <see cref="HlgRgbEotf"/> but as a fraction of the display peak, with the black lift
    /// computed without the zero-black shortcut.
    /// </summary>
    public static LinearRgb HlgDisplayRgbRelative(LinearRgb signal, double peakNits, double blackNits)
    {
        double peak = double.IsFinite(peakNits) && peakNits > 0 ? peakNits : 1000;
        double black = double.IsFinite(blackNits) && blackNits >= 0 ? blackNits : 0;
        double gamma = HlgSystemGamma(peak);
        double beta = Math.Sqrt(3 * Math.Pow(black / peak, 1 / gamma));
        double er = HlgInverseOetf((1 - beta) * Clamp01(signal.R) + beta);
        double eg = HlgInverseOetf((1 - beta) * Clamp01(signal.G) + beta);
        double eb = HlgInverseOetf((1 - beta) * Clamp01(signal.B) + beta);
        double ys = 0.2627 * er + 0.6780 * eg + 0.0593 * eb;
        if (ys <= 0) return default;
        double k = Math.Pow(ys, gamma - 1);
        return new LinearRgb(k * er, k * eg, k * eb);
    }

    /// <summary>Inverse of <see cref="HlgRgbEotf"/>: display RGB in cd/m2 to R'G'B' signal 0..1.</summary>
    public static LinearRgb HlgRgbInverseEotf(LinearRgb displayNits, double blackNits, double peakNits)
    {
        double peak = peakNits > 0 ? peakNits : 1000;
        double gamma = HlgSystemGamma(peak);
        double beta = HlgBlackLift(blackNits, peak, gamma);
        if (!(beta < 1)) return default;
        double dr = Math.Max(0, Finite(displayNits.R)) / peak;
        double dg = Math.Max(0, Finite(displayNits.G)) / peak;
        double db = Math.Max(0, Finite(displayNits.B)) / peak;
        double yd = 0.2627 * dr + 0.6780 * dg + 0.0593 * db;
        if (!(yd > 0)) return default;
        double gain = Math.Pow(yd, (1 - gamma) / gamma);
        double F(double v) => Clamp01((HlgOetf(Math.Min(1, v * gain)) - beta) / (1 - beta));
        return new LinearRgb(F(dr), F(dg), F(db));
    }

    // ---- BT.2390 roll-off ----

    /// <summary>
    /// BT.2390 Hermite roll-off of a luminance mastered for <paramref name="masterPeakNits"/> onto a
    /// display that reaches <paramref name="displayPeakNits"/>. All values are linear cd/m2; the
    /// spline is evaluated on PQ-encoded values.
    /// </summary>
    public static double Bt2390ToneMap(double sourceNits, double masterPeakNits, double displayPeakNits)
    {
        if (!(masterPeakNits > 0) || !(displayPeakNits > 0)) return sourceNits;
        if (displayPeakNits >= masterPeakNits) return Math.Min(sourceNits, masterPeakNits);
        if (!(sourceNits > 0)) return 0;
        double eMax = PqEncode(masterPeakNits);
        double eDisp = PqEncode(displayPeakNits);
        double e = PqEncode(sourceNits);
        if (!(eMax > 0)) return sourceNits;
        double e1 = e / eMax;
        double maxLum = eDisp / eMax;
        double ks = 1.5 * maxLum - 0.5;
        double e2;
        if (e1 < ks || ks >= 1)
        {
            e2 = e1;
        }
        else
        {
            double t = (e1 - ks) / (1 - ks);
            double t2 = t * t;
            double t3 = t2 * t;
            e2 = (2 * t3 - 3 * t2 + 1) * ks + (t3 - 2 * t2 + t) * (1 - ks) + (-2 * t3 + 3 * t2) * maxLum;
        }
        return Math.Min(PqDecode(e2 * eMax), displayPeakNits);
    }

    internal static double Clamp01(double value)
    {
        if (double.IsNaN(value) || value < 0) return 0;
        return value > 1 ? 1 : value;
    }

    internal static double Finite(double value) => double.IsFinite(value) ? value : 0;
}
