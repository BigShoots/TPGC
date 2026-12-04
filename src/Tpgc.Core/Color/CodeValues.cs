namespace Tpgc.Core.Color;

/// <summary>The kind of signal a pattern is sent in.</summary>
public enum SignalMode
{
    /// <summary>Standard dynamic range.</summary>
    Sdr,

    /// <summary>HDR10 (PQ).</summary>
    Hdr10,

    /// <summary>Hybrid Log-Gamma.</summary>
    Hlg,

    /// <summary>Dolby Vision.</summary>
    DolbyVision,
}

/// <summary>Quantisation range of code values.</summary>
public enum SignalRange
{
    /// <summary>Full range: 0 to 2^bits - 1.</summary>
    Full,

    /// <summary>Limited (video) range: 16 to 235 at 8 bits.</summary>
    Limited,
}

/// <summary>Dolby Vision interface.</summary>
public enum DvInterface
{
    /// <summary>Not Dolby Vision.</summary>
    None,

    /// <summary>Standard (display-led) interface.</summary>
    Standard,

    /// <summary>Low-latency (source-led) interface.</summary>
    LowLatency,
}

/// <summary>How a stimulus percentage is turned into a code value.</summary>
public enum CodeStrategy
{
    /// <summary>Plain percentage of the nominal range.</summary>
    Standard,

    /// <summary>Limited range with 100..109 % mapped onto the codes above nominal white.</summary>
    TwoPointYCbCrHeadroom,

    /// <summary>The 26-point SDR greyscale ladder, with headroom for limited-range YCbCr.</summary>
    Autocal26Codes,

    /// <summary>The 20-point HDR ladder with tabulated codes.</summary>
    Hdr20Codes,

    /// <summary>Dolby Vision series codes.</summary>
    DvSeries,

    /// <summary>SDR codes from the limited black up to the top of the container.</summary>
    ExtendedSdrCodes,

    /// <summary>SDR legal-range codes with 0 % at code 0.</summary>
    LegalSdrDdcCodes,

    /// <summary>Percentage of a peak luminance, PQ encoded.</summary>
    PqLuminancePercent,
}

/// <summary>Black, nominal white and maximum code for a bit depth and range.</summary>
public readonly record struct CodeRange(int Bits, SignalRange Range, int Black, int NominalWhite, int Max)
{
    /// <summary>Codes between black and nominal white.</summary>
    public int Span => NominalWhite - Black;

    /// <summary>The range for 8, 10 or 12 bits.</summary>
    public static CodeRange For(int bits, SignalRange range)
    {
        if (bits != 8 && bits != 10 && bits != 12)
            throw new ArgumentOutOfRangeException(nameof(bits), "Bit depth must be 8, 10 or 12.");
        int max = (1 << bits) - 1;
        int shift = bits - 8;
        return range == SignalRange.Limited
            ? new CodeRange(bits, range, 16 << shift, 235 << shift, max)
            : new CodeRange(bits, range, 0, max, max);
    }

    /// <summary>Signal fraction 0..1 to the nearest code (halves round up).</summary>
    public int FractionToCode(double fraction)
    {
        double f = TransferFunctions.Clamp01(fraction);
        return (int)CodeValues.RoundHalfUp(Black + f * Span);
    }

    /// <summary>Code to signal fraction, limited to 0..1.</summary>
    public double CodeToFraction(double code) => TransferFunctions.Clamp01((code - Black) / Span);
}

/// <summary>Code-value helpers.</summary>
public static class CodeValues
{
    /// <summary>Rounds to the nearest integer with halves going towards positive infinity.</summary>
    public static double RoundHalfUp(double value) => Math.Floor(value + 0.5);

    /// <summary>Luminance in cd/m2 of a PQ code value.</summary>
    public static double PqCodeToNits(double code, int bits, SignalRange range)
        => TransferFunctions.PqDecode(CodeRange.For(bits, range).CodeToFraction(code));

    /// <summary>The PQ code value nearest to a luminance in cd/m2.</summary>
    public static int NitsToPqCode(double nits, int bits, SignalRange range)
        => CodeRange.For(bits, range).FractionToCode(TransferFunctions.PqEncode(nits));

    /// <summary>The slots of the 20-point HDR ladder, in percent.</summary>
    public static IReadOnlyList<double> Hdr20Slots { get; } =
        [1.4, 2, 2.7, 4, 5, 7, 10, 15, 20, 25, 30, 35, 40, 45, 50, 60, 70, 80, 90, 100];

