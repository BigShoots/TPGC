using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Series;

public static partial class SeriesBuilder
{
    private static readonly double[] Slots11 = [0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100];

    private static readonly double[] Slots21 =
        [0, 5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 100];

    private static readonly double[] Slots30Hdr =
    [
        0, 1, 1.4, 2, 2.3, 2.7, 3, 3.7, 4, 6, 8, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90,
        95, 100,
    ];

    // Black plus the 20 tabulated HDR slots, as listed for the LG ladder in HDR10 and Dolby Vision.
    private static readonly double[] SlotsLgHdr =
        [100, 0, 90, 80, 70, 60, 50, 45, 40, 35, 30, 25, 20, 15, 10, 7, 5, 4, 2.7, 2, 1.4];

    private static readonly double[] SlotsLgSdrFull =
        [100, 0, 2.3, 3, 4, 5, 7, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95];

    // The limited ladder adds a slot just below legal white and two in the headroom above it.
    private static readonly double[] SlotsLgSdrLimited = [.. SlotsLgSdrFull, 99, 105, 109];

    // Measurement order of the full-range SDR ladder: black, peak, three mid points, then down from
    // 95 %. The mid points 75, 50 and 25 are read a second time on the way down.
    private static readonly double[] LgSdrFullOrder =
        [0, 100, 50, 25, 75, 95, 90, 85, 80, 75, 70, 65, 60, 55, 50, 45, 40, 35, 30, 25, 20, 15, 10, 7, 5, 4, 3, 2.3];

    // 10-bit limited codes of the SDR ladder slots.
    private static readonly Dictionary<double, int> LgSdrLimited10 = new()
    {
        [2.3] = 84, [3] = 92, [4] = 100, [5] = 108, [7] = 124, [10] = 152, [15] = 196, [20] = 240, [25] = 284,
        [30] = 328, [35] = 372, [40] = 416, [45] = 460, [50] = 504, [55] = 544, [60] = 588, [65] = 632, [70] = 676,
        [75] = 720, [80] = 764, [85] = 808, [90] = 852, [95] = 896, [99] = 932, [105] = 984, [109] = 1023,
    };

    /// <summary>
    /// The slots of the greyscale set the options select, in slot order (not measurement order).
    /// Custom stimulus lists are matched to this list by position.
    /// </summary>
    public static IReadOnlyList<double> GreyscaleSlots(SeriesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return GreyscaleSlots(new BuildContext(options), out _, out _);
    }

    private static double[] GreyscaleSlots(BuildContext c, out GreyscaleSet set, out bool limited)
    {
        var o = c.Options;
        set = o.Greyscale;
        if (set == GreyscaleSet.Points30 && c.Mode != SignalMode.Hdr10) set = GreyscaleSet.Points21;
        // SDR greyscale may be written in a pattern range of its own. The LG ladder always follows
        // the output range, so its codes line up with what the television decodes.
        limited = o.Range == SignalRange.Limited;
        if (c.Mode == SignalMode.Sdr && set != GreyscaleSet.Lg26 && o.PatternRange is { } pattern)
            limited = pattern == SignalRange.Limited;
        switch (set)
        {
            case GreyscaleSet.TwoPoint:
            {
                // YCbCr can carry levels above legal white, up to 109 %. Dolby Vision cannot.
                double max = o.ColorFormat != 0 && c.Mode != SignalMode.DolbyVision ? 109 : 100;
                double low = Math.Max(0, Math.Min(max, o.TwoPointLow));
                double high = Math.Max(0, Math.Min(max, o.TwoPointHigh));
                if (high <= low)
                {
                    if (low >= max) { high = max; low = max - 1; }
                    else high = low + 1;
                }
                return [low, high];
            }
            case GreyscaleSet.Points11:
                return Slots11;
            case GreyscaleSet.Points101:
                return Enumerable.Range(0, 101).Select(i => (double)i).ToArray();
            case GreyscaleSet.Points30:
                return Slots30Hdr;
            case GreyscaleSet.Lg26:
                if (c.Mode is SignalMode.Hdr10 or SignalMode.DolbyVision) return SlotsLgHdr;
                return limited ? SlotsLgSdrLimited : SlotsLgSdrFull;
            default:
                return Slots21;
        }
    }

    /// <summary>
    /// Settle time of a rung of the SDR LG AutoCal ladder: 3 s for 100 %, 6 s up to 10 % and
    /// 3.2 s up to 25 %, which the panel needs to settle there; null (the run's settle delay) for
    /// 0 % and the other rungs. The runner uses it only when it is longer than the run's delay.
    /// </summary>
    public static TimeSpan? LgAutoCalSettle(double slot)
    {
        if (Math.Abs(slot - 100) < 0.001) return TimeSpan.FromMilliseconds(3000);
        if (slot > 0 && slot <= 10) return TimeSpan.FromMilliseconds(6000);
        if (slot > 10 && slot <= 25) return TimeSpan.FromMilliseconds(3200);
        return null;
    }

