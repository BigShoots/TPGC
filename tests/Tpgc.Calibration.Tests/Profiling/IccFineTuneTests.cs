using System.Buffers.Binary;
using System.Text;
using Tpgc.Calibration.Profiling;
using Tpgc.Core.Color;

namespace Tpgc.Calibration.Tests.Profiling;

/// <summary>
/// A BT.709 display for fine-tune tests: per-channel power or clipped PQ responses, a black floor
/// and per-channel gains that model drift after the profile was built.
/// </summary>
internal sealed class FineTunePanel
{
    public static readonly Matrix3 Bt709 = new(
        0.4123908, 0.3575843, 0.1804808,
        0.2126390, 0.7151687, 0.0721923,
        0.0193308, 0.1191948, 0.9505322);

    public double WhiteNits { get; init; } = 120;
    public double BlackNits { get; init; } = 0.05;
    public bool Pq { get; init; }
    public double[] Gammas { get; init; } = [2.2, 2.2, 2.2];
    public double[] ChannelGains { get; init; } = [1, 1, 1];

    private double Span => WhiteNits - BlackNits;

    private double Response(double code, int channel)
    {
        code = Math.Clamp(code, 0, 1);
        return Pq ? Math.Min(TransferFunctions.PqDecode(code), WhiteNits) / WhiteNits : Math.Pow(code, Gammas[channel]);
    }

    private double InverseResponse(double linear, int channel)
    {
        linear = Math.Clamp(linear, 0, 1);
        return Pq ? TransferFunctions.PqEncode(linear * WhiteNits) : Math.Pow(linear, 1 / Gammas[channel]);
    }

    /// <summary>Absolute XYZ for device codes 0..1.</summary>
    public double[] Measure(double r, double g, double b)
    {
        var (x, y, z) = Bt709.Transform(Response(r, 0) * ChannelGains[0], Response(g, 1) * ChannelGains[1], Response(b, 2) * ChannelGains[2]);
        var black = IccFineTuneMath.D65Xyz(BlackNits);
        return [x * Span + black[0], y * Span + black[1], z * Span + black[2]];
    }

    /// <summary>Device codes that reproduce an absolute XYZ on the undrifted panel, clipped to 0..1.</summary>
    public double[] DeviceFor(double[] xyz)
    {
        var black = IccFineTuneMath.D65Xyz(BlackNits);
        var inverse = Bt709.Inverse()!.Value;
        var (r, g, b) = inverse.Transform((xyz[0] - black[0]) / Span, (xyz[1] - black[1]) / Span, (xyz[2] - black[2]) / Span);
        return [InverseResponse(r, 0), InverseResponse(g, 1), InverseResponse(b, 2)];
    }

    /// <summary>The characterization: a 33-step grey ramp, 9-step primary ramps and a few mixtures.</summary>
    public List<ProfileRow> Characterize()
    {
        var rows = new List<ProfileRow>();
        void Add(string name, double r, double g, double b)
        {
            var xyz = Measure(r, g, b);
            rows.Add(new ProfileRow(name, r, g, b, 1023, xyz[0], xyz[1], xyz[2]));
        }
        for (int i = 0; i <= 32; i++) Add("Grey " + i, i / 32.0, i / 32.0, i / 32.0);
        for (int i = 1; i <= 8; i++)
        {
            Add("Red " + i, i / 8.0, 0, 0);
            Add("Green " + i, 0, i / 8.0, 0);
            Add("Blue " + i, 0, 0, i / 8.0);
        }
        Add("Mix 1", 0.75, 0.5, 0.25);
        Add("Mix 2", 0.25, 0.5, 0.75);
        return rows;
    }
}

/// <summary>Builds synthetic tunable profiles and simulates reading them through a drifted panel.</summary>
internal static class FineTuneFixture
{
    public const double Encode = 32768.0 / 65535.0;
    public static readonly CieXyz D65White = new(0.9504559, 1.0, 1.0890578);