    internal static readonly int[] Hdr20Limited8 = [19, 20, 22, 25, 27, 31, 38, 49, 60, 71, 82, 93, 104, 115, 126, 147, 169, 191, 213, 235];
    internal static readonly int[] Hdr20Full8 = [4, 5, 7, 10, 13, 18, 26, 38, 51, 64, 77, 89, 102, 115, 128, 153, 179, 204, 230, 255];
    internal static readonly int[] Hdr20Limited10 = [76, 80, 88, 100, 108, 124, 152, 196, 240, 284, 328, 372, 416, 460, 504, 588, 676, 764, 852, 940];
    internal static readonly int[] Hdr20Full10 = [14, 20, 28, 41, 51, 72, 102, 153, 205, 256, 307, 358, 409, 460, 512, 614, 716, 818, 921, 1023];
}

/// <summary>Inputs for <see cref="SignalCodePolicy.Create"/>.</summary>
public sealed record SignalCodeRequest
{
    /// <summary>Signal mode.</summary>
    public SignalMode Mode { get; init; } = SignalMode.Sdr;

    /// <summary>Range the pattern codes are written in.</summary>
    public SignalRange PatternRange { get; init; } = SignalRange.Full;

    /// <summary>Range on the wire; defaults to the pattern range.</summary>
    public SignalRange? TransportRange { get; init; }

    /// <summary>Percent-to-code strategy.</summary>
    public CodeStrategy Strategy { get; init; } = CodeStrategy.Standard;

    /// <summary>Output bit depth (8, 10 or 12) when known.</summary>
    public int? MaxBpc { get; init; }

    /// <summary>0 = RGB, 1 or 2 = YCbCr.</summary>
    public int ColorFormat { get; init; }

    /// <summary>HDR ladder: the limited/full choice is in force.</summary>
    public bool Hdr20UseLimited { get; init; }

    /// <summary>HDR ladder: full range is selected (only with <see cref="Hdr20UseLimited"/>).</summary>
    public bool Hdr20Full { get; init; }

    /// <summary>HDR ladder: codes that replace the built-in table, keyed by slot percent.</summary>
    public IReadOnlyDictionary<double, double>? ActiveTable { get; init; }

    /// <summary>Dolby Vision series code depth; 8 when not given.</summary>
    public int? DvSeriesCodeBits { get; init; }

    /// <summary>Dolby Vision series uses full-range codes.</summary>
    public bool DvSeriesFullRange { get; init; }

    /// <summary>Dolby Vision interface for the series strategy.</summary>
    public DvInterface DvInterface { get; init; } = DvInterface.Standard;

    /// <summary>Peak luminance for <see cref="CodeStrategy.PqLuminancePercent"/>.</summary>
    public double? SignalPeakNits { get; init; }
}

/// <summary>
/// A resolved rule for converting stimulus percentages to code values and codes back to signal
/// fractions.
/// </summary>
public sealed class SignalCodePolicy
{
    private SignalCodePolicy() { }

    /// <summary>Signal mode.</summary>
    public SignalMode Mode { get; private init; }

    /// <summary>Range the pattern codes are written in.</summary>
    public SignalRange PatternRange { get; private init; }

    /// <summary>Range on the wire.</summary>
    public SignalRange TransportRange { get; private init; }

    /// <summary>Strategy in force.</summary>
    public CodeStrategy Strategy { get; private init; }

    /// <summary>Bit depth of the codes.</summary>
    public int InputBits { get; private init; }

    /// <summary>Largest code.</summary>
    public int InputMax { get; private init; }

    /// <summary>Code of black.</summary>
    public int LegalMin { get; private init; }

    /// <summary>Code of 100 % white.</summary>
    public int NominalWhiteCode { get; private init; }

    /// <summary>True when stimulus above 100 % maps to codes above nominal white.</summary>
    public bool AllowsAboveNominalWhite { get; private init; }

    /// <summary>Largest stimulus percentage accepted.</summary>
    public double MaximumStimulusPercent { get; private init; }

    /// <summary>0 = RGB, 1 or 2 = YCbCr.</summary>
    public int ColorFormat { get; private init; }

    /// <summary>Peak for the PQ luminance strategy, otherwise 0.</summary>
    public double SignalPeakNits { get; private init; }

    /// <summary>The Dolby Vision interface, or None outside the series strategy.</summary>
    public DvInterface TunnelInterface { get; private init; }

    /// <summary>The HDR ladder codes in force, keyed by slot percent; null outside that strategy.</summary>
    public IReadOnlyDictionary<double, int>? ActiveTable { get; private init; }

    private bool Hdr20FullRange { get; init; }