    private static List<Draft> BuildGreyscale(BuildContext c, out string title, out SignalCodePolicy? insertionCodes)
    {
        var o = c.Options;
        var mode = c.Mode;
        double[] slots = GreyscaleSlots(c, out var set, out bool limited);
        bool ycbcr = o.ColorFormat != 0;
        bool dv = mode == SignalMode.DolbyVision;
        bool twoPoint = set == GreyscaleSet.TwoPoint;
        bool lgSdr = set == GreyscaleSet.Lg26 && mode == SignalMode.Sdr;
        bool lgHdr = set == GreyscaleSet.Lg26 && mode == SignalMode.Hdr10;

        var strategy = twoPoint && ycbcr && !dv ? CodeStrategy.TwoPointYCbCrHeadroom
            : lgSdr ? CodeStrategy.Autocal26Codes
            : lgHdr ? CodeStrategy.Hdr20Codes
            : dv ? CodeStrategy.DvSeries
            : CodeStrategy.Standard;
        var policy = SignalCodePolicy.Create(new SignalCodeRequest
        {
            Mode = mode,
            PatternRange = limited ? SignalRange.Limited : SignalRange.Full,
            Strategy = strategy,
            MaxBpc = o.BitDepth,
            ColorFormat = o.ColorFormat,
            // The HDR ladder has a table for each range; pick the one for the output range.
            Hdr20UseLimited = lgHdr,
            Hdr20Full = lgHdr && !limited,
            DvSeriesCodeBits = dv ? 12 : null,
            DvSeriesFullRange = dv && o.DvFullRange && o.DvMapMode != DvMapMode.Absolute,
            DvInterface = o.DvInterface == DvInterface.None ? DvInterface.Standard : o.DvInterface,
        }) ?? throw new ArgumentException("The signal settings do not give a greyscale code range.");
        int inputMax = policy.InputMax;
        insertionCodes = lgSdr || lgHdr || dv ? policy : null;

        // Stimulus sent for each slot, overall and per channel.
        int n = slots.Length;
        var stimulus = (double[])slots.Clone();
        if (lgSdr)
        {
            // The 10-bit limited ladder codes are rounded to what the television accepts, so the
            // stimulus of a slot is taken back from its code.
            int bits = o.BitDepth == 8 ? 8 : 10;
            for (int i = 0; i < n; i++)
            {
                if (slots[i] != 0) stimulus[i] = LgSdrStimulus(slots[i], bits, limited);
            }
        }
        bool custom = !twoPoint && (o.CustomStimulus is not null || o.CustomStimulusR is not null
            || o.CustomStimulusG is not null || o.CustomStimulusB is not null);
        if (custom && o.CustomStimulus is { } list && list.Count == n)
        {
            // The common list is kept from going down from one slot to the next.
            double previous = -1;
            for (int i = 0; i < n; i++)
            {
                double value = Math.Max(0, Math.Min(100, list[i]));
                if (value < previous) value = previous;
                stimulus[i] = value;
                previous = value;
            }
        }
        double[] red = (double[])stimulus.Clone(), green = (double[])stimulus.Clone(), blue = (double[])stimulus.Clone();
        if (custom)
        {
            ApplyChannel(o.CustomStimulusR, red);
            ApplyChannel(o.CustomStimulusG, green);
            ApplyChannel(o.CustomStimulusB, blue);
        }

        var steps = new List<Draft>();
        foreach (int i in GreyscaleOrder(slots, set, mode, limited))
        {
            double slot = slots[i];
            double r = Code(policy, red[i]), g = Code(policy, green[i]), b = Code(policy, blue[i]);
            string name = Number(slot) + "%";
            if (twoPoint) name = (i == 1 ? "High " : "Low ") + name;
            var draft = new Draft
            {
                Name = name,
                R = r,
                G = g,
                B = b,
                InputMax = inputMax,
                Range = policy.PatternRange,
                Kind = SeriesStepKind.Greyscale,
                Stimulus = stimulus[i],
                Nominal = slot,
                Signal = AnalysisSignal(strategy, custom, slot, g, inputMax, policy.PatternRange == SignalRange.Limited),
                IsWhite = Math.Abs(slot - 100) < 0.001,
                IsBlack = slot == 0,
            };
            if (lgSdr)
            {
                draft.Target = Illuminants.D65;
                draft.RelativeLuminance = LgSdrTarget(c, stimulus[i], limited && ycbcr);
                draft.Settle = LgAutoCalSettle(slot);
            }
            else if (mode == SignalMode.Sdr && r == g && g == b)
            {
                // The target follows the code that is sent. A custom greyscale keeps the target
                // on the nominal slot, so only the patch moves.
                double signal;
                if (custom) signal = slot / 100;
                else
                {
                    bool legal = twoPoint && ycbcr ? true : limited;
                    double min = legal ? (inputMax == 1023 ? 64 : 16) : 0;
                    double span = legal ? (inputMax == 1023 ? 876 : 219) : inputMax;
                    signal = (g - min) / span;
                }
                draft.RelativeLuminance = c.SignalToLinear(Clamp01(signal));
            }
            else if (r == g && g == b)
            {
                double signal = Clamp01(stimulus[i] / 100);
                if (c.PqCoded) draft.ExpectedLuminance = TransferFunctions.PqDecode(signal);
                else if (c.DvRelative) draft.ExpectedRelativeLuminance = Math.Pow(signal, 2.2);
            }
            steps.Add(draft);
        }

        title = set switch
        {
            GreyscaleSet.TwoPoint => "Greyscale 2 point",
            GreyscaleSet.Points11 => "Greyscale 11 point",
            GreyscaleSet.Points30 => "Greyscale 30 point",
            GreyscaleSet.Points101 => "Greyscale 101 point",
            GreyscaleSet.Lg26 => "Greyscale LG ladder",
            _ => "Greyscale 21 point",
        };
        return steps;
    }

