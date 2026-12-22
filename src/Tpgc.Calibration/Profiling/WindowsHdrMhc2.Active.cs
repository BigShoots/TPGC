using System.Globalization;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Profiling;

/// <summary>The MHC2 refinements driven by the readings of the active Windows HDR path.</summary>
public static partial class WindowsHdrMhc2
{
    private static void RequireCurves(double[][] luts, double[] gains, string message)
    {
        if (luts.Length != 3 || luts.Select(c => c.Length).Distinct().Count() != 1 || gains.Length != 3 || gains.Min() <= 1e-6) throw new IccProfileException(message);
    }

    private static bool UsableCurves(double[][] luts, double[] gains) =>
        luts.Length == 3 && luts.Select(c => c.Length).Distinct().Count() == 1 && luts[0].Length >= 2 && gains.Length == 3 && gains.Min() > 1e-6;

    private static double[][] AxesOf(Mhc2Row black, Mhc2Row[] primaries)
    {
        var axes = new double[3][];
        for (int axis = 0; axis < 3; axis++) axes[axis] = [primaries[0].Xyz[axis] - black.Xyz[axis], primaries[1].Xyz[axis] - black.Xyz[axis], primaries[2].Xyz[axis] - black.Xyz[axis]];
        return axes;
    }

    private static bool AllFinite(IEnumerable<double> values) => values.All(double.IsFinite);

    /// <summary>
    /// Closes the residual left by the fitted HDR MHC2 neutral model through the measured
    /// simultaneous-channel response. True when a material plateau correction was applied.
    /// </summary>
    public static bool ApplyModeledNeutralResidual(double[][] luts, IReadOnlyList<Mhc2Row> rows, Mhc2Row black, Mhc2Row[] primaries, double[] neutralGains, double damping = 0.5, bool includeBody = false)
    {
        if (luts.Length != 3 || luts.Select(c => c.Length).Distinct().Count() != 1 || neutralGains.Length != 3 || neutralGains.Min() <= 1e-6)
        {
            throw new IccProfileException("Modeled MHC2 neutral correction has invalid calibration data");
        }
        var channelSamples = NeutralChannelSamples(rows, black, primaries);
        var blackXyz = black.Xyz;
        var axes = AxesOf(black, primaries);
        var inverseAxes = MatInv(axes);
        var positions = Enumerable.Range(0, 101).Select(i => i / 100.0)
            .Concat(rows.Where(r => r.IsNeutral).Select(r => r.Code)).Distinct().OrderBy(v => v).ToList();
        var modeled = new List<(double Code, double Y, double[] Gains, bool Rolloff)>();
        foreach (var sourceCode in positions)
        {
            var responses = new double[3];
            for (int channel = 0; channel < 3; channel++)
            {
                double curveInput = NitsToPq(PqToNits(sourceCode) * neutralGains[channel]);
                double deviceCode = Sample(luts[channel], curveInput);
                responses[channel] = SampleChannelResponse(channelSamples[channel], deviceCode);
            }
            var xyz = new double[3];
            for (int axis = 0; axis < 3; axis++) xyz[axis] = blackXyz[axis] + (axes[axis][0] * responses[0] + axes[axis][1] * responses[1] + axes[axis][2] * responses[2]);
            double[] gains;
            if (xyz[1] <= 0.0 || responses.Min() <= 1e-8) gains = [1.0, 1.0, 1.0];
            else
            {
                var target = MatVec(inverseAxes, [xyz[1] * TargetUnit[0] - blackXyz[0], xyz[1] * TargetUnit[1] - blackXyz[1], xyz[1] * TargetUnit[2] - blackXyz[2]]);
                if (target.Min() <= 0.0) gains = [1.0, 1.0, 1.0];
                else
                {
                    gains = Enumerable.Range(0, 3).Select(c => Math.Max(0.85, Math.Min(1.15, target[c] / responses[c]))).ToArray();
                    double strongest = gains.Max();
                    gains = gains.Select(g => g / strongest).ToArray();
                    if (gains.Max() - gains.Min() < 0.003) gains = [1.0, 1.0, 1.0];
                }
            }
            modeled.Add((sourceCode, xyz[1], gains, false));
        }

        double peak = modeled.Max(m => m.Y);
        double rolloffStart = 0.90 * peak;
        for (int i = 0; i < modeled.Count; i++) modeled[i] = modeled[i] with { Rolloff = PqToNits(modeled[i].Code) >= rolloffStart };
        var plateau = modeled.Where(m => m.Rolloff && m.Code < 0.999).ToList();
        var stable = plateau.Where(m => m.Y >= 0.985 * peak).ToList();
        if (stable.Count < 3) stable = plateau;
        bool plateauMaterial = false;
        if (stable.Count > 0)
        {
            var pooled = new double[3];
            for (int channel = 0; channel < 3; channel++) pooled[channel] = Math.Exp(Median(stable.Select(m => Math.Log(Math.Max(m.Gains[channel], 1e-6)))));
            double strongest = pooled.Max();
            pooled = pooled.Select(g => g / strongest).ToArray();
            plateauMaterial = pooled.Max() - pooled.Min() >= 0.003;
            for (int i = 0; i < modeled.Count; i++) if (modeled[i].Rolloff) modeled[i] = modeled[i] with { Gains = pooled.ToArray() };
        }

        if (includeBody)
        {
            var originalLogs = new Dictionary<double, double[]>();
            foreach (var m in modeled.Where(m => !m.Rolloff)) originalLogs[m.Code] = m.Gains.Select(g => Math.Log(Math.Max(g, 1e-6))).ToArray();
            for (int i = 0; i < modeled.Count; i++)
            {
                var sample = modeled[i];
                if (sample.Rolloff || sample.Code > 0.45) continue;
                var weighted = new double[3];
                double weightSum = 0.0;
                foreach (var neighbour in modeled)
                {
                    if (neighbour.Rolloff) continue;
                    double distance = Math.Abs(neighbour.Code - sample.Code);
                    if (distance >= 0.101) continue;
                    double kernel = Math.Max(0.0, 1.0 - distance / 0.101);
                    double reliability = Smoothstep((neighbour.Y - 0.03) / 0.97);
                    double weight = kernel * (0.20 + 0.80 * reliability);
                    var logs = originalLogs[neighbour.Code];
                    for (int channel = 0; channel < 3; channel++) weighted[channel] += weight * logs[channel];
                    weightSum += weight;
                }
                if (weightSum > 0.0) modeled[i] = sample with { Gains = weighted.Select(v => Math.Exp(v / weightSum)).ToArray() };
            }
        }

        var effective = modeled.Select(m =>
        {
            double strength = m.Rolloff ? 1.0 : includeBody ? Smoothstep((m.Y - 0.03) / 0.97) : 0.0;
            return (Code: m.Code, Gains: m.Gains.Select(g => Math.Exp(damping * strength * Math.Log(Math.Max(g, 1e-6)))).ToArray());
        }).ToList();

        double ResidualGain(double sourceCode, int channel)
        {
            if (sourceCode <= effective[0].Code) return effective[0].Gains[channel];
            for (int index = 1; index < effective.Count; index++)
            {
                var (x0, gains0) = effective[index - 1];
                var (x1, gains1) = effective[index];
                if (sourceCode <= x1)
                {
                    double fraction = x1 <= x0 ? 0.0 : (sourceCode - x0) / (x1 - x0);
                    return gains0[channel] * (1.0 - fraction) + gains1[channel] * fraction;
                }
            }
            return effective[^1].Gains[channel];
        }

        double maximumMove = 0.0;
        int entries = luts[0].Length;
        for (int channel = 0; channel < 3; channel++)
        {
            var updated = luts[channel].ToArray();
            for (int index = 1; index < entries; index++)
            {
                double curveInput = index / (double)(entries - 1);
                double sourceNits = PqToNits(curveInput) / neutralGains[channel];
                double sourceCode = NitsToPq(sourceNits);
                double gain = ResidualGain(sourceCode, channel);
                if (Math.Abs(gain - 1.0) < 0.0005) continue;
                double old = luts[channel][index];
                double response = SampleChannelResponse(channelSamples[channel], old);
                double @new = InvertChannelResponse(channelSamples[channel], Math.Max(0.0, response * gain));
                double delta = Math.Max(-0.012, Math.Min(0.012, @new - old));
                updated[index] = old + delta;
                maximumMove = Math.Max(maximumMove, Math.Abs(delta));
            }
            updated = IsotonicCurve(updated);
            updated[0] = 0.0;
            luts[channel] = updated;
        }
        return plateauMaterial && maximumMove >= 0.5 / 65536.0;
    }