    /// <summary>Resolves a policy. Returns null when the combination is not allowed.</summary>
    public static SignalCodePolicy? Create(SignalCodeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var mode = request.Mode;
        var strategy = request.Strategy;
        var patternRange = request.PatternRange;
        var transportRange = request.TransportRange ?? patternRange;
        if (strategy == CodeStrategy.DvSeries && mode != SignalMode.DolbyVision) return null;
        if (strategy != CodeStrategy.Hdr20Codes && request.ActiveTable is not null) return null;
        int? requested = request.MaxBpc;
        if (requested is not null && requested != 8 && requested != 10 && requested != 12) return null;
        int bits;
        if (strategy == CodeStrategy.DvSeries)
        {
            bits = request.DvSeriesCodeBits ?? 8;
            if (bits != 8 && bits != 10 && bits != 12) return null;
        }
        else if (strategy is CodeStrategy.Hdr20Codes or CodeStrategy.Autocal26Codes) bits = requested == 8 ? 8 : 10;
        else bits = requested is >= 10 ? 10 : 8;
        int inputMax = bits == 12 ? 4095 : bits == 10 ? 1023 : 255;
        bool limited = patternRange == SignalRange.Limited;
        int legalMin = limited ? (bits == 12 ? 256 : bits == 10 ? 64 : 16) : 0;
        int nominalWhite = limited ? (bits == 12 ? 3760 : bits == 10 ? 940 : 235) : inputMax;
        bool headroom = false;
        double maxStimulus = 100;
        var tunnel = DvInterface.None;
        Dictionary<double, int>? table = null;
        int colorFormat = request.ColorFormat;
        if (colorFormat < 0 || colorFormat > 2) return null;
        bool hdr20Full = request.Hdr20UseLimited && request.Hdr20Full;
        switch (strategy)
        {
            case CodeStrategy.TwoPointYCbCrHeadroom:
                headroom = limited;
                maxStimulus = headroom ? 109 : 100;
                break;
            case CodeStrategy.Autocal26Codes:
                headroom = limited && colorFormat is 1 or 2;
                maxStimulus = headroom ? 109 : 100;
                break;
            case CodeStrategy.Hdr20Codes:
                if (mode != SignalMode.Hdr10) return null;
                table = new Dictionary<double, int>();
                if (request.ActiveTable is { } custom)
                {
                    foreach (var (key, value) in custom)
                    {
                        if (!double.IsFinite(key) || !double.IsFinite(value) || value < 0) return null;
                        table[key] = (int)Math.Truncate(value);
                    }
                }
                else
                {
                    int[] source = bits == 8
                        ? (hdr20Full ? CodeValues.Hdr20Full8 : CodeValues.Hdr20Limited8)
                        : (hdr20Full ? CodeValues.Hdr20Full10 : CodeValues.Hdr20Limited10);
                    for (int i = 0; i < source.Length; i++) table[CodeValues.Hdr20Slots[i]] = source[i];
                }
                break;
            case CodeStrategy.DvSeries:
                limited = !request.DvSeriesFullRange;
                patternRange = limited ? SignalRange.Limited : SignalRange.Full;
                legalMin = limited ? (bits == 12 ? 256 : bits == 10 ? 64 : 16) : 0;
                nominalWhite = limited ? (bits == 12 ? 3760 : bits == 10 ? 940 : 235) : inputMax;
                if (request.DvInterface == DvInterface.None) return null;
                tunnel = request.DvInterface;
                break;
            case CodeStrategy.ExtendedSdrCodes:
                if (mode != SignalMode.Sdr) return null;
                legalMin = bits == 10 ? 64 : 16;
                nominalWhite = inputMax;
                break;
            case CodeStrategy.LegalSdrDdcCodes:
                if (mode != SignalMode.Sdr) return null;
                break;
            case CodeStrategy.PqLuminancePercent:
                double peak = request.SignalPeakNits ?? double.NaN;
                if (mode != SignalMode.Hdr10 || !double.IsFinite(peak) || peak <= 0 || peak > 10000) return null;
                break;
        }
        return new SignalCodePolicy
        {
            Mode = mode,
            PatternRange = patternRange,
            TransportRange = transportRange,
            Strategy = strategy,
            InputBits = bits,
            InputMax = inputMax,
            LegalMin = legalMin,
            NominalWhiteCode = nominalWhite,
            AllowsAboveNominalWhite = headroom,
            MaximumStimulusPercent = maxStimulus,
            ColorFormat = colorFormat,
            SignalPeakNits = request.SignalPeakNits ?? 0,
            TunnelInterface = tunnel,
            ActiveTable = table,
            Hdr20FullRange = hdr20Full,
        };
    }