    /// <summary>
    /// An mft2 BToA table whose cLUT inverts the undrifted panel. The input curves are a cube root
    /// so the grid is dense near black; the output curves are identity.
    /// </summary>
    public static byte[] B2a(FineTunePanel panel, int grid = 17, int entries = 1024)
    {
        var data = new byte[52 + 3 * entries * 2 + grid * grid * grid * 3 * 2 + 3 * entries * 2];
        "mft2"u8.CopyTo(data);
        data[8] = 3;
        data[9] = 3;
        data[10] = (byte)grid;
        foreach (var at in new[] { 12, 28, 44 }) BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(at), 65536);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(48), (ushort)entries);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(50), (ushort)entries);
        int at16 = 52;
        void Table(Func<double, double> shape)
        {
            for (int ch = 0; ch < 3; ch++)
            {
                for (int i = 0; i < entries; i++)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at16), (ushort)Math.Round(shape(i / (entries - 1.0)) * 65535));
                    at16 += 2;
                }
            }
        }
        Table(Math.Cbrt);
        var adapt = ChromaticAdaptation.AdaptationMatrix(Illuminants.IccD50Xyz, D65White)!.Value;
        for (int i = 0; i < grid; i++)
        for (int j = 0; j < grid; j++)
        for (int k = 0; k < grid; k++)
        {
            double Node(int n) => Math.Pow(n / (grid - 1.0), 3) / Encode;
            var pcs = new[] { Node(i), Node(j), Node(k) };
            var (x, y, z) = adapt.Transform(pcs[0], pcs[1], pcs[2]);
            var device = panel.DeviceFor([x * panel.WhiteNits, y * panel.WhiteNits, z * panel.WhiteNits]);
            foreach (var v in device)
            {
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at16), (ushort)Math.Round(Math.Clamp(v, 0, 1) * 65535));
                at16 += 2;
            }
        }
        Table(v => v);
        return data;
    }

    /// <summary>Trilinear evaluation of an mft2 BToA table (identity matrix assumed).</summary>
    public static double[] EvalB2a(byte[] tag, double[] pcs)
    {
        int grid = tag[10];
        int nIn = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(48)), nOut = BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(50));
        int inOff = 52, clutOff = inOff + 3 * nIn * 2, outOff = clutOff + grid * grid * grid * 3 * 2;
        double U(int at) => BinaryPrimitives.ReadUInt16BigEndian(tag.AsSpan(at)) / 65535.0;
        double Table(int @base, int count, double v)
        {
            v = Math.Clamp(v, 0, 1) * (count - 1);
            int low = Math.Min((int)v, count - 2);
            double f = v - low;
            return U(@base + low * 2) * (1 - f) + U(@base + (low + 1) * 2) * f;
        }
        var coord = new double[3];
        var index = new int[3];
        var frac = new double[3];
        for (int ch = 0; ch < 3; ch++)
        {
            coord[ch] = Table(inOff + ch * nIn * 2, nIn, pcs[ch] * Encode) * (grid - 1);
            index[ch] = Math.Min((int)coord[ch], grid - 2);
            frac[ch] = coord[ch] - index[ch];
        }
        var result = new double[3];
        for (int di = 0; di < 2; di++)
        for (int dj = 0; dj < 2; dj++)
        for (int dk = 0; dk < 2; dk++)
        {
            double w = (di == 1 ? frac[0] : 1 - frac[0]) * (dj == 1 ? frac[1] : 1 - frac[1]) * (dk == 1 ? frac[2] : 1 - frac[2]);
            int pos = clutOff + (((index[0] + di) * grid + index[1] + dj) * grid + index[2] + dk) * 6;
            for (int ch = 0; ch < 3; ch++) result[ch] += w * U(pos + ch * 2);
        }
        for (int ch = 0; ch < 3; ch++) result[ch] = Table(outOff + ch * nOut * 2, nOut, result[ch]);
        return result;
    }

    /// <summary>A profile with targ, lumi and desc plus the given extra tags.</summary>
    public static byte[] Profile(FineTunePanel panel, string description, IReadOnlyDictionary<string, byte[]?> extra)
    {
        var rows = panel.Characterize();
        var ti3 = ProfileData.MakeTi3(rows, description, "simulated meter", new DateTime(2026, 1, 1));
        var tags = new Dictionary<string, byte[]?>(StringComparer.Ordinal)
        {
            ["desc"] = IccFile.TextTag(description),
            ["lumi"] = IccFile.XyzTag(0, ProfileData.Summarize(rows).White.Y, 0),
            ["targ"] = IccFile.TextTag(ti3),
        };
        foreach (var (key, value) in extra) tags[key] = value;
        return IccFile.Rebuild(IccFileTests.MinimalProfile(), tags);
    }

    public static byte[] SdrClutProfile(FineTunePanel panel) =>
        Profile(panel, "Sim SDR", new Dictionary<string, byte[]?> { ["B2A0"] = B2a(panel) });

    public static byte[] HdrClutProfile(FineTunePanel panel) =>
        Profile(panel, "Sim HDR", new Dictionary<string, byte[]?> { ["B2A0"] = B2a(panel), ["cicp"] = IccFile.CicpTag(new Cicp(9, 16, 0, 1)) });

    public static double[][] IdentityCurves(int entries) =>
        [.. Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, entries).Select(i => i / (entries - 1.0)).ToArray())];

    public static double[,] IdentityMatrix => new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

    public static int[] LadderCodes(int inputMax = 1023) =>
        [.. Enumerable.Range(1, 20).Select(i => (int)Math.Round(i * 0.05 * inputMax))];

    /// <summary>SDR gamma 2.2 target between the profile black and white.</summary>
    public static double SdrTarget(FineTunePanel panel, double code) => panel.BlackNits + (panel.WhiteNits - panel.BlackNits) * Math.Pow(code, 2.2);

    /// <summary>The HDR verification target: PQ capped at 1000 cd/m2, BT.2390 rolled into the panel peak.</summary>
    public static double HdrTarget(FineTunePanel panel, double code) =>
        TransferFunctions.Bt2390ToneMap(Math.Min(TransferFunctions.PqDecode(code), 1000), 1000, 0.995 * panel.WhiteNits);

    /// <summary>Grey readings of a cLUT profile on a (drifted) panel.</summary>
    public static List<FineTuneReading> ReadClut(byte[] profile, FineTunePanel actual, Func<double, double> target, int inputMax = 1023, double? maxLuma = null)
    {
        var b2a = IccFile.TagMap(profile)["B2A0"];
        double lumi = IccFile.ReadXyz(IccFile.TagMap(profile)["lumi"])!.Value.Y;
        return [.. LadderCodes(inputMax).Select(code =>
        {
            double t = target(code / (double)inputMax);
            var d50 = Illuminants.IccD50Xyz;
            var device = EvalB2a(b2a, [d50.X * t / lumi, d50.Y * t / lumi, d50.Z * t / lumi]);
            var xyz = actual.Measure(device[0], device[1], device[2]);
            return new FineTuneReading { Name = "Grey " + code, RCode = code, GCode = code, BCode = code, InputMax = inputMax, X = xyz[0], Y = xyz[1], Z = xyz[2], MaxLuma = maxLuma };
        })];
    }

    /// <summary>
    /// Grey readings of an MHC2 HDR profile: BT.2020 PQ source through the wire matrix, the MHC2
    /// matrix and the adjustment curves, then the (drifted) panel.
    /// </summary>
    public static List<FineTuneReading> ReadMhc2Hdr(byte[] profile, FineTunePanel actual)
    {
        var mhc2 = IccFile.ReadMhc2(IccFile.TagMap(profile)["MHC2"])!.Value;
        var wire = new Matrix3(0.6369580, 0.1446169, 0.1688810, 0.2627002, 0.6779981, 0.0593017, 0.0, 0.0280727, 1.0609851);
        var inverseWire = wire.Inverse(1e-12, true)!.Value;
        var m = new Matrix3(mhc2.Matrix[0, 0], mhc2.Matrix[0, 1], mhc2.Matrix[0, 2], mhc2.Matrix[1, 0], mhc2.Matrix[1, 1], mhc2.Matrix[1, 2], mhc2.Matrix[2, 0], mhc2.Matrix[2, 1], mhc2.Matrix[2, 2]);
        return [.. LadderCodes().Select(code =>
        {
            double linear = TransferFunctions.PqDecode(code / 1023.0) / 10000;
            var (wx, wy, wz) = wire.Transform(linear, linear, linear);
            var (mx, my, mz) = m.Transform(wx, wy, wz);
            var (r, g, b) = inverseWire.Transform(mx, my, mz);
            double[] lin = [r, g, b];
            var device = Enumerable.Range(0, 3).Select(ch => IccFineTuneMath.SampleUniform(mhc2.Curves[ch], IccFineTuneMath.NitsToPq(Math.Max(0, lin[ch]) * 10000))).ToArray();
            var xyz = actual.Measure(device[0], device[1], device[2]);
            return new FineTuneReading { Name = "Grey " + code, RCode = code, GCode = code, BCode = code, InputMax = 1023, X = xyz[0], Y = xyz[1], Z = xyz[2] };
        })];
    }

    /// <summary>Synthetic grey readings: a luminance function and an xy chromaticity.</summary>
    public static List<FineTuneReading> Synthetic(Func<double, double> luminance, double x = 0.3127, double y = 0.3290, int inputMax = 1023) =>
        [.. LadderCodes(inputMax).Select(code =>
        {
            double nits = luminance(code / (double)inputMax);
            return new FineTuneReading { Name = "Grey " + code, RCode = code, GCode = code, BCode = code, InputMax = inputMax, X = nits * x / y, Y = nits, Z = nits * (1 - x - y) / y };
        })];

    /// <summary>
    /// Colour readings: targets from device mixtures of the undrifted panel, measured through a
    /// distortion that keeps D65 fixed. Yn is relative to <paramref name="reference"/>.
    /// </summary>
    public static List<FineTuneColorReading> Colors(FineTunePanel panel, double reference, double scale = 1.0)
    {
        double[][] mixtures =
        [
            [0.6, 0.2, 0.2], [0.2, 0.6, 0.2], [0.2, 0.2, 0.6], [0.6, 0.6, 0.2],
            [0.2, 0.6, 0.6], [0.6, 0.2, 0.6], [0.7, 0.4, 0.3], [0.3, 0.5, 0.7],
        ];
        // Each row sums the error so D65 stays fixed: E * D65 = 0.
        var white = IccFineTuneMath.D65Xyz(1);
        var e = new double[,] { { 0.03, -0.02, 0 }, { 0.01, 0, -0.01 }, { 0, 0.02, -0.03 } };
        for (int row = 0; row < 3; row++)
        {
            double drift = e[row, 0] * white[0] + e[row, 1] * white[1] + e[row, 2] * white[2];
            e[row, 2] -= drift / white[2];
        }
        return [.. mixtures.Select((mix, n) =>
        {
            var target = panel.Measure(mix[0] * scale, mix[1] * scale, mix[2] * scale);
            double sum = target[0] + target[1] + target[2];
            var measured = Enumerable.Range(0, 3).Select(row => target[row] + e[row, 0] * target[0] + e[row, 1] * target[1] + e[row, 2] * target[2]).ToArray();
            return new FineTuneColorReading
            {
                Name = "Colour " + (n + 1), TargetX = target[0] / sum, TargetY = target[1] / sum, TargetYn = target[1] / reference,
                X = measured[0], Y = measured[1], Z = measured[2],
            };
        })];
    }

    /// <summary>Mean ΔE ITP of grey readings against their targets.</summary>
    public static double MeanError(IEnumerable<FineTuneReading> readings, Func<double, double> target) =>
        readings.Average(r =>
        {
            double t = target(r.RCode / (double)r.InputMax);
            var d65 = IccFineTuneMath.D65Xyz(t);
            return ColorDifference.DeltaEItp(new CieXyz(r.X, r.Y, r.Z), new CieXyz(d65[0], d65[1], d65[2]));
        });
}