    private static readonly Regex PeakCandidate = new(@"^ICC MHC2 Peak Candidate(?: [RGB][+-])?$", RegexOptions.CultureInvariant);
    private static readonly Regex PeakRefine = new(@"^ICC MHC2 Peak Refine [A-Z]+$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Keeps a non-neutral HDR shoulder inside its measurable channel range by bringing the upper
    /// neutral shoulder down to the brightest measured D65 triplet. Returns the balanced peak, or null
    /// when the measured peak white is already neutral or the readings cannot support the cap.
    /// </summary>
    public static double? ApplyBalancedPeakCap(double[][] luts, IReadOnlyList<Mhc2Row> rows, Mhc2Summary s, double[] neutralGains)
    {
        RequireCurves(luts, neutralGains, "Balanced HDR peak correction has invalid calibration data");
        var white = s.White.Xyz;
        double whiteSum = white[0] + white[1] + white[2];
        if (whiteSum <= 1e-9) return null;
        (double X, double Y) whiteXy = (white[0] / whiteSum, white[1] / whiteSum);
        if (Hypot(whiteXy.X - ProfileWhite.XY.X, whiteXy.Y - ProfileWhite.XY.Y) < 0.0015) return null;
        var neutral = rows.Where(r => r.IsNeutral).Select(r => (Code: r.Code, Y: r.Xyz[1])).OrderBy(p => p.Code).ThenBy(p => p.Y).ToList();
        if (neutral.Count < 9) return null;
        double measuredPeak = neutral.Max(p => p.Y);
        if (measuredPeak <= 0.0) return null;
        double safeCode = neutral.Where(p => p.Y >= measuredPeak * 0.95).Min(p => p.Code);

        var channelSamples = new List<(double Code, double Response)>[3];
        for (int channel = 0; channel < 3; channel++)
        {
            int count = rows.Count(r => r.Rgb[channel] > 0.0 && Enumerable.Range(0, 3).Where(o => o != channel).All(o => r.Rgb[o] <= 0.002));
            if (count < 6) return null;
            channelSamples[channel] = MonotonicChannelSamples(rows, s.Black, s.Primaries[channel], channel);
        }
        var blackXyz = s.Black.Xyz;
        var inverseAxes = MatInv(AxesOf(s.Black, s.Primaries));
        var responsePerNit = MatVec(inverseAxes, TargetUnit);
        var blackResponse = MatVec(inverseAxes, [-blackXyz[0], -blackXyz[1], -blackXyz[2]]);
        var safeResponses = channelSamples.Select(samples => SampleChannelResponse(samples, safeCode)).ToArray();
        var limits = new double[3];
        for (int channel = 0; channel < 3; channel++)
        {
            double slope = responsePerNit[channel];
            if (slope <= 1e-9) return null;
            limits[channel] = (safeResponses[channel] - blackResponse[channel]) / slope;
        }
        double balancedPeak = limits.Min();
        if (!double.IsFinite(balancedPeak) || balancedPeak <= 0.0 || balancedPeak < measuredPeak * 0.50) return null;
        var targetCodes = Enumerable.Range(0, 3).Select(c => InvertChannelResponse(channelSamples[c], blackResponse[c] + balancedPeak * responsePerNit[c])).ToArray();

        var candidates = rows.Where(r => (PeakCandidate.IsMatch(r.Name) || PeakRefine.IsMatch(r.Name)) && r.Xyz[1] >= measuredPeak * 0.80).ToList();
        if (candidates.Count > 0)
        {
            var best = candidates.MinBy(r => ChromaError(r.Xyz))!;
            if (ChromaError(best.Xyz) < Hypot(whiteXy.X - ProfileWhite.XY.X, whiteXy.Y - ProfileWhite.XY.Y))
            {
                balancedPeak = best.Xyz[1];
                targetCodes = best.Rgb.ToArray();
            }
        }

        double shoulderCode = neutral.Where(p => p.Y >= measuredPeak * 0.90).Min(p => p.Code);
        double transitionEnd = Math.Min(balancedPeak, PqToNits(shoulderCode));
        double transitionStart = transitionEnd * 0.80;
        int entries = luts[0].Length;
        for (int channel = 0; channel < 3; channel++)
        {
            double gain = neutralGains[channel];
            double anchor = Sample(luts[channel], NitsToPq(transitionStart * gain));
            double target = Math.Max(anchor, targetCodes[channel]);
            var updated = new double[entries];
            for (int index = 0; index < entries; index++)
            {
                double old = luts[channel][index];
                double position = index / (double)(entries - 1);
                double sourceNits = PqToNits(position) / gain;
                if (sourceNits <= transitionStart) { updated[index] = old; continue; }
                double weight = Smoothstep((sourceNits - transitionStart) / Math.Max(transitionEnd - transitionStart, 1e-9));
                updated[index] = anchor * (1.0 - weight) + target * weight;
            }
            updated = IsotonicCurve(updated);
            updated[0] = 0.0;
            luts[channel] = updated;
        }
        return balancedPeak;
    }

    /// <summary>The measured neutral ladder (median per code, non-decreasing from black) for luminance inversion.</summary>
    private static List<(double Code, double Y)> NeutralLadder(IReadOnlyList<Mhc2Row> rows, double blackY, int digits)
    {
        var grouped = new Dictionary<double, List<double>>();
        foreach (var row in rows)
        {
            if (!row.IsNeutral) continue;
            double key = Math.Round(row.Code, digits, MidpointRounding.ToEven);
            if (!grouped.TryGetValue(key, out var list)) grouped[key] = list = [];
            list.Add(row.Xyz[1]);
        }
        var neutral = new List<(double, double)>();
        double previous = Math.Max(0.0, blackY);
        foreach (var code in grouped.Keys.OrderBy(k => k))
        {
            previous = Math.Max(previous, Median(grouped[code]));
            neutral.Add((code, previous));
        }
        return neutral;
    }

    /// <summary>The neutral code that reached a luminance on the ladder, interpolated in PQ.</summary>
    private static double InvertNeutralLuminance(List<(double Code, double Y)> neutral, double target)
    {
        target = Math.Max(neutral[0].Y, Math.Min(neutral[^1].Y, target));
        for (int index = 1; index < neutral.Count; index++)
        {
            var (code0, y0) = neutral[index - 1];
            var (code1, y1) = neutral[index];
            if (target <= y1 + 1e-9)
            {
                if (y1 <= y0 + 1e-9) return code0;
                double p0 = NitsToPq(y0), p1 = NitsToPq(y1), pt = NitsToPq(target);
                if (p1 <= p0 + 1e-12) return code0;
                return code0 + (pt - p0) * (code1 - code0) / (p1 - p0);
            }
        }
        return neutral[^1].Code;
    }

    /// <summary>Puts the modeled RGB balance on the directly measured neutral PQ curve of the active path.</summary>
    public static void ApplyActiveNeutralLuminance(double[][] luts, IReadOnlyList<Mhc2Row> rows, Mhc2Row black, Mhc2Row[] primaries, double[] neutralGains, double calibratedPeak)
    {
        RequireCurves(luts, neutralGains, "Active HDR MHC2 luminance correction has invalid calibration data");
        var neutral = NeutralLadder(rows, black.Xyz[1], 7);
        if (neutral.Count < 9 || neutral[0].Code > 0.002 || neutral[^1].Code < 0.998) throw new IccProfileException("Active HDR MHC2 luminance correction requires a full neutral ramp");
        var axisSamples = Enumerable.Range(0, 3).Select(c => MonotonicChannelSamples(rows, black, primaries[c], c)).ToArray();
        double blackY = Math.Max(0.0, black.Xyz[1]);
        var axisY = primaries.Select(p => Math.Max(0.0, p.Xyz[1] - blackY)).ToArray();
        int entries = luts[0].Length;
        var original = Copy(luts);
        var updated = new double[3][];
        double peak = Math.Max(calibratedPeak, blackY + 0.0001);
        for (int channel = 0; channel < 3; channel++)
        {
            updated[channel] = new double[entries];
            double gain = neutralGains[channel];
            for (int index = 0; index < entries; index++)
            {
                double curveInput = index / (double)(entries - 1);
                double sourceNits = PqToNits(curveInput) / gain;
                var outputs = new double[3];
                for (int other = 0; other < 3; other++) outputs[other] = Sample(original[other], NitsToPq(sourceNits * neutralGains[other]));
                double meanOutput = (outputs[0] + outputs[1] + outputs[2]) / 3.0;
                var offsets = outputs.Select(v => v - meanOutput).ToArray();
                double targetY = Math.Min(sourceNits, peak);
                double @base = InvertNeutralLuminance(neutral, targetY);
                for (int iteration = 0; iteration < 3; iteration++)
                {
                    double deltaY = 0.0;
                    for (int other = 0; other < 3; other++)
                    {
                        double shifted = Clamp01(@base + offsets[other]);
                        deltaY += axisY[other] * (SampleChannelResponse(axisSamples[other], shifted) - SampleChannelResponse(axisSamples[other], @base));
                    }
                    @base = InvertNeutralLuminance(neutral, Math.Max(blackY, targetY - deltaY));
                }
                double corrected = Clamp01(@base + offsets[channel]);
                double weight = 1.0 - Smoothstep((targetY / peak - 0.65) / 0.25);
                updated[channel][index] = original[channel][index] * (1.0 - weight) + corrected * weight;
            }
        }
        for (int index = 0; index < entries; index++)
        {
            double curveInput = index / (double)(entries - 1);
            double sourceNits = PqToNits(curveInput);
            double targetY = Math.Min(sourceNits, peak);
            double weight = 1.0 - Smoothstep((targetY / peak - 0.65) / 0.25);
            if (weight <= 0.0) continue;
            var drives = Enumerable.Range(0, 3).Select(c => NitsToPq(PqToNits(updated[c][index]) * neutralGains[c])).ToArray();
            double delta = (InvertNeutralLuminance(neutral, Math.Max(blackY, targetY)) - (drives[0] + drives[1] + drives[2]) / 3.0) * weight;
            if (Math.Abs(delta) < 1e-6) continue;
            for (int channel = 0; channel < 3; channel++)
            {
                double shifted = Clamp01(drives[channel] + delta);
                updated[channel][index] = Clamp01(NitsToPq(PqToNits(shifted) / neutralGains[channel]));
            }
        }
        for (int channel = 0; channel < 3; channel++)
        {
            var curve = IsotonicCurve(updated[channel]);
            curve[0] = 0.0;
            luts[channel] = curve;
        }
    }

    // ---- Shadow probes ----

    /// <summary>The "ICC MHC2 Shadow Jacobian code CÂ±" rows grouped by code (the last row of a name wins).</summary>
    public static Dictionary<int, Dictionary<string, Mhc2Row>> ShadowProbeGroups(IReadOnlyList<Mhc2Row> rows, string label = "ICC MHC2 Shadow")
    {
        var pattern = label == "ICC MHC2 Shadow" ? ShadowProbe : new Regex("^" + Regex.Escape(label) + @" Jacobian (\d+) ([RGB])([+-])$", RegexOptions.CultureInvariant);
        var groups = new Dictionary<int, Dictionary<string, Mhc2Row>>();
        foreach (var row in rows)
        {
            var match = pattern.Match(row.Name);
            if (!match.Success) continue;
            int code = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!groups.TryGetValue(code, out var group)) groups[code] = group = [];
            group[match.Groups[2].Value + match.Groups[3].Value] = row;
        }
        return groups;
    }