    /// <summary>Converts a stimulus percentage to a code. Returns null for a non-finite input.</summary>
    public int? PercentToCode(double stimulus)
    {
        if (!double.IsFinite(stimulus)) return null;
        int bits = InputBits, inputMax = InputMax;
        bool limited = PatternRange == SignalRange.Limited;
        static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));
        static double Round(double v) => CodeValues.RoundHalfUp(v);
        double code;
        switch (Strategy)
        {
            case CodeStrategy.TwoPointYCbCrHeadroom:
            {
                double value = Clamp(stimulus, 0, 109);
                code = value <= 100
                    ? Round(LegalMin + value / 100 * (NominalWhiteCode - LegalMin))
                    : Round(NominalWhiteCode + (value - 100) / 9 * (inputMax - NominalWhiteCode));
                code = Clamp(code, LegalMin, inputMax);
                break;
            }
            case CodeStrategy.Autocal26Codes:
            {
                double value = stimulus;
                bool ycbcr = ColorFormat is 1 or 2;
                if (bits == 8)
                {
                    if (limited)
                    {
                        if (ycbcr)
                        {
                            value = Clamp(value, 0, 109);
                            code = value <= 100 ? Round(16 + value / 100 * 219) : Round(235 + (value - 100) / 9 * 20);
                            code = Clamp(code, 16, 255);
                        }
                        else
                        {
                            value = Clamp(value, 0, 100);
                            code = Clamp(Round(16 + value / 100 * 219), 16, 235);
                        }
                    }
                    else
                    {
                        value = Clamp(value, 0, 100);
                        code = Clamp(Round(value / 100 * 255), 0, 255);
                    }
                }
                else if (!limited)
                {
                    value = Clamp(value, 0, 100);
                    code = value >= 99.95 ? 1023 : (int)Clamp(Round(value / 100 * 255), 0, 255) << 2;
                }
                else
                {
                    value = Clamp(value, 0, ycbcr ? 109 : 100);
                    code = ycbcr && value > 100 ? Round(940 + (value - 100) / 9 * 83) : Round(64 + value / 100 * 876);
                    code = Clamp(code, 64, ycbcr ? 1023 : 940);
                }
                break;
            }
            case CodeStrategy.Hdr20Codes:
            {
                double value = Clamp(stimulus, 0, 100);
                double? slot = null;
                foreach (double key in CodeValues.Hdr20Slots)
                {
                    if (Math.Abs(key - value) < 0.01) { slot = key; break; }
                }
                int minimum = Hdr20FullRange ? 0 : (bits == 8 ? 16 : 64);
                int span = Hdr20FullRange ? inputMax : (bits == 8 ? 219 : 876);
                code = slot is { } s && ActiveTable is not null && ActiveTable.TryGetValue(s, out int tabulated)
                    ? tabulated
                    : Round(minimum + value / 100 * span);
                code = Clamp(code, minimum, minimum + span);
                break;
            }
            case CodeStrategy.DvSeries:
            {
                double value = Clamp(stimulus, 0, 100) / 100;
                int minimum = limited ? (bits == 12 ? 256 : bits == 10 ? 64 : 16) : 0;
                int span = limited ? (bits == 12 ? 3504 : bits == 10 ? 876 : 219) : inputMax;
                code = Clamp(Round(minimum + value * span), minimum, minimum + span);
                break;
            }
            case CodeStrategy.PqLuminancePercent:
                code = Clamp(Round(TransferFunctions.PqEncode(Clamp(stimulus, 0, 100) / 100 * SignalPeakNits) * inputMax), 0, inputMax);
                break;
            default:
            {
                double value = Clamp(stimulus, 0, 100);
                if (Strategy == CodeStrategy.ExtendedSdrCodes)
                    code = value <= 0 ? 0 : Round((bits == 10 ? 64 : 16) + value / 100 * (bits == 10 ? 959 : 239));
                else if (Strategy == CodeStrategy.LegalSdrDdcCodes)
                    code = value <= 0 ? 0 : Round((bits == 10 ? 64 : 16) + value / 100 * (bits == 10 ? 876 : 219));
                else
                {
                    int minimum = limited ? (bits == 10 ? 64 : 16) : 0;
                    int span = limited ? (bits == 10 ? 876 : 219) : inputMax;
                    code = Round(minimum + value / 100 * span);
                }
                code = Clamp(code, 0, inputMax);
                break;
            }
        }
        return (int)Math.Truncate(code);
    }

    /// <summary>
    /// Converts a code to a signal fraction: 0 at or below black, 1 at nominal white, and above 1 only
    /// when headroom is allowed. Returns null for a non-finite code.
    /// </summary>
    public double? CodeToFraction(double code)
    {
        if (!double.IsFinite(code) || !(InputMax > 0)) return null;
        code = Math.Max(0, Math.Min(InputMax, code));
        if (Strategy == CodeStrategy.PqLuminancePercent) return code / InputMax;
        if (code <= LegalMin) return 0;
        double nominalSpan = NominalWhiteCode - LegalMin;
        if (!(nominalSpan > 0)) return null;
        if (code <= NominalWhiteCode) return (code - LegalMin) / nominalSpan;
        if (!AllowsAboveNominalWhite) return 1;
        double headroomSpan = InputMax - NominalWhiteCode;
        if (!(headroomSpan > 0)) return 1;
        return 1 + (code - NominalWhiteCode) / headroomSpan * ((MaximumStimulusPercent - 100) / 100);
    }
}
