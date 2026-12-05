using System.Globalization;

namespace Tpgc.Calibration.Profiling;

/// <summary>The MHC2 curves derived from the fitted A2B forward model and the raw readings.</summary>
public static partial class WindowsHdrMhc2
{
    /// <summary>Index of the first bound at or above a value (from 1), and whether one was found.</summary>
    private static (int Index, bool Found) FirstAtOrAbove(IReadOnlyList<double> bounds, double value)
    {
        for (int i = 1; i < bounds.Count; i++) if (value <= bounds[i]) return (i, true);
        return (bounds.Count - 1, false);
    }

    private static double[]? Inverse9(double[] m, double tolerance = 1e-9)
    {
        double a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], i = m[8];
        double determinant = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        if (!(Math.Abs(determinant) >= tolerance)) return null;
        return
        [
            (e * i - f * h) / determinant, (c * h - b * i) / determinant, (b * f - c * e) / determinant,
            (f * g - d * i) / determinant, (a * i - c * g) / determinant, (c * d - a * f) / determinant,
            (d * h - e * g) / determinant, (b * g - a * h) / determinant, (a * e - b * d) / determinant,
        ];
    }

    private static double[] Apply9(double[] m, double[] v) =>
    [
        m[0] * v[0] + m[1] * v[1] + m[2] * v[2],
        m[3] * v[0] + m[4] * v[1] + m[5] * v[2],
        m[6] * v[0] + m[7] * v[1] + m[8] * v[2],
    ];

    private static double[] RobustXyz(List<double[]> samples)
    {
        var result = new double[3];
        for (int axis = 0; axis < 3; axis++)
        {
            var values = samples.Select(s => s[axis]).ToList();
            values.Sort();
            if (values.Count >= 4) values = values.GetRange(1, values.Count - 2);
            double total = 0;
            foreach (var v in values) total += v;
            result[axis] = total / values.Count;
        }
        return result;
    }

    private static List<(double Code, double Value)> IsotonicBlocks(IReadOnlyList<(double Code, double Value)> samples, bool floorAtZero)
    {
        var blocks = new List<(int Start, int End, double Total, double Weight)>();
        for (int index = 0; index < samples.Count; index++)
        {
            blocks.Add((index, index, samples[index].Value, 1.0));
            while (blocks.Count >= 2 && blocks[^2].Total / blocks[^2].Weight > blocks[^1].Total / blocks[^1].Weight)
            {
                var right = blocks[^1];
                var left = blocks[^2];
                blocks.RemoveRange(blocks.Count - 2, 2);
                blocks.Add((left.Start, right.End, left.Total + right.Total, left.Weight + right.Weight));
            }
        }
        var result = new List<(double, double)>(samples.Count);
        foreach (var (start, end, total, weight) in blocks)
        {
            double value = floorAtZero ? Math.Max(0.0, total / weight) : total / weight;
            for (int index = start; index <= end; index++) result.Add((samples[index].Code, value));
        }
        return result;
    }

    /// <summary>
    /// Neutral B2A output curves from the raw measured forward model: the dense neutral readings
    /// anchor luminance and the first plateau, the A2B local Jacobian supplies level-dependent white
    /// correction, and the measured primary ramps own the low-signal range.
    /// </summary>
    /// <exception cref="IccProfileException">The readings lack the dense neutral ramp, single-channel ramps or chad tag the solve needs.</exception>
    public static double[][] HdrCalibrationFromA2b(byte[] profile, IReadOnlyList<Mhc2Row> rows, int entries = 4096, bool rawMeasurementModel = false)
    {
        const string denseMessage = "HDR calibration requires dense black-to-white neutral measurements";
        var neutral = rows.Where(r => r.IsNeutral).Select(r => (Code: r.Code, Xyz: r.Xyz.ToArray())).OrderBy(n => n.Code).ToList();
        if (neutral.Count < 9 || neutral[0].Code > 0.002 || neutral[^1].Code < 0.998) throw new IccProfileException(denseMessage);
        var distinct = neutral.Select(n => Math.Round(n.Code, 4, MidpointRounding.ToEven)).Distinct().OrderBy(v => v).ToList();
        if (distinct.Count < 2) throw new IccProfileException(denseMessage);
        double largestGap = 0;
        for (int i = 1; i < distinct.Count; i++) largestGap = Math.Max(largestGap, distinct[i] - distinct[i - 1]);
        if (largestGap > 0.10) throw new IccProfileException(denseMessage);

        var grouped = new List<(double Code, List<double[]> Samples)>();
        foreach (var (code, xyz) in neutral)
        {
            if (grouped.Count > 0 && Math.Abs(grouped[^1].Code - code) < 1e-9) grouped[^1].Samples.Add(xyz);
            else grouped.Add((code, [xyz]));
        }
        var measuredNeutral = grouped.Select(g => (Code: g.Code, Xyz: RobustXyz(g.Samples))).ToList();
        var neutralCodes = measuredNeutral.Select(m => m.Code).ToArray();

        double[] MeasuredXyzAtCode(double code)
        {
            if (code <= measuredNeutral[0].Code) return measuredNeutral[0].Xyz;
            for (int anchor = 1; anchor < measuredNeutral.Count; anchor++)
            {
                var (x0, xyz0) = measuredNeutral[anchor - 1];
                var (x1, xyz1) = measuredNeutral[anchor];
                if (code <= x1)
                {
                    double fraction = x1 <= x0 ? 0.0 : (code - x0) / (x1 - x0);
                    return [xyz0[0] * (1.0 - fraction) + xyz1[0] * fraction, xyz0[1] * (1.0 - fraction) + xyz1[1] * fraction, xyz0[2] * (1.0 - fraction) + xyz1[2] * fraction];
                }
            }
            return measuredNeutral[^1].Xyz;
        }

        var responseNeutral = IsotonicBlocks(measuredNeutral.Select(m => (m.Code, m.Xyz[1])).ToList(), floorAtZero: false);
        double peak = responseNeutral.Max(r => r.Value);
        double plateauCode = responseNeutral.First(r => r.Value >= peak * 0.998).Code;

        var summary = Summarize(rows);
        var summaryBlack = summary.Black.Xyz;
        var primaries = summary.Primaries;
        var primaryAxes = new double[3][];
        for (int axis = 0; axis < 3; axis++) primaryAxes[axis] = [primaries[0].Xyz[axis] - summaryBlack[axis], primaries[1].Xyz[axis] - summaryBlack[axis], primaries[2].Xyz[axis] - summaryBlack[axis]];
        var inversePrimaryAxes = MatInv(primaryAxes);
        var absoluteSamples = new List<(double, double)>[] { [], [], [] };
        foreach (var (code, xyz) in measuredNeutral)
        {
            var response = MatVec(inversePrimaryAxes, [xyz[0] - summaryBlack[0], xyz[1] - summaryBlack[1], xyz[2] - summaryBlack[2]]);
            for (int channel = 0; channel < 3; channel++) absoluteSamples[channel].Add((code, Math.Max(0.0, response[channel])));
        }
        var absolute = absoluteSamples.Select(s => IsotonicBlocks(s, floorAtZero: true)).ToArray();
        var absoluteCodes = absolute.Select(s => s.Select(p => p.Code).ToArray()).ToArray();
        var absoluteValues = absolute.Select(s => s.Select(p => p.Value).ToArray()).ToArray();

        double InvertResponse(double[] codes, double[] responses, double target)
        {
            if (target <= responses[0]) return codes[0];
            var (index, found) = FirstAtOrAbove(responses, target);
            if (!found) return plateauCode;
            double lowerCode = codes[index - 1], lower = responses[index - 1], upper = responses[index];
            if (upper <= lower + 1e-12) return Math.Min(codes[index], plateauCode);
            double fraction = (target - lower) / (upper - lower);
            return Math.Min(lowerCode + fraction * (codes[index] - lowerCode), plateauCode);
        }

        var responseCodes = responseNeutral.Select(r => r.Code).ToArray();
        var responseValues = responseNeutral.Select(r => r.Value).ToArray();
        var evaluate = A2bEvaluator(profile);
        var chad = ReadChad(IccFile.TagMap(profile).GetValueOrDefault("chad")) ?? throw new IccProfileException("Measured HDR calibration requires the profile chromatic-adaptation matrix");
        double[] chad9 = [.. chad[0], .. chad[1], .. chad[2]];
        double whiteY = measuredNeutral.Where(m => m.Code >= 0.998).Max(m => m.Xyz[1]);
        double firstNonzeroY = measuredNeutral.Where(m => m.Xyz[1] > 0).Min(m => m.Xyz[1]);
        double fullModelFloor = Math.Max(firstNonzeroY * 3.0, 0.03);

        // The reference rebinds black here, and the later ramp and axis solves see this value.
        var blackXyz = measuredNeutral[0].Xyz;
        var channelMeasurements = new List<(double Code, double[] Xyz)>[3];
        for (int channel = 0; channel < 3; channel++) channelMeasurements[channel] = [(0.0, blackXyz)];
        foreach (var row in rows)
        {
            for (int channel = 0; channel < 3; channel++)
            {
                if (row.Rgb[channel] > 0 && Enumerable.Range(0, 3).Where(o => o != channel).All(o => row.Rgb[o] <= 1e-9)) channelMeasurements[channel].Add((row.Rgb[channel], row.Xyz.ToArray()));
            }
        }
        for (int channel = 0; channel < 3; channel++)
        {
            channelMeasurements[channel] = channelMeasurements[channel].OrderBy(m => m.Code).ToList();
            if (channelMeasurements[channel].Count < 6) throw new IccProfileException("HDR low-light calibration requires measured single-channel ramps");
        }
        var anchorCodes = channelMeasurements.Select(m => m.Select(p => p.Code).ToArray()).ToArray();
        var anchorXyz = channelMeasurements.Select(m => m.Select(p => p.Xyz).ToArray()).ToArray();

        var colors = new List<(double[] Rgb, double[] Xyz, string Name)>();
        var probeGroups = new SortedDictionary<double, List<(double[] Rgb, double[] Xyz, string Name)>>();
        foreach (var row in rows)
        {
            if (row.IsNeutral) continue;
            var measurement = (row.Rgb.ToArray(), row.Xyz.ToArray(), row.Name);
            colors.Add(measurement);
            var match = NeutralJacobian.Match(row.Name);
            if (match.Success)
            {
                double center = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) / 1023.0;
                if (!probeGroups.TryGetValue(center, out var list)) probeGroups[center] = list = [];
                list.Add(measurement);
            }
        }

        double[] ChannelXyz(int channel, double code)
        {
            var anchors = anchorCodes[channel];
            var values = anchorXyz[channel];
            if (code <= anchors[0]) return values[0];
            var (index, _) = FirstAtOrAbove(anchors, code);
            double lower = anchors[index - 1];
            double span = anchors[index] - lower;
            if (!(span > 0.0)) return values[index - 1];
            double fraction = Clamp01((code - lower) / span);
            return [values[index - 1][0] * (1.0 - fraction) + values[index][0] * fraction, values[index - 1][1] * (1.0 - fraction) + values[index][1] * fraction, values[index - 1][2] * (1.0 - fraction) + values[index][2] * fraction];
        }

        double[] ChannelDerivative(int channel, double code)
        {
            var anchors = anchorCodes[channel];
            var values = anchorXyz[channel];
            var (index, _) = FirstAtOrAbove(anchors, code);
            double span = anchors[index] - anchors[index - 1];
            if (!(span > 0.0)) return [0.0, 0.0, 0.0];
            return [(values[index][0] - values[index - 1][0]) / span, (values[index][1] - values[index - 1][1]) / span, (values[index][2] - values[index - 1][2]) / span];
        }

        double[] AdditiveXyz(double code)
        {
            var r = ChannelXyz(0, code);
            var g = ChannelXyz(1, code);
            var b = ChannelXyz(2, code);
            return [r[0] + g[0] + b[0] - 2.0 * blackXyz[0], r[1] + g[1] + b[1] - 2.0 * blackXyz[1], r[2] + g[2] + b[2] - 2.0 * blackXyz[2]];
        }

        // Fits a physical RGB-to-XYZ derivative around one neutral code (row-major 9 values).
        (double[]? Jacobian, double Confidence) FitJacobian(double code, List<(double[] Rgb, double[] Xyz, string Name)> nearby, bool dedicated, double[]? neighbourCenter = null)
        {
            int minimum = dedicated ? 6 : 12;
            if (nearby.Count < minimum) return (null, 0.0);
            double[] centerXyz;
            if (dedicated)
            {
                centerXyz = new double[3];
                for (int axis = 0; axis < 3; axis++)
                {
                    double total = 0;
                    foreach (var item in nearby) total += item.Xyz[axis];
                    centerXyz[axis] = total / nearby.Count;
                }
            }
            else centerXyz = neighbourCenter ?? MeasuredXyzAtCode(code);
            var last = nearby[^1].Rgb;
            double bandwidth2 = Math.Max(1e-8, (last[0] - code) * (last[0] - code) + (last[1] - code) * (last[1] - code) + (last[2] - code) * (last[2] - code));
            var normal = new double[9];
            var cross = new double[9];
            double weightedActual = 0.0;
            var samples = new List<(double Weight, double[] Device, double[] Xyz)>();
            foreach (var (rgb, xyz, _) in nearby)
            {
                double distance2 = (rgb[0] - code) * (rgb[0] - code) + (rgb[1] - code) * (rgb[1] - code) + (rgb[2] - code) * (rgb[2] - code);
                double weight = dedicated ? 1.0 : Math.Exp(-2.0 * distance2 / bandwidth2);
                double[] device = [rgb[0] - code, rgb[1] - code, rgb[2] - code];
                double[] delta = [xyz[0] - centerXyz[0], xyz[1] - centerXyz[1], xyz[2] - centerXyz[2]];
                samples.Add((weight, device, delta));
                for (int first = 0; first < 3; first++)
                {
                    for (int second = 0; second < 3; second++) normal[first * 3 + second] += weight * device[first] * device[second];
                    for (int axis = 0; axis < 3; axis++) cross[axis * 3 + first] += weight * device[first] * delta[axis];
                }
                weightedActual += weight * (delta[0] * delta[0] + delta[1] * delta[1] + delta[2] * delta[2]);
            }
            double ridge = Math.Max(1e-12, (normal[0] + normal[4] + normal[8]) * 1e-7);
            normal[0] += ridge;
            normal[4] += ridge;
            normal[8] += ridge;
            double[]? inverse;
            if (rawMeasurementModel) inverse = Inverse9(normal);
            else
            {
                double scale = normal.Max(Math.Abs);
                if (dedicated ? scale <= 1e-18 : !(scale > 1e-18)) return (null, 0.0);
                var scaled = Inverse9(normal.Select(v => v / scale).ToArray());
                inverse = scaled?.Select(v => v / scale).ToArray();
            }
            if (inverse is null) return (null, 0.0);
            var jacobian = new double[9];
            for (int axis = 0; axis < 3; axis++)
            {
                for (int channel = 0; channel < 3; channel++)
                {
                    jacobian[axis * 3 + channel] = cross[axis * 3] * inverse[channel] + cross[axis * 3 + 1] * inverse[3 + channel] + cross[axis * 3 + 2] * inverse[6 + channel];
                }
            }
            double weightedError = 0.0;
            foreach (var (weight, device, delta) in samples)
            {
                var predicted = Apply9(jacobian, device);
                double squares = (delta[0] - predicted[0]) * (delta[0] - predicted[0]) + (delta[1] - predicted[1]) * (delta[1] - predicted[1]) + (delta[2] - predicted[2]) * (delta[2] - predicted[2]);
                weightedError += weight * squares;
            }
            double fit = Math.Max(0.0, 1.0 - weightedError / Math.Max(weightedActual, 1e-12));
            double radius = Math.Sqrt(bandwidth2);
            if (dedicated)
            {
                double confidence = Clamp01((fit - 0.45) / 0.45);
                var reference = MeasuredXyzAtCode(code);
                double centerSum = centerXyz[0] + centerXyz[1] + centerXyz[2];
                double referenceSum = reference[0] + reference[1] + reference[2];
                if (centerSum <= 1e-12 || referenceSum <= 1e-12) return (jacobian, 0.0);
                double chromaDistance = Hypot(centerXyz[0] / centerSum - reference[0] / referenceSum, centerXyz[1] / centerSum - reference[1] / referenceSum);
                double chromaAgreement = 1.0 - Smoothstep((chromaDistance - 0.0015) / (0.0060 - 0.0015));
                double luminanceDifference = Math.Abs(centerXyz[1] - reference[1]) / Math.Max(centerXyz[1], Math.Max(reference[1], 1e-9));
                double luminanceAgreement = 1.0 - Smoothstep((luminanceDifference - 0.03) / (0.12 - 0.03));
                return (jacobian, confidence * chromaAgreement * luminanceAgreement);
            }
            double coverage = Clamp01((0.30 - radius) / 0.12);
            return (jacobian, coverage * Clamp01((fit - 0.35) / 0.55));
        }

        var dedicatedJacobians = new List<(double Center, double[] Jacobian, double Confidence)>();
        foreach (var (center, samples) in probeGroups)
        {
            var directions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, _, name) in samples)
            {
                var match = NeutralJacobian.Match(name);
                if (match.Success) directions.Add(match.Groups[2].Value + match.Groups[3].Value);
            }
            if (!directions.SetEquals(["R-", "R+", "G-", "G+", "B-", "B+"])) continue;
            double Distance((double[] Rgb, double[] Xyz, string Name) item) =>
                (item.Rgb[0] - center) * (item.Rgb[0] - center) + (item.Rgb[1] - center) * (item.Rgb[1] - center) + (item.Rgb[2] - center) * (item.Rgb[2] - center);
            var (jacobian, confidence) = FitJacobian(center, samples.OrderBy(Distance).ToList(), dedicated: true);
            if (jacobian is not null && confidence > 0.0) dedicatedJacobians.Add((center, jacobian, confidence));
        }

        (double[] Jacobian, double Confidence, bool Present) FitLocal(double code)
        {
            if (colors.Count < 12) return (new double[9], 0.0, false);
            var nearby = colors.Select((item, index) => (Item: item, Index: index, Distance: (item.Rgb[0] - code) * (item.Rgb[0] - code) + (item.Rgb[1] - code) * (item.Rgb[1] - code) + (item.Rgb[2] - code) * (item.Rgb[2] - code)))
                .OrderBy(p => p.Distance).ThenBy(p => p.Index).Take(12).Select(p => p.Item).ToList();
            var (jacobian, confidence) = FitJacobian(code, nearby, dedicated: false);
            return jacobian is null ? (new double[9], 0.0, false) : (jacobian, confidence, true);
        }

        (double[] Jacobian, double Confidence, bool Present) LocalJacobian(double code)
        {
            if (dedicatedJacobians.Count > 0)
            {
                var first = dedicatedJacobians[0];
                var lastJ = dedicatedJacobians[^1];
                bool below = code <= first.Center;
                bool above = !below && code >= lastJ.Center;
                if (below || above)
                {
                    var edge = below ? first : lastJ;
                    double distance = below ? first.Center - code : code - lastJ.Center;
                    double reach = Clamp01(1.0 - distance / 0.04);
                    if (reach > 0.0) return (edge.Jacobian, edge.Confidence * reach, true);
                }
                else if (dedicatedJacobians.Count > 1)
                {
                    var centers = dedicatedJacobians.Select(d => d.Center).ToArray();
                    var (index, found) = FirstAtOrAbove(centers, code);
                    if (found)
                    {
                        double span = Math.Max(centers[index] - centers[index - 1], 1e-9);
                        double fraction = (code - centers[index - 1]) / span;
                        var j0 = dedicatedJacobians[index - 1];
                        var j1 = dedicatedJacobians[index];
                        var blended = Enumerable.Range(0, 9).Select(e => j0.Jacobian[e] * (1.0 - fraction) + j1.Jacobian[e] * fraction).ToArray();
                        return (blended, j0.Confidence * (1.0 - fraction) + j1.Confidence * fraction, true);
                    }
                }
            }
            return FitLocal(code);
        }

        const double step = 2.0 / 1023.0;
        var curves = new double[3][];
        for (int c = 0; c < 3; c++) curves[c] = new double[entries];
        double[] d65 = [0.3127 / 0.329, 1.0, (1.0 - 0.3127 - 0.329) / 0.329];
        double additiveFull = peak * 0.005;
        double additiveEnd = peak * 0.0125;
        for (int index = 0; index < entries; index++)
        {
            double encoded = index / (double)(entries - 1);
            double targetNits = Math.Min(PqToNits(encoded), peak);
            double @base = InvertResponse(responseCodes, responseValues, targetNits);
            double[] rgb = [@base, @base, @base];
            var actual = evaluate(rgb);
            var columns = new double[3][];
            for (int channel = 0; channel < 3; channel++)
            {
                var probe = rgb.ToArray();
                double moved = Math.Min(1.0, @base + step);
                if (moved == @base) moved = Math.Max(0.0, @base - step);
                probe[channel] = moved;
                var result = evaluate(probe);
                double divisor = moved - @base;
                columns[channel] = [(result[0] - actual[0]) / divisor, (result[1] - actual[1]) / divisor, (result[2] - actual[2]) / divisor];
            }
            var jacobian = new double[9];
            for (int axis = 0; axis < 3; axis++) for (int channel = 0; channel < 3; channel++) jacobian[axis * 3 + channel] = columns[channel][axis];
            var measuredXyz = MeasuredXyzAtCode(@base);
            double[] targetXyz = [targetNits * d65[0], targetNits * d65[1], targetNits * d65[2]];
            var offsets = new[] { targetXyz[0] - blackXyz[0], targetXyz[1] - blackXyz[1], targetXyz[2] - blackXyz[2] };
            var axisRgb = new double[3];
            for (int channel = 0; channel < 3; channel++)
            {
                double response = inversePrimaryAxes[channel][0] * offsets[0] + inversePrimaryAxes[channel][1] * offsets[1] + inversePrimaryAxes[channel][2] * offsets[2];
                axisRgb[channel] = InvertResponse(absoluteCodes[channel], absoluteValues[channel], Math.Max(0.0, response));
            }
            var pcsResidual = new double[3];
            for (int axis = 0; axis < 3; axis++)
            {
                pcsResidual[axis] = (chad9[axis * 3] * targetXyz[0] / whiteY + chad9[axis * 3 + 1] * targetXyz[1] / whiteY + chad9[axis * 3 + 2] * targetXyz[2] / whiteY)
                    - (chad9[axis * 3] * measuredXyz[0] / whiteY + chad9[axis * 3 + 1] * measuredXyz[1] / whiteY + chad9[axis * 3 + 2] * measuredXyz[2] / whiteY);
            }
            var inverse = Inverse9(jacobian);
            var delta = inverse is null ? [0.0, 0.0, 0.0] : Apply9(inverse, pcsResidual);

            var additive = AdditiveXyz(@base);
            var derivatives = Enumerable.Range(0, 3).Select(c => ChannelDerivative(c, @base)).ToArray();
            var normalized = new double[9];
            for (int axis = 0; axis < 3; axis++)
            {
                double rowScale = Math.Max(0.1, Math.Min(10.0, measuredXyz[axis] / Math.Max(additive[axis], 1e-12)));
                for (int channel = 0; channel < 3; channel++) normalized[axis * 3 + channel] = derivatives[channel][axis] * rowScale;
            }
            double[] xyzResidual = [targetXyz[0] - measuredXyz[0], targetXyz[1] - measuredXyz[1], targetXyz[2] - measuredXyz[2]];
            var normalizedInverse = Inverse9(normalized);
            var normalizedPrimaryDelta = normalizedInverse is null ? delta.ToArray() : Apply9(normalizedInverse, xyzResidual);

            var (localJacobian, localConfidence, localPresent) = LocalJacobian(@base);
            var localInverse = Inverse9(localJacobian);
            if (localPresent && localConfidence > 0 && localInverse is not null)
            {
                var localDelta = Apply9(localInverse, xyzResidual);
                if (!rawMeasurementModel) localDelta = localDelta.Select(v => Math.Max(-0.025, Math.Min(0.025, v))).ToArray();
                delta = Enumerable.Range(0, 3).Select(c => localDelta[c] * localConfidence + delta[c] * (1.0 - localConfidence)).ToArray();
            }
            double targetFraction = targetNits / peak;
            double additiveWeight = targetNits <= additiveFull ? 1.0 : targetNits < additiveEnd ? 1.0 - (targetNits - additiveFull) / (additiveEnd - additiveFull) : 0.0;
            if (!rawMeasurementModel) additiveWeight *= 1.0 - localConfidence;
            delta = Enumerable.Range(0, 3).Select(c => Math.Max(-0.04, Math.Min(0.04, normalizedPrimaryDelta[c] * additiveWeight + delta[c] * (1.0 - additiveWeight)))).ToArray();

            double bodyWeight = targetFraction <= 0.0125 ? 0.0
                : targetFraction < 0.025 ? (targetFraction - 0.0125) / 0.0125
                : targetFraction <= 0.40 ? 1.0
                : targetFraction < 0.75 ? 1.0 - (targetFraction - 0.40) / 0.35
                : Math.Min(1.0, (targetFraction - 0.75) / 0.15);
            double modelWeight = targetNits <= firstNonzeroY ? 0.0
                : targetNits < fullModelFloor ? (targetNits - firstNonzeroY) / (fullModelFloor - firstNonzeroY)
                : bodyWeight;
            if (dedicatedJacobians.Count > 0 && localConfidence > 0.0)
            {
                double signalConfidence = Smoothstep((targetNits - 0.01) / 0.14);
                modelWeight = Math.Max(modelWeight, localConfidence * signalConfidence);
            }
            for (int channel = 0; channel < 3; channel++)
            {
                double modelValue = Math.Max(0.0, Math.Min(plateauCode, @base + delta[channel]));
                double fallbackValue = Clamp01(axisRgb[channel]);
                curves[channel][index] = modelWeight * modelValue + (1.0 - modelWeight) * fallbackValue;
            }
        }

        double neutralLimit = NitsToPq(peak);
        for (int channel = 0; channel < 3; channel++)
        {
            double previous = 0.0;
            for (int index = 0; index < entries; index++)
            {
                previous = Math.Max(previous, curves[channel][index]);
                curves[channel][index] = previous;
            }
            curves[channel][0] = 0.0;
            double neutralValue = Sample(curves[channel], neutralLimit);
            for (int index = 0; index < entries; index++)
            {
                double position = index / (double)(entries - 1);
                if (position <= neutralLimit) continue;
                double fraction = (position - neutralLimit) / (1.0 - neutralLimit);
                double continuation = neutralValue + (1.0 - neutralValue) * fraction;
                curves[channel][index] = Math.Max(curves[channel][index], continuation);
            }
            curves[channel][^1] = 1.0;
        }
        return curves;
    }

    /// <summary>Suppresses local HDR shadow chroma oscillation (below 45 percent PQ) without moving luminance.</summary>
    public static double[][] RegularizeShadowBalance(double[][] curves)
    {
        if (curves.Length != 3 || curves.Min(c => c.Length) < 2 || curves.Select(c => c.Length).Distinct().Count() != 1) throw new IccProfileException("HDR shadow regularization requires three equal calibration curves");
        int entries = curves[0].Length;
        var original = Copy(curves);
        var result = Copy(curves);
        for (int index = 1; index < entries; index++)
        {
            double position = index / (double)(entries - 1);
            if (position >= 0.45) break;
            var own = Enumerable.Range(0, 3).Select(c => original[c][index]).ToArray();
            double ownMean = (own[0] + own[1] + own[2]) / 3.0;
            var weighted = new double[3];
            double weightSum = 0.0;
            for (int step = -4; step < 5; step++)
            {
                double neighbour = position + step * 0.025;
                if (neighbour < 0.0 || neighbour > 0.45) continue;
                var values = Enumerable.Range(0, 3).Select(c => Sample(original[c], neighbour)).ToArray();
                double mean = (values[0] + values[1] + values[2]) / 3.0;
                double distance = Math.Abs(neighbour - position);
                double kernel = Math.Max(0.0, 1.0 - distance / 0.101);
                double signal = PqToNits(neighbour);
                double reliability = Smoothstep((signal - 0.12) / 0.88);
                double weight = kernel * (0.20 + 0.80 * reliability);
                for (int c = 0; c < 3; c++) weighted[c] += weight * (values[c] - mean);
                weightSum += weight;
            }
            if (weightSum <= 0.0) continue;
            double strength = position <= 0.35 ? 1.0 : Smoothstep((0.45 - position) / 0.10);
            for (int c = 0; c < 3; c++)
            {
                double rawOffset = own[c] - ownMean;
                double smoothOffset = weighted[c] / weightSum;
                double offset = rawOffset + strength * (smoothOffset - rawOffset);
                double signal = PqToNits(position);
                double confidence = 0.65 + 0.35 * Smoothstep((signal - 0.12) / (10.0 - 0.12));
                offset *= confidence;
                double move = Math.Max(-0.012, Math.Min(0.012, offset - rawOffset));
                result[c][index] = Clamp01(ownMean + rawOffset + move);
            }
        }
        for (int c = 0; c < 3; c++)
        {
            result[c][0] = 0.0;
            double previous = 0.0;
            for (int index = 0; index < entries; index++)
            {
                previous = Math.Max(previous, result[c][index]);
                result[c][index] = previous;
            }
        }
        return result;
    }

    /// <summary>
    /// The Windows post-PQ MHC2 curves from the fitted forward model: the A2B-derived source curves
    /// resampled into each channel's coordinate after the matrix gain, the modeled neutral residual
    /// closed, and the exact-white tail held (or, for a raw-measurement model, solved).
    /// </summary>
    /// <param name="profile">The fitted profile with its A2B0 table.</param>
    /// <param name="rows">The rows the MHC2 is fitted from; their primaries feed the neutral residual.</param>
    /// <param name="fallback">The first-pass calibration (unused by the solve, kept for the reference's signature).</param>
    /// <param name="black">Measured black.</param>
    /// <param name="white">Measured white.</param>
    /// <param name="matrix">The MHC2 matrix the curves follow.</param>
    /// <param name="entries">Curve entries.</param>
    /// <param name="rawMeasurementModel">True when no separate active-path readings exist.</param>
    public static double[][] ProfileAdjustmentLuts(byte[] profile, IReadOnlyList<Mhc2Row> rows, double[][] fallback, Mhc2Row black, Mhc2Row white, double[][] matrix,
        int entries = HdrLutEntries, bool rawMeasurementModel = false)
    {
        _ = fallback;
        var modelProfile = ProfileWithMeasuredChad(profile, black, white);
        var sourceCurves = HdrCalibrationFromA2b(modelProfile, rows, 4096, rawMeasurementModel);
        if (rawMeasurementModel || !rows.Any(r => r.Name.StartsWith("ICC Neutral Jacobian ", StringComparison.Ordinal))) sourceCurves = RegularizeShadowBalance(sourceCurves);
        var gains = NeutralGains(matrix, WireMatrix(hdr: true));
        double maximumGain = gains.Max();
        if (gains.Min() <= 1e-6 || maximumGain <= 1e-6) throw new IccProfileException("HDR MHC2 calibration matrix has an invalid neutral response");
        double blackNits = Math.Max(0.0, black.Xyz[1]);
        double rawPeak = Math.Max(white.Xyz[1], blackNits + 0.0001);
        double calibratedPeak = blackNits + (rawPeak - blackNits) / maximumGain;
        double sourceLimit = NitsToPq(calibratedPeak);

        double stablePosition = NitsToPq(blackNits + 0.60 * (calibratedPeak - blackNits));
        var stableValues = sourceCurves.Select(c => Sample(c, stablePosition)).ToArray();
        double stableMean = (stableValues[0] + stableValues[1] + stableValues[2]) / 3.0;
        var stableOffsets = stableValues.Select(v => v - stableMean).ToArray();
        int sourceEntries = sourceCurves[0].Length;
        for (int index = 0; index < sourceEntries; index++)
        {
            double position = index / (double)(sourceEntries - 1);
            if (position <= stablePosition || position > sourceLimit) continue;
            double mean = (sourceCurves[0][index] + sourceCurves[1][index] + sourceCurves[2][index]) / 3.0;
            for (int c = 0; c < 3; c++) sourceCurves[c][index] = Clamp01(mean + stableOffsets[c]);
        }
        for (int c = 0; c < 3; c++)
        {
            double previous = 0.0;
            for (int index = 0; index < sourceEntries; index++)
            {
                previous = Math.Max(previous, sourceCurves[c][index]);
                sourceCurves[c][index] = previous;
            }
        }

        var luts = new double[3][];
        for (int c = 0; c < 3; c++)
        {
            double gain = gains[c];
            var values = new double[entries];
            double previous = 0.0;
            for (int index = 0; index < entries; index++)
            {
                double sourceNits = PqToNits(index / (double)(entries - 1)) / gain;
                double sourcePosition = Math.Min(sourceLimit, NitsToPq(sourceNits));
                previous = Math.Max(previous, Clamp01(Sample(sourceCurves[c], sourcePosition)));
                values[index] = previous;
            }
            values[0] = 0.0;
            luts[c] = values;
        }
        ApplyModeledNeutralResidual(luts, rows, black, Summarize(rows).Primaries, gains, includeBody: rawMeasurementModel);
        int endpointStart = ExactWhiteStart(entries);
        if (rawMeasurementModel)
        {
            var chad = ReadChad(IccFile.TagMap(modelProfile).GetValueOrDefault("chad"));
            if (chad is not null)
            {
                var held = Enumerable.Range(0, 3).Select(c => luts[c][endpointStart - 1]).ToArray();
                var probe = Copy(luts);
                if (ApplyProfileExactWhiteTail(probe, A2bEvaluator(modelProfile), chad, damping: 3.0))
                {
                    double weakest = held.Min();
                    double spread = held.Max() - weakest;
                    for (int c = 0; c < 3; c++)
                    {
                        double endpoint;
                        if (probe[c][^1] <= held[c] + 1e-9) endpoint = held[c];
                        else
                        {
                            double fraction = held[c] <= weakest + 1e-9 ? 0.63 : 0.28;
                            double movementLimit = Math.Max(0.0035, fraction * spread);
                            endpoint = Math.Min(held[c] + 0.035, Math.Min(held[c] + movementLimit, probe[c][^1]));
                        }
                        for (int index = endpointStart; index < entries; index++) luts[c][index] = endpoint;
                    }
                }
            }
        }
        else
        {
            for (int c = 0; c < 3; c++)
            {
                double endpoint = luts[c][endpointStart - 1];
                for (int index = endpointStart; index < entries; index++) luts[c][index] = endpoint;
            }
        }
        return luts;
    }
}