    private static readonly Regex ActiveGrey = new(@"^ICC MHC2 Active Grey (\d+)$", RegexOptions.CultureInvariant);

    /// <summary>The named active grey-ladder rows by code; the last row of a code wins.</summary>
    public static SortedDictionary<int, Mhc2Row> ActiveGreyRows(IReadOnlyList<Mhc2Row> rows)
    {
        var greys = new SortedDictionary<int, Mhc2Row>();
        foreach (var row in rows)
        {
            var match = ActiveGrey.Match(row.Name);
            if (!match.Success) continue;
            if (row.Xyz is not { Length: 3 } || row.Rgb is not { Length: 3 } || !AllFinite(row.Xyz) || !AllFinite(row.Rgb)) continue;
            greys[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)] = row;
        }
        return greys;
    }

    private static bool CompleteShadowProbes(Dictionary<string, Mhc2Row>? probes) =>
        probes is { Count: > 0 } && "RGB".All(ch => probes.ContainsKey(ch + "-") && probes.ContainsKey(ch + "+"));

    private sealed record ShadowJacobian(double[][] Jacobian, double[] CenterXyz, double[] CenterCode, double InputMax);

    private static ShadowJacobian? ShadowProbeJacobian(Dictionary<string, Mhc2Row>? probes)
    {
        if (!CompleteShadowProbes(probes)) return null;
        var midpoints = new List<double[]>();
        var columns = new List<double[]>();
        for (int c = 0; c < 3; c++)
        {
            string channel = "RGB"[c].ToString();
            var low = probes![channel + "-"];
            var high = probes[channel + "+"];
            double span = high.Rgb[c] - low.Rgb[c];
            if (span <= 1e-9) return null;
            midpoints.Add(Enumerable.Range(0, 3).Select(a => 0.5 * (low.Xyz[a] + high.Xyz[a])).ToArray());
            columns.Add(Enumerable.Range(0, 3).Select(a => (high.Xyz[a] - low.Xyz[a]) / span).ToArray());
        }
        var center = Enumerable.Range(0, 3).Select(a => (midpoints[0][a] + midpoints[1][a] + midpoints[2][a]) / 3.0).ToArray();
        var jacobian = new double[3][];
        for (int a = 0; a < 3; a++) jacobian[a] = [columns[0][a], columns[1][a], columns[2][a]];
        var centerCode = Enumerable.Range(0, 3).Select(c => 0.5 * (probes!["RGB"[c] + "-"].Rgb[c] + probes["RGB"[c] + "+"].Rgb[c])).ToArray();
        double inputMax = probes!["R+"].InputMax;
        if (inputMax <= 1e-9) return null;
        return new ShadowJacobian(jacobian, center, centerCode, inputMax);
    }

    /// <summary>Solves D65 chromaticity at the measured luminance into a pure-chroma LUT delta, or null.</summary>
    private static double[]? ShadowChromaLutDelta(double[] centerXyz, double[] centerCode, double[][] jacobian, double sourceCode, double[][] luts, double[] neutralGains)
    {
        double centerY = centerXyz[1];
        if (centerY <= 1e-9) return null;
        double total = centerXyz[0] + centerXyz[1] + centerXyz[2];
        if (total <= 1e-9) return null;
        double error = Hypot(centerXyz[0] / total - ProfileWhite.XY.X, centerXyz[1] / total - ProfileWhite.XY.Y);
        if (error <= ShadowChromaDeadband) return null;
        var delta = MatVec(MatInv(jacobian), [centerY * TargetUnit[0] - centerXyz[0], centerY * TargetUnit[1] - centerXyz[1], centerY * TargetUnit[2] - centerXyz[2]]);
        if (!AllFinite(delta)) return null;
        var targetCodes = Enumerable.Range(0, 3).Select(c => Math.Max(centerCode[c] - 0.03, Math.Min(centerCode[c] + 0.03, centerCode[c] + delta[c]))).ToArray();
        double sourceNits = PqToNits(sourceCode);
        var current = Enumerable.Range(0, 3).Select(c => Sample(luts[c], NitsToPq(sourceNits * neutralGains[c]))).ToArray();
        var raw = Enumerable.Range(0, 3).Select(c => targetCodes[c] - current[c]).ToArray();
        var shifts = new double[3];
        for (int c = 0; c < 3; c++)
        {
            double before = NitsToPq(PqToNits(current[c]) * neutralGains[c]);
            double after = NitsToPq(PqToNits(Clamp01(current[c] + raw[c])) * neutralGains[c]);
            shifts[c] = after - before;
        }
        double meanShift = (shifts[0] + shifts[1] + shifts[2]) / 3.0;
        var adjusted = new double[3];
        for (int c = 0; c < 3; c++)
        {
            double before = NitsToPq(PqToNits(current[c]) * neutralGains[c]);
            double wanted = Clamp01(before + shifts[c] - meanShift);
            adjusted[c] = NitsToPq(PqToNits(wanted) / neutralGains[c]) - current[c];
        }
        return adjusted;
    }

    private static List<(double Source, double[] Delta)> BorrowedShadowGreyAnchors(double[][] luts, IReadOnlyList<Mhc2Row> rows, double[] neutralGains,
        SortedDictionary<int, (double[][] Jacobian, double Source)> probed, Dictionary<int, Dictionary<string, Mhc2Row>> groups)
    {
        if (probed.Count == 0) return [];
        int lowestProbed = probed.Keys.Min();
        var anchors = new List<(double, double[])>();
        foreach (var (code, row) in ActiveGreyRows(rows))
        {
            if (code >= lowestProbed) continue;
            if (CompleteShadowProbes(groups.GetValueOrDefault(code))) continue;
            double inputMax = row.InputMax;
            if (inputMax <= 1e-9) continue;
            var measured = row.Xyz;
            if (measured is not { Length: 3 } || !double.IsFinite(measured[1]) || measured[1] < BorrowedGreyMinNits) continue;
            int nearest = probed.Keys.OrderBy(candidate => Math.Abs(candidate - code)).ThenBy(candidate => candidate).First();
            double sourceCode = code / inputMax;
            var delta = ShadowChromaLutDelta(row.Xyz.ToArray(), row.Rgb.ToArray(), probed[nearest].Jacobian, sourceCode, luts, neutralGains);
            if (delta is not null) anchors.Add((sourceCode, delta));
        }
        return anchors;
    }

    /// <summary>Adds smoothly interpolated RGB deltas (zero at start and end) to MHC2 or B2A curves.</summary>
    private static bool ApplyInterpolatedLutAnchors(double[][] luts, List<(double Source, double[] Delta)> anchors, double[] neutralGains, double start, double end)
    {
        if (anchors.Count == 0) return false;
        var points = new List<(double X, double[] V)> { (start, [0.0, 0.0, 0.0]) };
        points.AddRange(anchors);
        points.Add((end, [0.0, 0.0, 0.0]));
        ApplyPointCorrection(luts, neutralGains, (source, channel) => Interpolate(points, source, channel, smooth: true));
        return true;
    }

    private static double Interpolate(List<(double X, double[] V)> points, double source, int channel, bool smooth)
    {
        if (source <= points[0].X || source >= points[^1].X) return 0.0;
        for (int index = 1; index < points.Count; index++)
        {
            var (x0, v0) = points[index - 1];
            var (x1, v1) = points[index];
            if (source <= x1)
            {
                double fraction = x1 <= x0 ? 0.0 : (source - x0) / (x1 - x0);
                double weight = smooth ? Smoothstep(fraction) : fraction;
                return v0[channel] * (1.0 - weight) + v1[channel] * weight;
            }
        }
        return 0.0;
    }

    /// <summary>Adds a correction of each curve entry's source code, then restores monotonicity.</summary>
    private static void ApplyPointCorrection(double[][] luts, double[] neutralGains, Func<double, int, double> correction)
    {
        int entries = luts[0].Length;
        for (int channel = 0; channel < 3; channel++)
        {
            double gain = neutralGains[channel];
            var updated = new double[entries];
            for (int index = 0; index < entries; index++)
            {
                double curveInput = index / (double)(entries - 1);
                double source = NitsToPq(PqToNits(curveInput) / gain);
                updated[index] = Clamp01(luts[channel][index] + correction(source, channel));
            }
            updated = IsotonicCurve(updated);
            updated[0] = 0.0;
            luts[channel] = updated;
        }
    }

    private static SortedDictionary<int, (double[][] Jacobian, double Source)> ProbedJacobians(Dictionary<int, Dictionary<string, Mhc2Row>> groups, List<(double, double[])>? anchors, double[][] luts, double[] gains)
    {
        var probed = new SortedDictionary<int, (double[][], double)>();
        foreach (var code in groups.Keys.OrderBy(k => k))
        {
            var built = ShadowProbeJacobian(groups[code]);
            if (built is null) continue;
            double source = code / built.InputMax;
            probed[code] = (built.Jacobian, source);
            if (anchors is not null)
            {
                var delta = ShadowChromaLutDelta(built.CenterXyz, built.CenterCode, built.Jacobian, source, luts, gains);
                if (delta is not null) anchors.Add((source, delta));
            }
        }
        return probed;
    }

    /// <summary>Closes measured shadow RGB residuals with the local active-path probes.</summary>
    public static bool ApplyActiveShadowJacobians(double[][] luts, IReadOnlyList<Mhc2Row> rows, double[] neutralGains, double calibratedPeak)
    {
        var groups = ShadowProbeGroups(rows);
        var anchors = new List<(double Source, double[] Delta)>();
        var probed = ProbedJacobians(groups, anchors, luts, neutralGains);
        var borrowed = BorrowedShadowGreyAnchors(luts, rows, neutralGains, probed, groups);
        if (borrowed.Count > 0)
        {
            anchors.AddRange(borrowed);
            double lowest = probed[probed.Keys.Min()].Source;
            if (!anchors.Any(a => Math.Abs(a.Source - lowest) <= 1e-12)) anchors.Add((lowest, [0.0, 0.0, 0.0]));
        }
        anchors = anchors.OrderBy(a => a.Source).ToList();
        if (anchors.Count == 0) return false;
        double start = Math.Max(0.0, anchors[0].Source - 0.04);
        double end = Math.Min(1.0, anchors[^1].Source + 0.07);
        return ApplyInterpolatedLutAnchors(luts, anchors, neutralGains, start, end);
    }

    /// <summary>Applies only the borrowed grey-ladder chroma anchors below the first probed code.</summary>
    public static bool ApplyBorrowedShadowGreys(double[][] luts, IReadOnlyList<Mhc2Row> rows, double[] neutralGains)
    {
        if (!UsableCurves(luts, neutralGains)) return false;
        var groups = ShadowProbeGroups(rows);
        var probed = ProbedJacobians(groups, null, luts, neutralGains);
        var borrowed = BorrowedShadowGreyAnchors(luts, rows, neutralGains, probed, groups);
        if (borrowed.Count == 0) return false;
        double start = Math.Max(0.0, borrowed[0].Source - 0.04);
        double end = probed[probed.Keys.Min()].Source;
        return ApplyInterpolatedLutAnchors(luts, borrowed, neutralGains, start, end);
    }

    /// <summary>Closes the residual measured through the provisional MHC2 profile ("label Feedback code" rows).</summary>
    public static bool ApplyActiveShadowFeedback(double[][] luts, IReadOnlyList<Mhc2Row> rows, double[] neutralGains, double calibratedPeak,
        double damping = 0.5, string label = "ICC MHC2 Shadow", Func<double, double[], double[]>? outputMapper = null)
    {
        var groups = new Dictionary<int, Dictionary<string, Mhc2Row>>();
        var feedback = new Dictionary<int, Mhc2Row>();
        var probePattern = new Regex("^" + Regex.Escape(label) + @" Jacobian (\d+) ([RGB])([+-])$", RegexOptions.CultureInvariant);
        var feedbackPattern = new Regex("^" + Regex.Escape(label) + @" Feedback (\d+)$", RegexOptions.CultureInvariant);
        foreach (var row in rows)
        {
            var match = probePattern.Match(row.Name);
            if (match.Success)
            {
                int code = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                if (!groups.TryGetValue(code, out var group)) groups[code] = group = [];
                group[match.Groups[2].Value + match.Groups[3].Value] = row;
                continue;
            }
            match = feedbackPattern.Match(row.Name);
            if (match.Success) feedback[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)] = row;
        }
        var anchors = new List<(double X, double[] V)>();
        foreach (var code in groups.Keys.Intersect(feedback.Keys).OrderBy(k => k))
        {
            var probes = groups[code];
            if (!CompleteShadowProbes(probes)) continue;
            var columns = new List<double[]>();
            for (int c = 0; c < 3; c++)
            {
                string channel = "RGB"[c].ToString();
                var low = probes[channel + "-"];
                var high = probes[channel + "+"];
                double span = high.Rgb[c] - low.Rgb[c];
                if (span <= 1e-9) break;
                columns.Add(Enumerable.Range(0, 3).Select(a => (high.Xyz[a] - low.Xyz[a]) / span).ToArray());
            }
            if (columns.Count != 3) continue;
            var jacobian = new double[3][];
            for (int a = 0; a < 3; a++) jacobian[a] = [columns[0][a], columns[1][a], columns[2][a]];
            var inverse = MatInv(jacobian);
            double norm = Enumerable.Range(0, 3).Max(col => Math.Abs(jacobian[0][col]) + Math.Abs(jacobian[1][col]) + Math.Abs(jacobian[2][col]));
            double inverseNorm = Enumerable.Range(0, 3).Max(col => Math.Abs(inverse[0][col]) + Math.Abs(inverse[1][col]) + Math.Abs(inverse[2][col]));
            if (norm * inverseNorm > 50.0) continue;
            double source = code / (double)probes["R+"].InputMax;
            double targetY = Math.Min(PqToNits(source), calibratedPeak);
            var measured = feedback[code].Xyz;
            var delta = MatVec(inverse, [targetY * TargetUnit[0] - measured[0], targetY * TargetUnit[1] - measured[1], targetY * TargetUnit[2] - measured[2]]);
            anchors.Add((source, delta.Select(v => Math.Max(-0.02, Math.Min(0.02, v * damping))).ToArray()));
        }
        if (anchors.Count == 0) return false;
        double start = Math.Max(0.0, anchors[0].X - 0.04);
        double end = Math.Min(1.0, anchors[^1].X + 0.07);
        var points = new List<(double X, double[] V)> { (start, [0.0, 0.0, 0.0]) };
        points.AddRange(anchors);
        points.Add((end, [0.0, 0.0, 0.0]));
        double[] CorrectionVector(double source)
        {
            if (source <= points[0].X || source >= points[^1].X) return [0.0, 0.0, 0.0];
            for (int index = 1; index < points.Count; index++)
            {
                var (x0, v0) = points[index - 1];
                var (x1, v1) = points[index];
                if (source <= x1)
                {
                    double fraction = x1 <= x0 ? 0.0 : (source - x0) / (x1 - x0);
                    double weight = Smoothstep(fraction);
                    var correction = Enumerable.Range(0, 3).Select(c => v0[c] * (1.0 - weight) + v1[c] * weight).ToArray();
                    return outputMapper is null ? correction : outputMapper(source, correction);
                }
            }
            return [0.0, 0.0, 0.0];
        }
        ApplyPointCorrection(luts, neutralGains, (source, channel) => CorrectionVector(source)[channel]);
        return true;
    }

    // ---- Profile curve feedback ----

    /// <summary>Whether a feedback code needed a correction, whether one was accepted, and its predicted chroma error.</summary>
    public sealed record CurveFeedbackDiagnostic(bool Needed, bool Accepted, double PredictedChromaError);

    /// <summary>
    /// Bounded corrections chosen inside the measured response hull of the "label Base/RÂ±/GÂ±/BÂ± code"
    /// profile-variant readings (a convex combination of Base and the six signed probes).
    /// </summary>
    public static List<(double Source, double[] Delta)> CurveFeedbackAnchors(IReadOnlyList<Mhc2Row> rows, string label, double calibratedPeak,
        out Dictionary<int, CurveFeedbackDiagnostic> diagnostics, double probeDelta = CurveFeedbackDelta, IReadOnlyList<int>? codes = null)
    {
        diagnostics = [];
        var anchors = new List<(double, double[])>();
        if (!double.IsFinite(probeDelta) || probeDelta <= 1e-6) return anchors;
        var byName = new Dictionary<string, Mhc2Row>(StringComparer.Ordinal);
        foreach (var row in rows) byName[row.Name] = row;

        static double ErrorMetric(double[] xyz, double targetY)
        {
            double total = xyz[0] + xyz[1] + xyz[2];
            if (total <= 1e-9 || xyz[1] <= 1e-9 || targetY <= 1e-9) return double.PositiveInfinity;
            double chroma = Hypot(xyz[0] / total - ProfileWhite.XY.X, xyz[1] / total - ProfileWhite.XY.Y) / 0.0015;
            double luminance = Math.Abs(Math.Log(xyz[1] / targetY)) / 0.04;
            return chroma + luminance;
        }

        var weights = Enumerable.Range(-24, 49).Select(v => v / 24.0).ToArray();
        string[] keys = ["base", "R+", "G+", "B+", "R-", "G-", "B-"];
        foreach (var code in codes is { Count: > 0 } ? codes : CurveFeedbackCodes)
        {
            var names = keys.ToDictionary(k => k, k => string.Create(CultureInfo.InvariantCulture, $"{label} {(k == "base" ? "Base" : k)} {code}"));
            if (names.Values.Any(n => !byName.ContainsKey(n))) continue;
            var measured = names.ToDictionary(p => p.Key, p => byName[p.Value].Xyz);
            var @base = measured["base"];
            double source = code / 1023.0;
            double targetY = Math.Min(PqToNits(source), calibratedPeak);
            if (!AllFinite(@base) || @base[1] < targetY * 0.50 || @base[1] > targetY * 1.60) continue;
            double baseTotal = @base[0] + @base[1] + @base[2];
            if (baseTotal <= 1e-9) continue;
            double chromaError = Hypot(@base[0] / baseTotal - ProfileWhite.XY.X, @base[1] / baseTotal - ProfileWhite.XY.Y);
            double luminanceError = Math.Abs(@base[1] / targetY - 1.0);
            if (chromaError < 0.0007 && luminanceError < 0.02)
            {
                diagnostics[code] = new CurveFeedbackDiagnostic(false, true, chromaError);
                continue;
            }
            bool valid = true;
            var responses = new Dictionary<string, double[]>();
            foreach (var channel in new[] { "R", "G", "B" })
            {
                var low = measured[channel + "-"];
                var high = measured[channel + "+"];
                if (!AllFinite(low) || !AllFinite(high) || Math.Min(low[1], high[1]) < @base[1] * 0.65 || Math.Max(low[1], high[1]) > @base[1] * 1.35)
                {
                    valid = false;
                    break;
                }
                responses[channel + "-"] = Enumerable.Range(0, 3).Select(a => low[a] - @base[a]).ToArray();
                responses[channel + "+"] = Enumerable.Range(0, 3).Select(a => high[a] - @base[a]).ToArray();
                if (responses[channel + "-"].Concat(responses[channel + "+"]).Max(Math.Abs) < Math.Max(1e-5, @base[1] * 0.02))
                {
                    valid = false;
                    break;
                }
            }
            if (!valid) continue;
            double currentError = ErrorMetric(@base, targetY);
            double currentLuminanceError = Math.Abs(Math.Log(@base[1] / targetY));
            (double Error, double WeightSum, double[] Delta, double[] Predicted)? best = null;
            var predicted = new double[3];
            foreach (var red in weights)
            {
                foreach (var green in weights)
                {
                    foreach (var blue in weights)
                    {
                        double weightSum = Math.Abs(red) + Math.Abs(green) + Math.Abs(blue);
                        if (weightSum <= 1e-12 || weightSum > 1.0 + 1e-12) continue;
                        predicted[0] = @base[0]; predicted[1] = @base[1]; predicted[2] = @base[2];
                        Accumulate("R", red);
                        Accumulate("G", green);
                        Accumulate("B", blue);
                        double predictedError = ErrorMetric(predicted, targetY);
                        double predictedLuminanceError = predicted[1] > 1e-9 ? Math.Abs(Math.Log(predicted[1] / targetY)) : double.PositiveInfinity;
                        if (predicted[1] < targetY * 0.65 || predicted[1] > targetY * 1.35 || predictedLuminanceError > currentLuminanceError + 0.03) continue;
                        if (best is null || predictedError < best.Value.Error || (predictedError == best.Value.Error && weightSum < best.Value.WeightSum))
                        {
                            best = (predictedError, weightSum, [red * probeDelta, green * probeDelta, blue * probeDelta], predicted.ToArray());
                        }

                        void Accumulate(string channel, double weight)
                        {
                            if (Math.Abs(weight) <= 1e-12) return;
                            var response = responses[channel + (weight > 0 ? "+" : "-")];
                            for (int axis = 0; axis < 3; axis++) predicted[axis] += Math.Abs(weight) * response[axis];
                        }
                    }
                }
            }
            bool accepted = best is not null && best.Value.Error < currentError * 0.98 && best.Value.Delta.Max(Math.Abs) >= 0.00015;
            double predictedChroma = double.PositiveInfinity;
            if (best is not null)
            {
                var p = best.Value.Predicted;
                double total = p[0] + p[1] + p[2];
                if (total > 1e-9) predictedChroma = Hypot(p[0] / total - ProfileWhite.XY.X, p[1] / total - ProfileWhite.XY.Y);
            }
            diagnostics[code] = new CurveFeedbackDiagnostic(true, accepted, predictedChroma);
            if (accepted) anchors.Add((source, best!.Value.Delta));
        }
        return anchors;
    }

    /// <summary>Rejects a stale baseline that one measured response hull cannot close.</summary>
    public static void ValidateCurveFeedbackRecoverable(IReadOnlyList<Mhc2Row> rows, string label, double calibratedPeak)
    {
        CurveFeedbackAnchors(rows, label, calibratedPeak, out var diagnostics);
        var bad = CurveFeedbackCodes.Where(code => !diagnostics.TryGetValue(code, out var d) || (d.Needed && (!d.Accepted || d.PredictedChromaError > 0.006))).ToList();
        if (bad.Count > 0)
        {
            throw new IccProfileException($"{label} baseline is outside its measured correction hull at codes {string.Join(", ", bad.Select(c => c.ToString(CultureInfo.InvariantCulture)))}. Remeasure the active profile path instead of reusing stale feedback.");
        }
    }

    /// <summary>The names of every profile-variant reading a final build consumes.</summary>
    public static IReadOnlySet<string> RequiredCurveFeedbackNames()
    {
        string[] variants = ["Base", "R+", "G+", "B+", "R-", "G-", "B-"];
        var required = new HashSet<string>(StringComparer.Ordinal);
        foreach (var label in new[] { "ICC MHC2 Curve Feedback", "ICC cLUT Curve Feedback" })
        {
            foreach (var variant in variants) foreach (var code in CurveFeedbackCodes) required.Add(string.Create(CultureInfo.InvariantCulture, $"{label} {variant} {code}"));
        }
        foreach (var variant in variants) foreach (var code in ClutFeedbackCodes) required.Add(string.Create(CultureInfo.InvariantCulture, $"ICC cLUT Curve Feedback {variant} {code}"));
        foreach (var variant in new[] { "Base", "R+", "G+", "B+" }) required.Add("ICC MHC2 Final Feedback " + variant);
        return required;
    }

    /// <summary>Requires every measured profile variant the final build consumes.</summary>
    public static void ValidateCurveFeedbackComplete(IReadOnlyList<Mhc2Row> rows)
    {
        var names = rows.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        if (!RequiredCurveFeedbackNames().All(names.Contains))
        {
            throw new IccProfileException("Final HDR MHC2 build requires the complete measured MHC2 and cLUT curve-feedback set");
        }
    }

    /// <summary>Applies the independently validated profile-variant corrections of a feedback label.</summary>
    public static bool ApplyProfileCurveFeedback(double[][] luts, IReadOnlyList<Mhc2Row> rows, double[] neutralGains, double calibratedPeak, string label,
        double probeDelta = CurveFeedbackDelta, IReadOnlyList<int>? codes = null, bool holdTop = false)
    {
        if (!UsableCurves(luts, neutralGains)) return false;
        var anchors = CurveFeedbackAnchors(rows, label, calibratedPeak, out _, probeDelta, codes);
        if (anchors.Count == 0) return false;
        double start = Math.Max(0.0, anchors[0].Source - 0.035);
        var points = new List<(double X, double[] V)> { (start, [0.0, 0.0, 0.0]) };
        points.AddRange(anchors);
        if (holdTop) points.Add((1.0, anchors[^1].Delta.ToArray()));
        else points.Add((Math.Min(1.0, anchors[^1].Source + 0.055), [0.0, 0.0, 0.0]));
        ApplyPointCorrection(luts, neutralGains, (source, channel) => Interpolate(points, source, channel, smooth: true));
        return true;
    }

    /// <summary>Closes peak white from the three measured final-feedback profile variants.</summary>
    public static bool ApplyFinalPeakFeedback(double[][] luts, IReadOnlyList<Mhc2Row> rows, double[] neutralGains, double calibratedPeak, double probeDelta = PeakFeedbackDelta)
    {
        if (luts.Length != 3 || luts.Select(c => c.Length).Distinct().Count() != 1 || luts[0].Length < 2) return false;
        var names = new Dictionary<string, string>
        {
            ["base"] = "ICC MHC2 Final Feedback Base",
            ["R"] = "ICC MHC2 Final Feedback R+",
            ["G"] = "ICC MHC2 Final Feedback G+",
            ["B"] = "ICC MHC2 Final Feedback B+",
        };
        var measured = new Dictionary<string, Mhc2Row>();
        foreach (var row in rows) foreach (var (key, name) in names) if (row.Name == name) measured[key] = row;
        if (names.Keys.Any(k => !measured.ContainsKey(k))) return false;
        if (!double.IsFinite(probeDelta) || probeDelta <= 1e-6) return false;
        var @base = measured["base"].Xyz;
        if (@base[1] <= 1e-9 || !AllFinite(@base)) return false;
        double baseTotal = @base[0] + @base[1] + @base[2];
        if (baseTotal <= 1e-9) return false;
        (double X, double Y) baseXy = (@base[0] / baseTotal, @base[1] / baseTotal);
        if (Hypot(baseXy.X - ProfileWhite.XY.X, baseXy.Y - ProfileWhite.XY.Y) < 0.0005) return false;
        foreach (var channel in new[] { "R", "G", "B" })
        {
            var probe = measured[channel].Xyz;
            if (!AllFinite(probe) || probe[1] < @base[1] * 0.75 || probe[1] > @base[1] * 1.25) return false;
            double probeTotal = probe[0] + probe[1] + probe[2];
            if (probeTotal <= 1e-9) return false;
            double distance = Hypot(probe[0] / probeTotal - baseXy.X, probe[1] / probeTotal - baseXy.Y);
            if (distance < 0.00025 || distance > 0.05) return false;
        }
        var columns = new[] { "R", "G", "B" }.Select(ch => Enumerable.Range(0, 3).Select(a => (measured[ch].Xyz[a] - @base[a]) / probeDelta).ToArray()).ToArray();
        var jacobian = new double[3][];
        for (int a = 0; a < 3; a++) jacobian[a] = [columns[0][a], columns[1][a], columns[2][a]];
        var inverse = TryInverse(jacobian, 1e-9);
        if (inverse is null) return false;
        var delta = MatVec(inverse, [@base[1] * TargetUnit[0] - @base[0], @base[1] * TargetUnit[1] - @base[1], @base[1] * TargetUnit[2] - @base[2]]);
        if (!AllFinite(delta)) return false;
        double weakest = delta.Min();
        delta = delta.Select(v => Math.Max(0.0, (v - weakest) * 0.9)).ToArray();
        double largest = delta.Max();
        if (largest < 0.00025) return false;
        if (largest > 0.035)
        {
            double scale = 0.035 / largest;
            delta = delta.Select(v => v * scale).ToArray();
        }
        var predicted = Enumerable.Range(0, 3).Select(a => @base[a] + (jacobian[a][0] * delta[0] + jacobian[a][1] * delta[1] + jacobian[a][2] * delta[2])).ToArray();
        double predictedTotal = predicted[0] + predicted[1] + predicted[2];
        if (predictedTotal <= 1e-9 || predicted[1] <= 1e-9) return false;
        double currentDistance = Hypot(baseXy.X - ProfileWhite.XY.X, baseXy.Y - ProfileWhite.XY.Y);
        double predictedDistance = Hypot(predicted[0] / predictedTotal - ProfileWhite.XY.X, predicted[1] / predictedTotal - ProfileWhite.XY.Y);
        if (predictedDistance >= currentDistance * 0.92 || predicted[1] < @base[1] * 0.95 || predicted[1] > @base[1] * 1.05) return false;

        var neutral = rows.Where(r => r.IsNeutral).Select(r => (Code: r.Code, Y: r.Xyz[1])).OrderBy(p => p.Code).ThenBy(p => p.Y).ToList();
        double measuredPeak = neutral.Count > 0 ? neutral.Max(p => p.Y) : Math.Max(calibratedPeak, 0.0001);
        double shoulder = 0.75;
        foreach (var (code, value) in neutral) if (value >= measuredPeak * 0.80) { shoulder = code; break; }
        double transitionEnd = Math.Max(0.55, Math.Min(0.98, shoulder));
        double transitionStart = Math.Max(0.0, transitionEnd - 0.05);
        int entries = luts[0].Length;
        for (int channel = 0; channel < 3; channel++)
        {
            double gain = neutralGains.Length == 3 && neutralGains[channel] > 1e-6 ? neutralGains[channel] : 1.0;
            var updated = new double[entries];
            for (int index = 0; index < entries; index++)
            {
                double position = index / (double)(entries - 1);
                double source = NitsToPq(PqToNits(position) / gain);
                double weight = Smoothstep((source - transitionStart) / Math.Max(transitionEnd - transitionStart, 1e-6));
                updated[index] = Clamp01(luts[channel][index] + delta[channel] * weight);
            }
            updated = IsotonicCurve(updated);
            updated[0] = 0.0;
            luts[channel] = updated;
        }
        return true;
    }

    /// <summary>
    /// Fits MHC2 for the measured active Windows path from the finished profile and the active rows,
    /// leaving the raw cLUT untouched.
    /// </summary>
    public static Mhc2Payload FromActiveProfile(byte[] profile, IReadOnlyList<Mhc2Row> rows, Mhc2Summary s)
    {
        var fitRows = rows.Where(r => !IsProfileResponseFeedbackName(r.Name) && !IsSentinelName(r.Name)).ToList();
        if (fitRows.Count == 0) fitRows = rows.ToList();
        var wire = WireMatrix(hdr: true);
        var seed = Payload(s, fitRows, applyCalibration: true, hdrNeutralHeadroom: true);
        var fallback = VcgtFromMhc2(seed.Matrix, seed.Luts, wire);
        var luts = ProfileAdjustmentLuts(profile, fitRows, fallback, s.Black, s.White, seed.Matrix);
        var gains = NeutralGains(seed.Matrix, wire);
        double? balancedPeak = ApplyBalancedPeakCap(luts, fitRows, s, gains);
        var payload = Payload(s, fitRows, applyCalibration: true, lutsOverride: luts, hdrNeutralHeadroom: true, calibratedPeakOverride: balancedPeak);
        luts = payload.Luts;
        gains = NeutralGains(payload.Matrix, wire);
        ApplyActiveNeutralLuminance(luts, fitRows, s.Black, s.Primaries, gains, payload.CalibratedPeak);
        ApplyActiveShadowJacobians(luts, fitRows, gains, payload.CalibratedPeak);
        ApplyActiveShadowFeedback(luts, fitRows, gains, payload.CalibratedPeak);
        return payload with { Tag = Mhc2WithAdjustmentLuts(payload.Tag, luts), Luts = luts };
    }

    /// <summary>Solves a profile-predicted exact-white residual into the final curve entries.</summary>
    public static bool ApplyProfileExactWhiteTail(double[][] luts, Func<double[], double[]> evaluate, double[][] chad, double damping = 0.5)
    {
        if (luts.Length != 3 || luts.Select(c => c.Length).Distinct().Count() != 1) throw new IccProfileException("MHC2 exact-white correction requires three equal curves");
        if (chad.Length != 3 || chad.Any(r => r.Length != 3)) throw new IccProfileException("MHC2 exact-white correction requires a chromatic-adaptation matrix");
        int start = ExactWhiteStart(luts[0].Length);
        var held = Enumerable.Range(0, 3).Select(c => Math.Max(luts[c][start - 1], luts[c][start])).ToArray();
        var actual = evaluate(held);
        if (actual.Length != 3 || !AllFinite(actual)) return false;
        var inverseChad = TryInverse(chad, 1e-9);
        if (inverseChad is null) return false;
        var raw = MatVec(inverseChad, actual);
        if (raw[1] <= 1e-9) return false;
        var target = MatVec(chad, TargetUnit.Select(c => raw[1] * c).ToArray());
        const double step = 2.0 / 1023.0;
        var jacobian = new double[3][];
        for (int a = 0; a < 3; a++) jacobian[a] = new double[3];
        for (int channel = 0; channel < 3; channel++)
        {
            var probe = held.ToArray();
            probe[channel] = Math.Min(1.0, held[channel] + step);
            if (probe[channel] <= held[channel]) return false;
            var result = evaluate(probe);
            double denominator = probe[channel] - held[channel];
            for (int axis = 0; axis < 3; axis++) jacobian[axis][channel] = (result[axis] - actual[axis]) / denominator;
        }
        var inverse = TryInverse(jacobian, 1e-9);
        if (inverse is null) return false;
        var delta = MatVec(inverse, [target[0] - actual[0], target[1] - actual[1], target[2] - actual[2]]);
        if (!AllFinite(delta)) return false;
        double floor = delta.Min();
        var raised = delta.Select(v => Math.Max(0.0, v - floor) * damping).ToArray();
        if (raised.Max() < 0.0015) return false;
        for (int channel = 0; channel < 3; channel++)
        {
            double endpoint = Math.Min(1.0, Math.Min(held[channel] + 0.035, held[channel] + raised[channel]));
            for (int index = start; index < luts[channel].Length; index++) luts[channel][index] = endpoint;
        }
        return true;
    }
}
