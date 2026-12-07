using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Tpgc.Calibration.Profiling;

namespace Tpgc.Calibration.Tests.Profiling;

/// <summary>
/// The Windows HDR MHC2 build against the reference implementation: a synthetic HDR display is read
/// the same way on both sides and the results are compared with the outputs in
/// <see cref="WindowsHdrMhc2ParityReferences"/>. Builds that need ArgyllCMS return early without it.
/// </summary>
public sealed class WindowsHdrMhc2ParityTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-mhc2-parity-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    // ---- The synthetic display (the same arithmetic as the reference run) ----

    private static class Display
    {
        private const double M1 = 2610.0 / 16384.0;
        private const double M2 = 2523.0 / 4096.0 * 128.0;
        private const double C1 = 3424.0 / 4096.0;
        private const double C2 = 2413.0 / 4096.0 * 32.0;
        private const double C3 = 2392.0 / 4096.0 * 32.0;

        public static readonly (double X, double Y)[] Primaries = [(0.680, 0.320), (0.265, 0.690), (0.150, 0.060)];
        private static readonly double[] Gain = [1.03, 1.0, 0.95];
        private static readonly double[] Tilt = [1.0, -1.0, 0.5];
        private static readonly double[][] Matrix = XyMatrix();

        public static double Pq(double v)
        {
            v = Math.Max(0.0, Math.Min(1.0, v));
            double p = Math.Pow(v, 1.0 / M2);
            return 10000.0 * Math.Pow(Math.Max(p - C1, 0.0) / Math.Max(C2 - C3 * p, 1e-12), 1.0 / M1);
        }

        private static double[][] XyMatrix()
        {
            var cols = Primaries.Select(p => new[] { p.X / p.Y, 1.0, (1.0 - p.X - p.Y) / p.Y }).ToArray();
            var m = new double[3][];
            for (int r = 0; r < 3; r++) m[r] = [cols[0][r], cols[1][r], cols[2][r]];
            double[] w = [0.3127 / 0.3290, 1.0, (1.0 - 0.3127 - 0.3290) / 0.3290];
            double a = m[0][0], b = m[0][1], c = m[0][2], d = m[1][0], e = m[1][1], f = m[1][2], g = m[2][0], h = m[2][1], i = m[2][2];
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            double[][] inv =
            [
                [(e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det],
                [(f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det],
                [(d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det],
            ];
            var s = Enumerable.Range(0, 3).Select(r => inv[r][0] * w[0] + inv[r][1] * w[1] + inv[r][2] * w[2]).ToArray();
            return Enumerable.Range(0, 3).Select(r => Enumerable.Range(0, 3).Select(col => m[r][col] * s[col]).ToArray()).ToArray();
        }

        public static double[] Measure(int r, int g, int b, bool active)
        {
            double[] codes = [r / 1023.0, g / 1023.0, b / 1023.0];
            var light = new double[3];
            for (int c = 0; c < 3; c++)
            {
                double v = codes[c];
                double x = Pq(v) * Gain[c] * (1.0 + 0.04 * (v - 0.5) * Tilt[c]);
                light[c] = Math.Min(650.0 * (1.0 - Math.Exp(-x / 650.0)), 600.0);
            }
            double[] mixed = [light[0] + 0.01 * (light[1] + light[2]), light[1] + 0.01 * (light[0] + light[2]), light[2] + 0.01 * (light[0] + light[1])];
            var xyz = Enumerable.Range(0, 3).Select(a => Matrix[a][0] * mixed[0] + Matrix[a][1] * mixed[1] + Matrix[a][2] * mixed[2]).ToArray();
            xyz = [xyz[0] + 0.0004750, xyz[1] + 0.0005, xyz[2] + 0.0005445];
            if (active) xyz = [xyz[0] * 1.012, xyz[1], xyz[2] * 0.985];
            return xyz;
        }

        public static ProfileReading Reading(string name, int r, int g, int b, bool active = false, double scale = 1.0)
        {
            var xyz = Measure(r, g, b, active);
            return new ProfileReading { Name = name, RCode = r, GCode = g, BCode = b, InputMax = 1023, X = xyz[0] * scale, Y = xyz[1] * scale, Z = xyz[2] * scale };
        }

        public static List<ProfileReading> Raw()
        {
            var rows = new List<ProfileReading>();
            for (int i = 0; i < 65; i++)
            {
                int code = Math.Min(1023, i * 16);
                rows.Add(Reading($"ICC Grey {i}", code, code, code));
            }
            string[] labels = ["Red", "Green", "Blue"];
            for (int channel = 0; channel < 3; channel++)
            {
                for (int k = 1; k <= 16; k++)
                {
                    int code = Math.Min(1023, k * 64);
                    var c = new int[3];
                    c[channel] = code;
                    rows.Add(Reading($"ICC {labels[channel]} {k}", c[0], c[1], c[2]));
                }
            }
            int[] levels = [0, 256, 512, 767, 1023];
            var anchors = new HashSet<(int, int, int)> { (0, 0, 0), (1023, 1023, 1023), (1023, 0, 0), (0, 1023, 0), (0, 0, 1023) };
            foreach (var r in levels) foreach (var g in levels) foreach (var b in levels)
            {
                if (anchors.Contains((r, g, b)) || (r == g && g == b)) continue;
                rows.Add(Reading($"ICC Cube {r} {g} {b}", r, g, b));
            }
            rows.Add(Reading("ICC HDR Metadata White", 1023, 1023, 1023, scale: 0.97));
            return rows;
        }

        public static List<ProfileReading> Active()
        {
            int[] neutral = [0, 20, 25, 30, 35, 40, 45, 51, 61, 72, 82, 92, 102, 128, 153, 205, 256, 307, 358, 409, 460, 512, 563, 614, 665, 716, 767, 818, 870, 921, 972, 1023];
            int[] axis = [20, 62, 135, 251, 441, 648, 778, 934, 1023];
            int[] shadow = [102, 153, 205, 256, 307, 358, 460, 563, 665];
            const string channels = "RGB";
            var rows = new List<ProfileReading>
            {
                Reading("ICC MHC2 Active Sentinel Pre 102", 102, 102, 102, true),
                Reading("ICC MHC2 Flush 1", 0, 0, 0, true),
            };
            foreach (var code in neutral) rows.Add(Reading($"ICC MHC2 Active Grey {code}", code, code, code, true));
            for (int ci = 0; ci < 3; ci++)
            {
                foreach (var code in axis)
                {
                    var c = new int[3];
                    c[ci] = code;
                    rows.Add(Reading($"ICC MHC2 Active Axis {channels[ci]} {code}", c[0], c[1], c[2], true));
                }
            }
            for (int ci = 0; ci < 3; ci++)
            {
                foreach (var delta in new[] { -12, 12 })
                {
                    int[] c = [767, 767, 767];
                    c[ci] += delta;
                    rows.Add(Reading($"ICC Neutral Jacobian 0767 {channels[ci]}{(delta < 0 ? "-" : "+")}", c[0], c[1], c[2], true));
                }
            }
            foreach (var code in shadow)
            {
                for (int ci = 0; ci < 3; ci++)
                {
                    foreach (var delta in new[] { -4, 4 })
                    {
                        int[] c = [code, code, code];
                        c[ci] += delta;
                        rows.Add(Reading($"ICC MHC2 Shadow Jacobian {code} {channels[ci]}{(delta < 0 ? "-" : "+")}", c[0], c[1], c[2], true));
                    }
                }
            }
            rows.Add(Reading("ICC HDR Metadata White", 1023, 1023, 1023, true, 0.97));
            return rows;
        }

        private static double[] XyzOf(double x, double y, double bigY) => [x / y * bigY, bigY, (1.0 - x - y) / y * bigY];

        public static List<ProfileReading> Feedback()
        {
            var rows = new List<ProfileReading>();
            double[] weights = [0.25, 0.68, 0.07];
            (string Name, int? Channel, double Sign)[] variants = [("Base", null, 0.0), ("R+", 0, 1.0), ("G+", 1, 1.0), ("B+", 2, 1.0), ("R-", 0, -1.0), ("G-", 1, -1.0), ("B-", 2, -1.0)];
            void Add(string name, double target, int? channel, double sign, double scale)
            {
                var xyz = XyzOf(0.3127 + 0.0015, 0.3290 - 0.0008, target * 1.01);
                if (channel is { } ch)
                {
                    var primary = XyzOf(Primaries[ch].X, Primaries[ch].Y, weights[ch]);
                    xyz = Enumerable.Range(0, 3).Select(a => xyz[a] + sign * scale * target * primary[a]).ToArray();
                }
                rows.Add(new ProfileReading { Name = name, RCode = 1023, GCode = 1023, BCode = 1023, InputMax = 1023, X = xyz[0], Y = xyz[1], Z = xyz[2] });
            }
            foreach (var (label, codes) in new[] { ("ICC MHC2 Curve Feedback", new[] { 102, 153, 205, 256, 307, 358 }), ("ICC cLUT Curve Feedback", new[] { 102, 153, 205, 256, 307, 358, 460, 563, 665, 716 }) })
            {
                foreach (var code in codes)
                {
                    double target = Math.Min(Pq(code / 1023.0), 540.0);
                    foreach (var (name, channel, sign) in variants) Add($"{label} {name} {code}", target, channel, sign, 0.04);
                }
            }
            foreach (var (name, channel) in new (string, int?)[] { ("Base", null), ("R+", 0), ("G+", 1), ("B+", 2) }) Add("ICC MHC2 Final Feedback " + name, 540.0, channel, 1.0, 0.01);
            return rows;
        }
    }

    // ---- Helpers ----

    private static JsonElement Reference(string json) => JsonDocument.Parse(json).RootElement;

    private static void Near(double expected, double actual, double tolerance, string what) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"{what}: expected {expected.ToString("R", CultureInfo.InvariantCulture)}, got {actual.ToString("R", CultureInfo.InvariantCulture)}");

    private static void NearAll(JsonElement expected, IReadOnlyList<double> actual, double tolerance, string what)
    {
        var values = expected.EnumerateArray().Select(e => e.GetDouble()).ToList();
        Assert.Equal(values.Count, actual.Count);
        for (int i = 0; i < values.Count; i++) Near(values[i], actual[i], tolerance, $"{what}[{i}]");
    }

    private static List<Mhc2Row> Rows(IEnumerable<ProfileReading> readings) =>
        ProfileData.Normalize(readings, 0, 1023)
            .Where(r => r.Name is not ("ICC HDR Metadata White" or "ICC Full Frame White") && !WindowsHdrMhc2.IsSentinelName(r.Name))
            .Select(Mhc2Row.From).ToList();

    private static string Outcome(Action action)
    {
        try
        {
            action();
            return "ok";
        }
        catch (IccProfileException error)
        {
            return error.Message;
        }
    }

    // ---- Readings and pure functions ----

    [Fact]
    public void The_synthetic_readings_match_the_reference_run()
    {
        var reference = Reference(WindowsHdrMhc2ParityReferences.Readings);
        var raw = Display.Raw();
        var active = Display.Active();
        Assert.Equal(reference.GetProperty("raw_count").GetInt32(), raw.Count);
        Assert.Equal(reference.GetProperty("active_count").GetInt32(), active.Count);
        Near(reference.GetProperty("raw_y_sum").GetDouble(), raw.Sum(r => r.Y), 1e-8, "raw Y");
        Near(reference.GetProperty("active_y_sum").GetDouble(), active.Sum(r => r.Y), 1e-8, "active Y");
        Near(reference.GetProperty("feedback_y_sum").GetDouble(), Display.Feedback().Sum(r => r.Y), 1e-8, "feedback Y");
    }

    [Fact]
    public void Payload_matrix_peak_curves_and_vcgt_match()
    {
        var reference = Reference(WindowsHdrMhc2ParityReferences.Pure);
        var raw = Rows(Display.Raw());
        var s = WindowsHdrMhc2.Summarize(raw);
        var summary = reference.GetProperty("summary");
        NearAll(summary.GetProperty("black"), s.Black.Xyz, 1e-12, "black");
        NearAll(summary.GetProperty("white"), s.White.Xyz, 1e-9, "white");
        for (int p = 0; p < 3; p++) NearAll(summary.GetProperty("primaries")[p], s.Primaries[p].Xyz, 1e-9, "primary " + p);

        var wire = WindowsHdrMhc2.WireMatrix(hdr: true);
        int[] lutIndices = [0, 128, 512, 1024, 1536, 2048, 2560, 3072, 3300, 3584, 4095];
        int[] vcgtIndices = [0, 100, 300, 500, 700, 800, 900, 1023];
        foreach (var (key, apply, headroom) in new[] { ("payload", true, false), ("payload_headroom", true, true), ("payload_none", false, false) })
        {
            var expected = reference.GetProperty(key);
            var payload = WindowsHdrMhc2.Payload(s, raw, applyCalibration: apply, hdrNeutralHeadroom: headroom);
            for (int r = 0; r < 3; r++) NearAll(expected.GetProperty("matrix")[r], payload.Matrix[r], 1e-12, $"{key} matrix row {r}");
            Near(expected.GetProperty("peak").GetDouble(), payload.CalibratedPeak, 1e-9, key + " peak");
            for (int c = 0; c < 3; c++) NearAll(expected.GetProperty("luts")[c], lutIndices.Select(i => payload.Luts[c][i]).ToList(), 1e-9, $"{key} lut {c}");
            var vcgt = WindowsHdrMhc2.VcgtFromMhc2(payload.Matrix, payload.Luts, wire);
            for (int c = 0; c < 3; c++) NearAll(expected.GetProperty("vcgt")[c], vcgtIndices.Select(i => vcgt[c][i]).ToList(), 1e-9, $"{key} vcgt {c}");
        }

        var matrix = WindowsHdrMhc2.Payload(s, raw).Matrix;
        var unheld = WindowsHdrMhc2.HdrAdjustmentLuts(raw, s, 256, wire, matrix, holdPlateau: false);
        for (int c = 0; c < 3; c++) NearAll(reference.GetProperty("unheld_256")[c], new[] { 0, 32, 64, 128, 192, 220, 255 }.Select(i => unheld[c][i]).ToList(), 1e-9, "unheld " + c);
        Near(reference.GetProperty("plateau_code").GetDouble(), WindowsHdrMhc2.NeutralPlateauCode(raw), 1e-12, "plateau code");
    }

    [Fact]
    public void Validators_match_reference_acceptance_and_report_the_measured_disagreement()
    {
        var reference = Reference(WindowsHdrMhc2ParityReferences.Pure);
        var raw = Rows(Display.Raw());
        var active = Rows(Display.Active());
        var broken = raw.Select(r => r.Name == "ICC Grey 40" ? r with { Xyz = r.Xyz.Select(v => v * 0.5).ToArray() } : r).ToList();
        string[] lowGreys = ["ICC MHC2 Active Grey 20", "ICC MHC2 Active Grey 25", "ICC MHC2 Active Grey 30", "ICC MHC2 Active Grey 35", "ICC MHC2 Active Grey 40"];
        var incoherent = active.Select(r => r.Name.StartsWith("ICC MHC2 Shadow Jacobian 153 ", StringComparison.Ordinal) ? r with { Xyz = r.Xyz.Select(v => v * 1.9).ToArray() } : r).ToList();

        Assert.Equal(reference.GetProperty("continuity_raw").GetString(), Outcome(() => WindowsHdrMhc2.ValidateHdrNeutralResponseContinuity(raw)));
        Assert.Equal(reference.GetProperty("continuity_active").GetString(), Outcome(() => WindowsHdrMhc2.ValidateHdrNeutralResponseContinuity(active)));
        Assert.Equal(reference.GetProperty("continuity_broken").GetString(), Outcome(() => WindowsHdrMhc2.ValidateHdrNeutralResponseContinuity(broken)));
        Assert.Equal(reference.GetProperty("coverage").GetString(), Outcome(() => WindowsHdrMhc2.ValidateActiveShadowCoverage(active)));
        Assert.Equal(reference.GetProperty("coverage_missing").GetString(), Outcome(() => WindowsHdrMhc2.ValidateActiveShadowCoverage(active.Where(r => !lowGreys.Contains(r.Name)).ToList())));
        Assert.Equal(reference.GetProperty("coherence").GetString(), Outcome(() => WindowsHdrMhc2.ValidateActiveResponseCoherence(active)));
        var error = Assert.Throws<IccProfileException>(() => WindowsHdrMhc2.ValidateActiveResponseCoherence(incoherent));
        Assert.Contains("differed by 90.1% (limit 15%)", error.Message);
        Assert.Contains("The grey ramp measured 1.0204 cd/m² and the shadow probes averaged 1.9401 cd/m².", error.Message);
        Assert.EndsWith("The build stopped before saving a profile. Repeat the Windows HDR measurements.", error.Message);
    }

    [Fact]
    public void Shadow_probe_spread_reports_the_readings_and_limit()
    {
        var rows = new[] { ('R', 0.0108), ('G', 0.0107), ('B', 0.0097) }
            .SelectMany(pair => new[] { '-', '+' }.Select(sign =>
                new Mhc2Row($"ICC MHC2 Shadow Jacobian 102 {pair.Item1}{sign}", [0.1, 0.1, 0.1], 1023, [0, pair.Item2, 0])))
            .ToList();

        var error = Assert.Throws<IccProfileException>(() => WindowsHdrMhc2.ValidateActiveResponseCoherence(rows));
        Assert.Equal("Windows HDR shadow readings at neutral code 102 had a 10.6% spread (limit 10%). "
            + "The red, green and blue probe pairs averaged 0.0108, 0.0107 and 0.0097 cd/m². "
            + "The build stopped before saving a profile. Repeat the Windows HDR measurements.", error.Message);
    }

    [Fact]
    public void Curve_feedback_anchors_match()
    {
        var reference = Reference(WindowsHdrMhc2ParityReferences.Pure);
        var rows = Rows(Display.Feedback());
        var anchors = WindowsHdrMhc2.CurveFeedbackAnchors(rows, "ICC cLUT Curve Feedback", 540.8096771240234, out var diagnostics, codes: WindowsHdrMhc2.ClutFeedbackCodes);
        var expected = reference.GetProperty("anchors").EnumerateArray().ToList();
        Assert.Equal(expected.Count, anchors.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Near(expected[i][0].GetDouble(), anchors[i].Source, 1e-12, $"anchor {i} source");
            NearAll(expected[i][1], anchors[i].Delta, 1e-12, $"anchor {i} delta");
        }
        foreach (var property in reference.GetProperty("diagnostics").EnumerateObject())
        {
            var d = diagnostics[int.Parse(property.Name, CultureInfo.InvariantCulture)];
            Assert.Equal(property.Value.GetProperty("needed").GetBoolean(), d.Needed);
            Assert.Equal(property.Value.GetProperty("accepted").GetBoolean(), d.Accepted);
            Near(property.Value.GetProperty("predicted_chroma_error").GetDouble(), d.PredictedChromaError, 1e-12, "predicted chroma " + property.Name);
        }
        Assert.Equal(reference.GetProperty("diagnostics").EnumerateObject().Count(), diagnostics.Count);
    }

    [Fact]
    public void Mhc2_reading_names_and_contract()
    {
        Assert.True(IccProfileBuilder.IsMhc2ReadingName("ICC MHC2 Active Grey 102"));
        Assert.True(IccProfileBuilder.IsMhc2ReadingName("ICC MHC2 Curve Feedback Base 102"));
        Assert.True(IccProfileBuilder.IsMhc2ReadingName("ICC Neutral Jacobian 0767 R+"));
        Assert.False(IccProfileBuilder.IsMhc2ReadingName("ICC HDR Metadata White"));
        Assert.False(IccProfileBuilder.IsMhc2ReadingName("ICC Grey 4"));
        Assert.False(IccProfileBuilder.IsMhc2ReadingName("ICC MHC2"));
        Assert.Equal("signed-independent-v1", IccProfileBuilder.Mhc2ProfileResponseContract);
        Assert.True(WindowsHdrMhc2.IsSentinelName("ICC MHC2 Flush 3"));
        Assert.True(WindowsHdrMhc2.IsProfileResponseFeedbackName("ICC MHC2 Final Feedback B+"));
        Assert.False(WindowsHdrMhc2.IsProfileResponseFeedbackName("ICC MHC2 Final Feedback Peak"));

        var config = new IccBuildConfig { ProfileType = "windows-hdr", ProfileModel = "clut", CalibrationMode = "profile" };
        Assert.Null(IccProfileBuilder.Unsupported(config));
        Assert.Null(IccProfileBuilder.Unsupported(config with { CalibrationMode = "vcgt" }));
        Assert.Null(IccProfileBuilder.Unsupported(config with { ProfileType = "kde-hdr" }));
    }

    // ---- Builds that stop before ArgyllCMS runs ----

    private sealed class NoToolsRunner : IArgyllRunner
    {
        public bool HasTool(string tool) => true;

        public Task<ToolResult> RunAsync(string tool, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No tool should run in this test.");
    }

    private IccProfileBuilder Builder(IArgyllRunner runner) => new(runner, new IccProfileLibrary(Path.Combine(_folder, "icc-profiles")));

    private static IccBuildConfig Config(string model, string calibration, string stage = "", IReadOnlyList<ProfileReading>? mhc2 = null, string? contract = null) => new()
    {
        Name = "Parity",
        ProfileType = "windows-hdr",
        ProfileModel = model,
        ProfileQuality = "low",
        Quality = "custom",
        CalibrationMode = calibration,
        B2aGrid = 33,
        MeterName = "Simulated meter",
        Stage = stage,
        Mhc2Readings = mhc2,
        Mhc2FeedbackContract = contract,
    };

    [Fact]
    public async Task Inputs_are_rejected_before_any_tool_runs()
    {
        var builder = Builder(new NoToolsRunner());
        var active = Display.Active().Concat(Display.Feedback()).ToList();

        var noContract = await Assert.ThrowsAsync<IccProfileException>(() => builder.BuildAsync(Config("clut", "profile", "mhc2-final", active), Display.Raw()));
        Assert.Equal(Reference(WindowsHdrMhc2ParityReferences.FinalNoContract).GetProperty("error").GetString(), noContract.Message);

        var incomplete = await Assert.ThrowsAsync<IccProfileException>(() => builder.BuildAsync(Config("clut", "profile", "mhc2-final", Display.Active(), IccProfileBuilder.Mhc2ProfileResponseContract), Display.Raw()));
        Assert.Contains("complete measured MHC2 and cLUT curve-feedback set", incomplete.Message);

        var uncalibrated = await Assert.ThrowsAsync<IccProfileException>(() => builder.BuildAsync(Config("clut", "none", mhc2: Display.Active()), Display.Raw()));
        Assert.Equal("Separate MHC2 measurements require a calibrated Windows HDR profile", uncalibrated.Message);

        var noMetadata = await Assert.ThrowsAsync<IccProfileException>(() => builder.BuildAsync(Config("matrix", "profile"), Display.Raw().Where(r => r.Name != "ICC HDR Metadata White").ToList()));
        Assert.Equal("HDR MHC2 profiling requires an HDR metadata white measurement", noMetadata.Message);

        var sdr = new IccBuildConfig { ProfileType = "sdr", ProfileModel = "matrix", CalibrationMode = "vcgt", Mhc2Readings = Display.Active() };
        var wrongType = await Assert.ThrowsAsync<IccProfileException>(() => builder.BuildAsync(sdr, Display.Raw()));
        Assert.Equal("Separate MHC2 measurements require a calibrated Windows HDR profile", wrongType.Message);
    }

    // ---- Full builds with ArgyllCMS ----

    private IccProfileBuilder? ArgyllBuilder()
    {
        var tools = SimulatedDisplay.ArgyllFolder();
        if (tools is null || !File.Exists(Path.Combine(tools, OperatingSystem.IsWindows() ? "applycal.exe" : "applycal"))) return null;
        return Builder(new ProcessArgyllRunner(tools));
    }

    private static double S15(byte[] data, int offset) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset)) / 65536.0;

    private static int U16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));

    /// <summary>Compares a profile with the reference description of the same build.</summary>
    private static void AssertProfile(JsonElement expected, byte[] profile, string what)
    {
        var tags = IccFile.TagMap(profile);
        Assert.Equal(expected.GetProperty("tags").EnumerateArray().Select(e => e.GetString()!).ToList(), tags.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
        if (expected.TryGetProperty("mhc2_matrix", out var matrix))
        {
            var mhc2 = tags["MHC2"];
            int entries = (int)BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(8));
            int matrixOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(20));
            Near(expected.GetProperty("mhc2_min").GetDouble(), S15(mhc2, 12), 2.0 / 65536, what + " MHC2 min");
            Near(expected.GetProperty("mhc2_peak").GetDouble(), S15(mhc2, 16), 2.0 / 65536, what + " MHC2 peak");
            for (int r = 0; r < 3; r++) NearAll(matrix[r], Enumerable.Range(0, 3).Select(c => S15(mhc2, matrixOffset + r * 16 + c * 4)).ToList(), 2.0 / 65536, $"{what} MHC2 matrix row {r}");
            var indices = Enumerable.Range(0, entries).Where(i => i % Math.Max(1, entries / 32) == 0).Append(entries - 1).ToList();
            for (int c = 0; c < 3; c++)
            {
                int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(24 + c * 4));
                NearAll(expected.GetProperty("mhc2_curves")[c], indices.Select(i => S15(mhc2, offset + 8 + i * 4)).ToList(), 2.0 / 65536, $"{what} MHC2 curve {c}");
                long sum = Enumerable.Range(0, entries).Sum(i => (long)BinaryPrimitives.ReadInt32BigEndian(mhc2.AsSpan(offset + 8 + i * 4)));
                Near(expected.GetProperty("mhc2_curve_sum")[c].GetInt64(), sum, entries * 0.5, $"{what} MHC2 curve sum {c}");
            }
        }
        if (expected.TryGetProperty("lumi", out var lumi)) Near(lumi.GetDouble(), S15(tags["lumi"], 12), 2.0 / 65536, what + " lumi");
        if (expected.TryGetProperty("vcgt_len", out var vcgtLength))
        {
            Assert.Equal(vcgtLength.GetInt32(), tags["vcgt"].Length);
            Near(expected.GetProperty("vcgt_sum").GetInt64(), tags["vcgt"].Sum(b => (long)b), tags["vcgt"].Length * 0.05, what + " vcgt sum");
        }
        foreach (var signature in new[] { "B2A0", "B2A1", "B2A2", "A2B0" })
        {
            if (!expected.TryGetProperty(signature, out var table)) continue;
            var p = tags[signature];
            int grid = p[10], inputs = U16(p, 48), outputs = U16(p, 50);
            Assert.Equal(table.GetProperty("grid").GetInt32(), grid);
            Assert.Equal(table.GetProperty("in").GetInt32(), inputs);
            Assert.Equal(table.GetProperty("out").GetInt32(), outputs);
            int clutStart = 52 + 3 * inputs * 2, values = grid * grid * grid * 3, outputStart = clutStart + values * 2;
            long inputSum = Enumerable.Range(0, 3 * inputs).Sum(i => (long)U16(p, 52 + i * 2));
            long clutSum = Enumerable.Range(0, values).Sum(i => (long)U16(p, clutStart + i * 2));
            long outputSum = Enumerable.Range(0, 3 * outputs).Sum(i => (long)U16(p, outputStart + i * 2));
            Near(table.GetProperty("in_sum").GetInt64(), inputSum, 3.0 * inputs * 0.01, $"{what} {signature} input sum");
            Near(table.GetProperty("clut_sum").GetInt64(), clutSum, values * 0.01, $"{what} {signature} cLUT sum");
            Near(table.GetProperty("out_sum").GetInt64(), outputSum, 3.0 * outputs * 0.01, $"{what} {signature} output sum");
            int step = Math.Max(1, values / 97);
            var clutSamples = Enumerable.Range(0, (values + step - 1) / step).Select(k => (double)U16(p, clutStart + k * step * 2)).ToList();
            NearAll(table.GetProperty("clut_samples"), clutSamples, 2, $"{what} {signature} cLUT samples");
            int outputStep = Math.Max(1, 3 * outputs / 48);
            var outputSamples = Enumerable.Range(0, (3 * outputs + outputStep - 1) / outputStep).Select(k => (double)U16(p, outputStart + k * outputStep * 2)).ToList();
            NearAll(table.GetProperty("out_samples"), outputSamples, 2, $"{what} {signature} output samples");
        }
        foreach (var signature in new[] { "pGAs", "pGCm" })
        {
            if (expected.TryGetProperty(signature, out var text)) Assert.Equal(text.GetString(), Encoding.ASCII.GetString(tags[signature], 8, tags[signature].Length - 8).TrimEnd('\0'));
        }
    }

    /// <summary>
    /// False when this machine's colprof fitted a different raw A2B0 than the reference run: the
    /// stages after colprof then start from another model and the comparison says nothing.
    /// </summary>
    private static bool SameColprof(JsonElement expected, IccBuildResult result)
    {
        if (!expected.TryGetProperty("A2B0", out var table)) return true;
        var p = IccFile.TagMap(File.ReadAllBytes(result.Path)).GetValueOrDefault("A2B0");
        if (p is null || p.Length < 52 || p[10] != table.GetProperty("grid").GetInt32()) return false;
        int grid = p[10], inputs = U16(p, 48), values = grid * grid * grid * 3, clutStart = 52 + 3 * inputs * 2;
        if (clutStart + values * 2 > p.Length) return false;
        return Enumerable.Range(0, values).Sum(i => (long)U16(p, clutStart + i * 2)) == table.GetProperty("clut_sum").GetInt64();
    }

    private static void AssertBuild(JsonElement expected, IccBuildResult result, string what)
    {
        if (!SameColprof(expected, result)) return;
        AssertProfile(expected, File.ReadAllBytes(result.Path), what);
        Near(expected.GetProperty("calibrated_white").GetDouble(), result.CalibratedWhiteNits!.Value, 1e-9, what + " calibrated white");
        var peakCodes = expected.GetProperty("peak_codes").EnumerateArray().Select(e => e.GetInt32()).ToList();
        Assert.Equal(3, result.Mhc2PeakCodes!.Count);
        Assert.Equal(peakCodes, result.Mhc2PeakCodes);
        var validation = expected.GetProperty("validation");
        var check = result.Validation.Mhc2!;
        Near(validation.GetProperty("matrix_round_trip_max_error").GetDouble(), check.MatrixRoundTripMaxError, 2e-7, what + " round trip");
        Near(validation.GetProperty("matrix_scale").GetDouble(), check.MatrixScale!.Value, 2e-7, what + " matrix scale");
        Assert.Equal(validation.GetProperty("calibration").GetString(), check.Calibration);
        Assert.Equal(validation.GetProperty("curves").GetString(), check.Curves);
        Assert.Equal(validation.GetProperty("curve_entries").GetInt32(), check.CurveEntries);
        Near(validation.GetProperty("minimum_luminance_nits").GetDouble(), check.MinLuminanceNits, 1e-5, what + " min nits");
        Near(validation.GetProperty("peak_luminance_nits").GetDouble(), check.PeakLuminanceNits, 0.0011, what + " peak nits");
        Near(validation.GetProperty("metadata_white_luminance_nits").GetDouble(), check.MetadataWhiteLuminanceNits, 0.0011, what + " metadata white");
        Assert.Equal("passed", check.Status);
    }

    [Fact]
    public async Task Matrix_builds_match_with_and_without_calibration()
    {
        if (ArgyllBuilder() is not { } builder) return;
        var profile = await builder.BuildAsync(Config("matrix", "profile"), Display.Raw());
        AssertBuild(Reference(WindowsHdrMhc2ParityReferences.MatrixProfile), profile, "matrix profile");
        var none = await builder.BuildAsync(Config("matrix", "none"), Display.Raw());
        AssertBuild(Reference(WindowsHdrMhc2ParityReferences.MatrixNone), none, "matrix none");
        Assert.Null(none.Calibration);
        Assert.Null(none.Mhc2FeedbackProfiles);
    }

    [Fact]
    public async Task The_seed_stage_is_the_uncalibrated_clut_build_without_active_readings()
    {
        if (ArgyllBuilder() is not { } builder) return;
        var result = await builder.BuildAsync(Config("clut", "profile", "mhc2-seed", Display.Active()), Display.Raw());
        AssertBuild(Reference(WindowsHdrMhc2ParityReferences.ClutNone), result, "seed");
        Assert.Equal("none", result.Validation.CalibrationMode);
        Assert.Null(builder.Library.ReadMeasurements(result.FileName)!.Mhc2Readings);
    }

    [Fact]
    public async Task Clut_vcgt_build_matches()
    {
        if (ArgyllBuilder() is not { } builder) return;
        var result = await builder.BuildAsync(Config("clut", "vcgt"), Display.Raw());
        AssertBuild(Reference(WindowsHdrMhc2ParityReferences.ClutVcgt), result, "clut vcgt");
    }

    [Fact]
    public async Task Clut_profile_build_matches()
    {
        if (ArgyllBuilder() is not { } builder) return;
        var result = await builder.BuildAsync(Config("clut", "profile"), Display.Raw());
        AssertBuild(Reference(WindowsHdrMhc2ParityReferences.ClutProfile), result, "clut profile");
        Assert.NotNull(result.Calibration);
    }

    [Fact]
    public async Task Active_path_feedback_stage_writes_the_probe_profiles()
    {
        if (ArgyllBuilder() is not { } builder) return;
        var result = await builder.BuildAsync(Config("clut", "profile", "mhc2-feedback-provisional", Display.Active()), Display.Raw());
        var expected = Reference(WindowsHdrMhc2ParityReferences.ActiveFeedback);
        Assert.Equal(13, result.Mhc2FeedbackProfiles!.Count);
        if (!SameColprof(expected, result)) return;
        AssertBuild(expected, result, "active feedback");
        AssertBuild(Reference(WindowsHdrMhc2ParityReferences.ActiveProvisional), result, "active provisional");
        Assert.Equal(expected.GetProperty("contract").GetString(), result.Mhc2FeedbackContract);

        var feedback = expected.GetProperty("feedback");
        Near(feedback.GetProperty("delta").GetDouble(), result.Mhc2FeedbackDelta!.Value, 0, "delta");
        Near(feedback.GetProperty("shadow_delta").GetDouble(), result.Mhc2FeedbackShadowDelta!.Value, 0, "shadow delta");
        var profiles = result.Mhc2FeedbackProfiles!;
        Assert.Equal(13, profiles.Count);
        Assert.Equal(feedback.GetProperty("base").GetString(), profiles["base"]);
        foreach (var key in new[] { "R", "G", "B", "R_minus", "G_minus", "B_minus", "clut_R", "clut_G", "clut_B", "clut_R_minus", "clut_G_minus", "clut_B_minus" })
        {
            var probe = feedback.GetProperty(key);
            Assert.Equal(probe.GetProperty("file").GetString(), profiles[key]);
            var tags = IccFile.TagMap(File.ReadAllBytes(Path.Combine(builder.Library.Directory, profiles[key])));
            var mhc2 = tags["MHC2"];
            int entries = (int)BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(8));
            for (int c = 0; c < 3; c++)
            {
                int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(mhc2.AsSpan(24 + c * 4));
                long sum = Enumerable.Range(0, entries).Sum(i => (long)BinaryPrimitives.ReadInt32BigEndian(mhc2.AsSpan(offset + 8 + i * 4)));
                Near(probe.GetProperty("mhc2_curve_sum")[c].GetInt64(), sum, entries * 0.5, $"{key} curve sum {c}");
            }
            var b2a = tags["B2A0"];
            int grid = b2a[10], inputs = U16(b2a, 48), values = grid * grid * grid * 3;
            long clutSum = Enumerable.Range(0, values).Sum(i => (long)U16(b2a, 52 + 3 * inputs * 2 + i * 2));
            Near(probe.GetProperty("b2a0_clut_sum").GetInt64(), clutSum, values * 0.01, key + " cLUT sum");
        }

        var saved = builder.Library.ReadMeasurements(result.FileName)!;
        Assert.Equal(Display.Active().Count - 3, saved.Mhc2Readings!.Count);
        Assert.Contains("\"mhc2_readings\"", File.ReadAllText(result.Path + ".measurements.json"));
        Assert.Null(saved.BuildConfig!.Mhc2Readings);
    }

    [Fact]
    public async Task Active_path_final_stage_applies_the_feedback()
    {
        if (ArgyllBuilder() is not { } builder) return;
        var config = Config("clut", "profile", "mhc2-final", Display.Active().Concat(Display.Feedback()).ToList(), IccProfileBuilder.Mhc2ProfileResponseContract);
        var result = await builder.BuildAsync(config, Display.Raw());
        AssertBuild(Reference(WindowsHdrMhc2ParityReferences.ActiveFinal), result, "active final");
        Assert.Null(result.Mhc2FeedbackProfiles);
    }
}