public sealed class IccFineTuneTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "tpgc-finetune-" + Guid.NewGuid().ToString("N")[..8]);

    public IccFineTuneTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private string Write(string name, byte[] profile)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, profile);
        return path;
    }

    private static readonly FineTunePanel SdrPanel = new();
    private static readonly FineTunePanel SdrDrift = new() { ChannelGains = [1.0, 0.94, 0.97] };

    [Fact]
    public void Sdr_clut_corridor_moves_toward_the_target_over_passes()
    {
        var parent = Write("Desk-SDR.icc", FineTuneFixture.SdrClutProfile(SdrPanel));
        double Target(double c) => FineTuneFixture.SdrTarget(SdrPanel, c);
        var errors = new List<double>();
        var path = parent;
        FineTuneResult? first = null;
        for (int pass = 1; pass <= 4; pass++)
        {
            var readings = FineTuneFixture.ReadClut(File.ReadAllBytes(path), SdrDrift, Target);
            errors.Add(FineTuneFixture.MeanError(readings, Target));
            var result = IccFineTune.Run(new FineTuneRequest { ParentPath = path, Readings = readings, OutputStem = "Desk-SDR-FineTuned" }, _folder);
            Assert.Equal("ok", result.Status);
            first ??= result;
            path = result.OutputPath!;
        }
        errors.Add(FineTuneFixture.MeanError(FineTuneFixture.ReadClut(File.ReadAllBytes(path), SdrDrift, Target), Target));

        Assert.Equal("b2a-sdr", first!.Mode);
        Assert.Equal("gamma22", first.TargetTransfer);
        Assert.Equal("default", first.TargetTransferSource);
        Assert.True(first.ChromaCapable);
        Assert.False(first.Converged);
        Assert.Equal(20, first.Levels.Count);
        Assert.All(first.Levels, l => Assert.False(l.Rolloff));
        Assert.Null(first.BeforeDe.RolloffMean);
        Assert.NotNull(first.BeforeDe.InrangeMean);
        // Green and blue measured weak, so they get gains above 1 and red below.
        var mid = first.Levels.Single(l => l.Pct == 50.0);
        Assert.True(mid.Gains[1] > 1.0 && mid.Gains[2] > 1.0, string.Join(",", mid.Gains));
        Assert.True(Math.Abs(mid.PredictedErrPct) < Math.Abs(mid.BeforeErrPct));
        for (int i = 1; i < errors.Count; i++) Assert.True(errors[i] < errors[i - 1], string.Join(", ", errors));
        // Each pass moves a corridor node by at most 2.5 codes, so progress is steady, not immediate.
        Assert.True(errors[^1] < 0.7 * errors[0], string.Join(", ", errors));
        // The parent is never modified and the sidecar is written.
        Assert.Equal(FineTuneFixture.SdrClutProfile(SdrPanel), File.ReadAllBytes(parent));
        Assert.True(File.Exists(path + ".finetune.json"));
        var json = File.ReadAllText(path + ".finetune.json");
        Assert.Contains("\"predicted_err_pct\":", json);
        Assert.Contains("\"mhc2_matrix_correction\":null", json);
        Assert.Contains("\"selfcheck\":null", json);
        Assert.Contains("\"inrange_mean\":", json);
    }

    [Fact]
    public void Sdr_colour_patches_edit_local_cells()
    {
        var profile = FineTuneFixture.SdrClutProfile(SdrPanel);
        var parent = Write("Colour-SDR.icc", profile);
        double Target(double c) => FineTuneFixture.SdrTarget(SdrPanel, c);
        var colors = FineTuneFixture.Colors(SdrPanel, SdrPanel.WhiteNits);
        var result = IccFineTune.Run(new FineTuneRequest
        {
            ParentPath = parent,
            Readings = FineTuneFixture.ReadClut(profile, SdrPanel, Target),
            ColorReadings = colors,
        }, _folder);
        Assert.Equal("ok", result.Status);
        Assert.Equal(8, result.ColorLevels.Count);
        Assert.NotNull(result.ColorDe);
        Assert.Equal(8, result.ColorDe!.Patches);
        Assert.True(result.ColorDe.Mean > 0);
        Assert.Equal(result.ColorLevels.Max(l => l.De2000), result.TopColorPatches(3)[0].De2000);
        Assert.Equal(3, result.TopColorPatches(3).Count);
        // The undrifted grey reads already match, so the edits come from the colour cells.
        Assert.NotEqual(IccFile.TagMap(profile)["B2A0"], IccFile.TagMap(File.ReadAllBytes(result.OutputPath!))["B2A0"]);
    }

    [Fact]
    public void Hdr_clut_targets_bt2390_and_corrects_only_balance_in_the_rolloff()
    {
        var panel = new FineTunePanel { Pq = true, WhiteNits = 600, BlackNits = 0.02 };
        var drift = new FineTunePanel { Pq = true, WhiteNits = 600, BlackNits = 0.02, ChannelGains = [0.95, 1.0, 0.92] };
        var profile = FineTuneFixture.HdrClutProfile(panel);
        var parent = Write("Tv-HDR.icc", profile);
        double Target(double c) => FineTuneFixture.HdrTarget(panel, c);
        var readings = FineTuneFixture.ReadClut(profile, drift, Target);
        var result = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = readings }, _folder);

        Assert.Equal("ok", result.Status);
        Assert.Equal("b2a-hdr", result.Mode);
        Assert.Null(result.TargetTransfer);
        Assert.Null(result.TargetTransferSource);
        Assert.Equal("Tv-HDR-FineTuned.icc", result.File);
        var rolloff = result.Levels.Where(l => l.Rolloff).ToList();
        var body = result.Levels.Where(l => !l.Rolloff).ToList();
        Assert.NotEmpty(rolloff);
        Assert.NotEmpty(body);
        // Inside the rolloff the gains are normalised to the strongest channel: only balance moves.
        Assert.All(rolloff, l => Assert.Equal(1.0, l.Gains.Max(), 4));
        Assert.All(rolloff, l => Assert.True(TransferFunctions.PqDecode(l.Pct / 100) >= 0.9 * 600 * 0.99));
        Assert.NotNull(result.BeforeDe.RolloffMean);
        Assert.NotNull(result.BeforeDe.RolloffMax);
        // Below the knee the target is plain PQ; near the peak it is the BT.2390 roll-off.
        var mid = body.First(l => l.Pct == 50.0);
        Assert.Equal(Math.Round(TransferFunctions.PqDecode(512 / 1023.0), 3), mid.TargetNits, 2);
        var high = result.Levels.Single(l => l.Pct == 75.0);
        Assert.Equal(Math.Round(Target(767 / 1023.0), 3), high.TargetNits, 2);
        Assert.True(high.TargetNits < TransferFunctions.PqDecode(767 / 1023.0));
        // A weak blue channel is raised below the rolloff.
        Assert.True(mid.Gains[2] > 1.0);
        Assert.NotEqual(IccFile.TagMap(profile)["B2A0"], IccFile.TagMap(File.ReadAllBytes(result.OutputPath!))["B2A0"]);

        // A second pass through the tuned profile is closer to target below the rolloff.
        var after = FineTuneFixture.ReadClut(File.ReadAllBytes(result.OutputPath!), drift, Target);
        static double InRange(IEnumerable<FineTuneReading> r, Func<double, double> t) =>
            FineTuneFixture.MeanError(r.Where(x => TransferFunctions.PqDecode(x.RCode / 1023.0) < 540), t);
        Assert.True(InRange(after, Target) < InRange(readings, Target));
    }

    [Fact]
    public void Mhc2_hdr_updates_the_adjustment_curves_and_fits_a_residual_matrix()
    {
        var panel = new FineTunePanel { Pq = true, WhiteNits = 600, BlackNits = 0.02 };
        var drift = new FineTunePanel { Pq = true, WhiteNits = 600, BlackNits = 0.02, ChannelGains = [1.0, 0.95, 0.9] };
        var mhc2 = IccFile.Mhc2Tag(0.02, 600, FineTuneFixture.IdentityMatrix, FineTuneFixture.IdentityCurves(256));
        var profile = FineTuneFixture.Profile(panel, "Sim MHC2", new Dictionary<string, byte[]?> { ["MHC2"] = mhc2 });
        var parent = Write("Win-HDR.icc", profile);
        var capability = IccFineTune.Inspect(profile);
        Assert.Equal(new FineTuneCapability(true, "hdr10", true, false, true), capability);

        var readings = FineTuneFixture.ReadMhc2Hdr(profile, drift);
        var colors = FineTuneFixture.Colors(panel, 1000, 0.8);
        var result = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = readings, ColorReadings = colors }, _folder);

        Assert.Equal("ok", result.Status);
        Assert.Equal("mhc2-hdr", result.Mode);
        Assert.NotNull(result.Mhc2MatrixCorrection);
        Assert.All(result.ColorLevels, l => Assert.NotNull(l.PredictedDe2000));
        Assert.True(result.ColorLevels.Average(l => l.PredictedDe2000!.Value) < result.ColorLevels.Average(l => l.De2000));
        var before = IccFile.ReadMhc2(IccFile.TagMap(profile)["MHC2"])!.Value;
        var after = IccFile.ReadMhc2(IccFile.TagMap(File.ReadAllBytes(result.OutputPath!))["MHC2"])!.Value;
        // The matrix moved by the bounded correction and still maps D65 to itself.
        Assert.NotEqual(before.Matrix[0, 1], after.Matrix[0, 1]);
        var white = IccFineTuneMath.D65Xyz(1);
        for (int row = 0; row < 3; row++)
        {
            double mapped = after.Matrix[row, 0] * white[0] + after.Matrix[row, 1] * white[1] + after.Matrix[row, 2] * white[2];
            Assert.Equal(white[row], mapped, 3);
        }
        // Curves stay monotonic; the weak blue channel is raised through the mid tones.
        for (int ch = 0; ch < 3; ch++)
        {
            for (int i = 1; i < 256; i++) Assert.True(after.Curves[ch][i] >= after.Curves[ch][i - 1] - 1e-4, $"channel {ch} entry {i}");
        }
        Assert.True(after.Curves[2][128] > before.Curves[2][128]);
        Assert.True(after.Curves[2][128] - before.Curves[2][128] <= 0.06 + 1e-4);
    }

    [Fact]
    public void Mhc2_sdr_updates_curves_and_the_vcgt_clone()
    {
        var panel = new FineTunePanel { WhiteNits = 160 };
        var drift = new FineTunePanel { WhiteNits = 160, ChannelGains = [0.96, 1.0, 1.0] };
        var mhc2 = IccFile.Mhc2Tag(0.05, 160, FineTuneFixture.IdentityMatrix, FineTuneFixture.IdentityCurves(256));
        var vcgt = IccFile.VcgtTag(FineTuneFixture.IdentityCurves(256));
        var profile = FineTuneFixture.Profile(panel, "Sim MHC2 (SDR MHC2, Gamma 2.2)", new Dictionary<string, byte[]?> { ["MHC2"] = mhc2, ["vcgt"] = vcgt });
        var parent = Write("Win-SDR.icc", profile);
        Assert.Equal("sdr", IccFineTune.Inspect(profile).TuneMode);
        // The measured ladder: the panel's grey through identity curves.
        var readings = FineTuneFixture.LadderCodes().Select(code =>
        {
            double c = code / 1023.0;
            var xyz = drift.Measure(c, c, c);
            return new FineTuneReading { RCode = code, GCode = code, BCode = code, X = xyz[0], Y = xyz[1], Z = xyz[2] };
        }).ToList();
        var result = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = readings }, _folder);

        Assert.Equal("ok", result.Status);
        Assert.Equal("mhc2-sdr", result.Mode);
        Assert.Equal("gamma22", result.TargetTransfer);
        Assert.Equal("description", result.TargetTransferSource);
        Assert.Null(result.Mhc2MatrixCorrection);
        var tags = IccFile.TagMap(File.ReadAllBytes(result.OutputPath!));
        var curves = IccFile.ReadMhc2(tags["MHC2"])!.Value.Curves;
        var newVcgt = IccFile.ReadVcgt(tags["vcgt"])!;
        // Red measured weak: its curve and its vcgt clone are raised; green is left nearly alone.
        Assert.True(curves[0][128] > 128 / 255.0);
        Assert.True(newVcgt[0][128] > 128 / 255.0);
        Assert.True(curves[0][128] - 128 / 255.0 > curves[1][128] - 128 / 255.0);
    }

    [Fact]
    public void Refuses_too_few_reads_and_missing_characterization()
    {
        var profile = FineTuneFixture.SdrClutProfile(SdrPanel);
        var parent = Write("Few.icc", profile);
        double Target(double c) => FineTuneFixture.SdrTarget(SdrPanel, c);
        var readings = FineTuneFixture.ReadClut(profile, SdrDrift, Target);

        var few = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = readings.Take(7).ToList() }, _folder);
        Assert.Equal("error", few.Status);
        Assert.Equal("Fine tuning needs at least 8 valid neutral reads", few.Message);

        // Errors, non-neutral and zero-code reads do not count.
        var mixed = readings.Take(7)
            .Append(readings[8] with { Error = true })
            .Append(readings[9] with { GCode = readings[9].GCode - 1 })
            .Append(readings[10] with { RCode = 0, GCode = 0, BCode = 0 })
            .ToList();
        Assert.Equal("Fine tuning needs at least 8 valid neutral reads", IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = mixed }, _folder).Message);

        var noTarg = Write("NoTarg.icc", IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["targ"] = null }));
        var r1 = IccFineTune.Run(new FineTuneRequest { ParentPath = noTarg, Readings = readings }, _folder);
        Assert.Equal("The profile lacks the embedded characterization fine-tune needs", r1.Message);
        Assert.False(IccFineTune.Inspect(noTarg).Tunable);

        var noLumi = Write("NoLumi.icc", IccFile.Rebuild(profile, new Dictionary<string, byte[]?> { ["lumi"] = null }));
        Assert.Equal("The profile lacks the embedded characterization fine-tune needs", IccFineTune.Run(new FineTuneRequest { ParentPath = noLumi, Readings = readings }, _folder).Message);

        Assert.Equal("ICC profile not found", IccFineTune.Run(new FineTuneRequest { ParentPath = Path.Combine(_folder, "missing.icc"), Readings = readings }, _folder).Message);
        Assert.Empty(Directory.GetFiles(_folder, "*FineTuned*"));
    }

    [Fact]
    public void Refuses_a_target_mismatch_and_names_the_better_transfer()
    {
        var profile = FineTuneFixture.SdrClutProfile(SdrPanel);
        var parent = Write("Mismatch.icc", profile);
        // The display tracks sRGB but the profile resolves to gamma 2.2.
        var readings = FineTuneFixture.Synthetic(c => SdrPanel.BlackNits + (SdrPanel.WhiteNits - SdrPanel.BlackNits) * TransferFunctions.SrgbDecode(c));
        var result = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = readings }, _folder);
        Assert.Equal("error", result.Status);
        Assert.Contains("target mismatch", result.Message);
        Assert.Contains("evaluated as gamma22 (transfer resolved from: default)", result.Message);
        Assert.Contains("The readings fit srgb far better", result.Message);

        // The validation sidecar names sRGB, so the same readings are now on target.
        File.WriteAllText(parent + ".validation.json", "{\"target_transfer\":\"srgb\"}");
        var resolved = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = readings, TargetDe = 50 }, _folder);
        Assert.Equal("ok", resolved.Status);
        Assert.Equal("srgb", resolved.TargetTransfer);
        Assert.Equal("validation", resolved.TargetTransferSource);
        // A request override wins over the sidecar.
        var requested = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = readings, TargetDe = 50, TargetTransfer = "SRGB" }, _folder);
        Assert.Equal("request", requested.TargetTransferSource);
    }

    [Fact]
    public void Self_check_runs_before_and_after_through_the_delegate()
    {
        var profile = FineTuneFixture.SdrClutProfile(SdrPanel);
        var parent = Write("Check.icc", profile);
        var calls = new List<(string Ti3, string Profile, string Text)>();
        Task<FineTuneProfileFit?> Check(string ti3, string path, CancellationToken token)
        {
            calls.Add((ti3, path, File.ReadAllText(ti3)));
            return Task.FromResult<FineTuneProfileFit?>(path == parent ? new FineTuneProfileFit(0.41, 2.5) : new FineTuneProfileFit(0.41, 2.6));
        }
        var result = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = FineTuneFixture.ReadClut(profile, SdrDrift, c => FineTuneFixture.SdrTarget(SdrPanel, c)) }, _folder, Check);
        Assert.Equal(2, calls.Count);
        Assert.Equal(parent, calls[0].Profile);
        Assert.Equal(result.OutputPath, calls[1].Profile);
        Assert.StartsWith("CTI3", calls[0].Text);
        Assert.False(File.Exists(calls[0].Ti3));
        Assert.Equal(new FineTuneSelfCheck { BeforeAvg = 0.41, BeforePeak = 2.5, AfterAvg = 0.41, AfterPeak = 2.6, Note = IccFineTune.SelfCheckNote }, result.SelfCheck);
        Assert.Contains("\"selfcheck\":{\"before_avg\":0.41", File.ReadAllText(result.OutputPath + ".finetune.json"));

        // A check that cannot run leaves the self-check out.
        var none = IccFineTune.Run(new FineTuneRequest { ParentPath = parent, Readings = FineTuneFixture.ReadClut(profile, SdrDrift, c => FineTuneFixture.SdrTarget(SdrPanel, c)) }, _folder,
            (_, _, _) => Task.FromResult<FineTuneProfileFit?>(null));
        Assert.Null(none.SelfCheck);
    }

    private sealed class FakeRunner(bool installed) : IArgyllRunner
    {
        public List<(string Tool, IReadOnlyList<string> Arguments, TimeSpan Timeout)> Calls { get; } = [];

        public bool HasTool(string tool) => installed;

        public Task<ToolResult> RunAsync(string tool, IReadOnlyList<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Calls.Add((tool, arguments, timeout));
            return Task.FromResult(new ToolResult(0, "Profile check complete, errors(CIEDE2000): max. = 1.500, avg. = 0.300, RMS = 0.400\n"));
        }
    }

    [Fact]
    public async Task Argyll_profile_check_runs_profcheck_when_installed()
    {
        var runner = new FakeRunner(installed: true);
        var fit = await IccFineTune.ArgyllProfileCheck(runner)(Path.Combine(_folder, "check.ti3"), "p.icc", CancellationToken.None);
        Assert.Equal(new FineTuneProfileFit(0.3, 1.5), fit);
        Assert.Equal("profcheck", runner.Calls.Single().Tool);
        Assert.Equal(["-k", Path.Combine(_folder, "check.ti3"), "p.icc"], runner.Calls.Single().Arguments);
        Assert.Equal(TimeSpan.FromSeconds(600), runner.Calls.Single().Timeout);
        var missing = new FakeRunner(installed: false);
        Assert.Null(await IccFineTune.ArgyllProfileCheck(missing)("check.ti3", "p.icc", CancellationToken.None));
        Assert.Empty(missing.Calls);
    }

    [Fact]
    public void Profcheck_output_is_parsed_like_the_webui()
    {
        var fit = IccFineTune.ParseProfileFit("Profile check complete, errors(CIEDE2000): max. = 3.214, avg. = 0.512, RMS = 0.700\n");
        Assert.Equal(new FineTuneProfileFit(0.512, 3.214), fit);
        Assert.Equal(new FineTuneProfileFit(null, null), IccFineTune.ParseProfileFit("no summary"));
    }
}