    private static void ApplyChannel(IReadOnlyList<double>? list, double[] channel)
    {
        if (list is null || list.Count != channel.Length) return;
        for (int i = 0; i < channel.Length; i++) channel[i] = Math.Max(0, Math.Min(100, list[i]));
    }

    /// <summary>
    /// The level a standard greyscale step is judged at: the signal of its code, unless that is more
    /// than 0.5% from the slot (a code on another scale). A custom greyscale stays on its slot;
    /// the LG ladders, headroom and Dolby Vision series keep their own stimulus (null).
    /// </summary>
    private static double? AnalysisSignal(CodeStrategy strategy, bool custom, double slot, double code, int inputMax, bool limited)
    {
        if (custom) return slot;
        if (strategy != CodeStrategy.Standard) return null;
        double steps = inputMax + 1.0;
        double min = limited ? 16 * steps / 256 : 0;
        double span = limited ? 219 * steps / 256 : inputMax;
        if (!(span > 0)) return null;
        double signal = Math.Clamp((code - min) / span * 100, 0, 100);
        return Math.Abs(signal - slot) <= 0.5 ? signal : slot;
    }

    private static double Code(SignalCodePolicy policy, double stimulus)
        => policy.PercentToCode(stimulus) ?? throw new ArgumentException("A stimulus value is not a number.");

    // Indexes into the slot list in the order the patches are measured.
    private static IEnumerable<int> GreyscaleOrder(double[] slots, GreyscaleSet set, SignalMode mode, bool limited)
    {
        int IndexOf(double value) => Array.FindIndex(slots, s => Math.Abs(s - value) < 0.001);
        var ascending = Enumerable.Range(0, slots.Length).OrderBy(i => slots[i]).ToList();
        if (set == GreyscaleSet.TwoPoint) return [1, 0];
        if (set == GreyscaleSet.Lg26 && mode is SignalMode.Hdr10 or SignalMode.DolbyVision)
        {
            // Black, then up to the 100 % slot, which is the white reference of this ladder.
            return ascending;
        }
        if (set == GreyscaleSet.Lg26 && mode == SignalMode.Sdr && !limited)
            return LgSdrFullOrder.Select(IndexOf).Where(i => i >= 0).ToList();
        // White first as the reference, then black upwards.
        int white = IndexOf(100);
        return white < 0 ? ascending : [white, .. ascending.Where(i => i != white)];
    }

    // Stimulus percentage of an SDR ladder slot. With 10-bit limited codes every slot is taken back
    // from its tabulated code. With the other three code sets only the 2.3 % slot is; the rest keep
    // their nominal value, because the code computed from the nominal value is already the one
    // sent (taking 10-bit full codes back through 1023 would move some of them by one 8-bit step).
    private static double LgSdrStimulus(double slot, int bits, bool limited)
    {
        double capped = Math.Min(slot, 100);
        if (bits == 10 && limited)
            return LgSdrLimited10.TryGetValue(slot, out int code) ? (code - 64) * 100.0 / 876 : slot;
        if (slot != 2.3) return slot;
        if (bits == 10)
        {
            double code = capped >= 99.95 ? 1023 : Math.Max(0, Math.Min(255, Round(capped / 100 * 255))) * 4;
            return code / 1023 * 100;
        }
        if (limited)
        {
            double code = slot <= 100 ? Round(16 + slot / 100 * 219) : Round(235 + (slot - 100) / 9 * 20);
            return (code - 16) * 100 / 219;
        }
        return Round(capped / 100 * 255) / 255 * 100;
    }

    // Target of an SDR ladder step relative to the peak of the ladder. Limited YCbCr has its peak at
    // 109 %, so legal white sits below 1.
    private static double LgSdrTarget(BuildContext c, double stimulus, bool headroom)
    {
        double peak = headroom ? 109 : 100;
        double signal = Math.Max(0, stimulus / peak);
        signal = Math.Min(signal, headroom ? 1.1 : 1.0);
        if (signal <= 0) return 0;
        if (c.Gamma == TargetGamma.Srgb) return TransferFunctions.SrgbDecode(signal);
        return Math.Pow(signal, c.Gamma == TargetGamma.Gamma22 ? 2.2 : 2.4);
    }
}
