using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tpgc.Core.Color;
using static Tpgc.Calibration.Profiling.IccFineTuneMath;

namespace Tpgc.Calibration.Profiling;

/// <summary>
/// Fine-tunes an existing display profile from readings taken through it. The parent profile is
/// never changed. Each grey residual is decomposed into per-channel gains through the panel's
/// measured primaries, so chromatic drift is corrected as well as luminance. Three profile classes
/// are handled, chosen from the parent's own tags:
/// <list type="bullet">
/// <item>HDR cLUT profiles (PQ cicp and B2A0): corridor nodes of the BToA tables move by damped,
/// bounded per-channel deltas. Below the display's rolloff the target is absolute PQ with a BT.2390
/// roll-off into the profile peak; inside the rolloff only the white balance is corrected.</item>
/// <item>MHC2 profiles: neutral corrections go into the MHC2 adjustment curves (and a cloned vcgt,
/// or the B2A output shapers when the profile's calibration contract mirrors MHC2 there). Reachable
/// colour reads fit a small D65-preserving residual matrix into MHC2.</item>
/// <item>SDR cLUT profiles: the same corridor treatment with targets from the profile white and
/// the transfer the parent was built against.</item>
/// </list>
/// Corrections are damped and bounded so one noisy read cannot damage a profile, and repeated
/// passes converge. A session keeps the best measured pass (see <see cref="FinalizeSession"/>).
/// </summary>
public static partial class IccFineTune
{
    /// <summary>The SDR target transfers a profile can be evaluated against.</summary>
    public static IReadOnlyList<string> SdrTransfers { get; } = ["srgb", "gamma22", "gamma24", "bt1886"];

    private static readonly Dictionary<string, string> DescriptionTransfers = new(StringComparer.Ordinal)
    {
        ["srgb"] = "srgb",
        ["gamma 2.2"] = "gamma22",
        ["gamma 2.4"] = "gamma24",
        ["bt.1886"] = "bt1886",
    };

    /// <summary>The note that goes with a self-check.</summary>
    public const string SelfCheckNote = "profcheck validates the forward (AtoB) characterization fit, which fine-tuning leaves untouched by design; identical numbers confirm the tune did not disturb the fitted model. The output-side change is shown by the measured grey comparison below.";

    private const double RefNits = 203.0;

    /// <summary>The 203 cd/m2 diffuse white colour acceptance is judged against when the profile aims at D65.</summary>
    private static readonly CieXyz LabWhite = new(0.95047 * RefNits, 1.0 * RefNits, 1.08883 * RefNits);

    /// <summary>D65 XYZ at Y = 1 as used for the Bradford adaptation into the D50 PCS.</summary>
    private static readonly CieXyz D65White = new(0.9504559, 1.0, 1.0890578);

    /// <summary>XYZ to BT.2020 RGB at the precision of the fine-tune acceptance metric.</summary>
    private static readonly Matrix3 XyzToRgb2020 = new(
        1.7166512, -0.3556708, -0.2533663,
        -0.6666844, 1.6164812, 0.0157685,
        0.0176399, -0.0427706, 0.9421031);

    /// <summary>BT.2020 RGB to XYZ, the wire matrix of Windows HDR.</summary>
    private static readonly Matrix3 Bt2020Wire = new(
        0.6369580, 0.1446169, 0.1688810,
        0.2627002, 0.6779981, 0.0593017,
        0.0000000, 0.0280727, 1.0609851);

    // ---- Capability ----

    /// <summary>
    /// Whether a profile can be fine-tuned: it embeds its characterization (targ) and has a stage
    /// to edit (a B2A0 cLUT or an MHC2 tag). The tune mode is hdr10 when the CICP tag names PQ or
    /// HLG, or (without CICP) the MHC2 calibrated peak is 250 cd/m2 or more; otherwise sdr.
    /// </summary>
    public static FineTuneCapability Inspect(byte[] profile)
    {
        Dictionary<string, byte[]> tags;
        try
        {
            tags = IccFile.TagMap(profile);
        }
        catch (IccProfileException)
        {
            return new FineTuneCapability(false, "sdr", false, false, false);
        }
        bool clut = tags.ContainsKey("B2A0"), mhc2 = tags.ContainsKey("MHC2");
        bool tunable = tags.ContainsKey("targ") && (clut || mhc2);
        // A CICP tag that names an SDR transfer (an ICC v4.4 SDR build) is not an HDR marker; the
        // tuner itself evaluates such a profile as SDR, so the ladder must be measured in SDR too.
        return new FineTuneCapability(tunable, IccFile.SignalMode(tags), tunable, clut, mhc2);
    }

    /// <summary>The capability of a profile file; not tunable when it cannot be read.</summary>
    public static FineTuneCapability Inspect(string path)
    {
        try
        {
            return Inspect(File.ReadAllBytes(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new FineTuneCapability(false, "sdr", false, false, false);
        }
    }

    // ---- Self-check ----

    /// <summary>The ArgyllCMS profcheck self-check, run through <paramref name="runner"/>.</summary>
    public static IccFineTuneProfileCheck ArgyllProfileCheck(IArgyllRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        return async (ti3Path, profilePath, cancellationToken) =>
        {
            if (!runner.HasTool("profcheck")) return null;
            var result = await runner.RunAsync("profcheck", ["-k", ti3Path, profilePath], Path.GetDirectoryName(ti3Path) ?? ".",
                TimeSpan.FromSeconds(600), cancellationToken).ConfigureAwait(false);
            return ParseProfileFit(result.Output);
        };
    }

    [GeneratedRegex(@"avg\.?\s*=\s*([0-9.]+)")]
    private static partial Regex AveragePattern();

    [GeneratedRegex(@"max\.?\s*=\s*([0-9.]+)")]
    private static partial Regex PeakPattern();

    /// <summary>The last "avg = " and "max = " values on profcheck output lines that contain both "avg" and "=".</summary>
    public static FineTuneProfileFit ParseProfileFit(string? output)
    {
        double? average = null, peak = null;
        foreach (var line in (output ?? "").Split('\n'))
        {
            var low = line.ToLowerInvariant();
            if (!low.Contains("avg", StringComparison.Ordinal) || !low.Contains('=', StringComparison.Ordinal)) continue;
            var foundAverage = AveragePattern().Match(low);
            var foundPeak = PeakPattern().Match(low);
            if (foundAverage.Success && double.TryParse(foundAverage.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)) average = a;
            if (foundPeak.Success && double.TryParse(foundPeak.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) peak = p;
        }
        return new FineTuneProfileFit(average, peak);
    }

    // ---- Entry points ----

    /// <summary>
    /// Runs one fine-tune pass and blocks until it ends. See <see cref="RunAsync"/>.
    /// </summary>
    public static FineTuneResult Run(FineTuneRequest request, string outputDirectory, IccFineTuneProfileCheck? profileCheck = null) =>
        RunAsync(request, outputDirectory, profileCheck).GetAwaiter().GetResult();

    /// <summary>
    /// Runs one fine-tune pass: writes "&lt;stem&gt;.icc" and "&lt;stem&gt;.icc.finetune.json" into
    /// <paramref name="outputDirectory"/>, or nothing when the ladder has converged. Problems with
    /// the profile or the readings come back as a result with status "error" and a message.
    /// </summary>
    /// <param name="request">The parent profile, readings and options.</param>
    /// <param name="outputDirectory">Where the tuned profile and session files go.</param>
    /// <param name="profileCheck">The before/after self-check, or null to skip it.</param>
    /// <param name="cancellationToken">Stops the self-check.</param>
    public static async Task<FineTuneResult> RunAsync(FineTuneRequest request, string outputDirectory, IccFineTuneProfileCheck? profileCheck = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(outputDirectory);
        try
        {
            if (string.IsNullOrEmpty(request.ParentPath) || !File.Exists(request.ParentPath)) throw new IccProfileException("ICC profile not found");
            Directory.CreateDirectory(outputDirectory);
            var stem = OutputStem(request.ParentPath, outputDirectory, request.OutputStem);
            var pass = Tune(request, stem, outputDirectory);
            if (pass.Converged) return pass.Result;
            var selfCheck = profileCheck is null ? null : await SelfCheckAsync(profileCheck, pass.TargText, request.ParentPath, pass.Result.OutputPath!, cancellationToken).ConfigureAwait(false);
            var result = pass.Result with { SelfCheck = selfCheck };
            await File.WriteAllTextAsync(result.OutputPath + ".finetune.json", JsonSerializer.Serialize(result, ResultJson), Encoding.ASCII, cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (Exception error) when (error is IccProfileException or IOException or UnauthorizedAccessException or KeyNotFoundException or FormatException)
        {
            return FineTuneResult.Failure(error.Message);
        }
        catch (Exception error) when (error is IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            // A table that does not match its declared layout.
            return FineTuneResult.Failure("Profile fine-tuning failed");
        }
    }

    /// <summary>The JSON form of results: snake_case keys, nulls written.</summary>
    public static JsonSerializerOptions ResultJson { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
    };

    private static async Task<FineTuneSelfCheck?> SelfCheckAsync(IccFineTuneProfileCheck check, string targText, string parentPath, string outputPath, CancellationToken cancellationToken)
    {
        var work = Path.Combine(Path.GetTempPath(), "tpgc-ftcheck-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(work);
        try
        {
            var ti3Path = Path.Combine(work, "check.ti3");
            await File.WriteAllTextAsync(ti3Path, targText, Encoding.ASCII, cancellationToken).ConfigureAwait(false);
            var before = await check(ti3Path, parentPath, cancellationToken).ConfigureAwait(false);
            var after = await check(ti3Path, outputPath, cancellationToken).ConfigureAwait(false);
            if (before?.Average is not { } beforeAverage || after?.Average is not { } afterAverage) return null;
            return new FineTuneSelfCheck
            {
                BeforeAvg = beforeAverage,
                BeforePeak = before.Peak,
                AfterAvg = afterAverage,
                AfterPeak = after.Peak,
                Note = SelfCheckNote,
            };
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A locked temporary file is left for the system to clear.
            }
        }
    }

    // ---- Profile access ----

    private static Dictionary<string, (int Offset, int Size)> TagTable(byte[] data)
    {
        if (data.Length < 132) throw new IccProfileException("The file is not a valid ICC profile");
        uint count = Be32(data, 128);
        if (count > 1024 || 132 + count * 12 > data.Length) throw new IccProfileException("ICC tag table is invalid");
        var tags = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
        {
            int start = 132 + index * 12;
            var signature = Encoding.Latin1.GetString(data, start, 4);
            uint offset = Be32(data, start + 4), size = Be32(data, start + 8);
            if (offset + (long)size > data.Length) throw new IccProfileException("ICC tag data is invalid");
            tags[signature] = ((int)offset, (int)size);
        }
        return tags;
    }

    private static string ReadTextTag(byte[] data, Dictionary<string, (int Offset, int Size)> tags, string signature)
    {
        if (!tags.TryGetValue(signature, out var entry)) return "";
        return IccFile.ReadText(data.AsSpan(entry.Offset, entry.Size).ToArray()) ?? "";
    }

    [GeneratedRegex(@"\(SDR(?:\s+MHC2)?,\s*([^)]+)\)\s*$")]
    private static partial Regex DescriptionMarker();

    /// <summary>
    /// The SDR transfer named by a "(SDR, &lt;label&gt;)" or "(SDR MHC2, &lt;label&gt;)" marker at the
    /// end of an ICC description, or "" when there is none.
    /// </summary>
    public static string TransferFromDescription(string? text)
    {
        var found = DescriptionMarker().Match((text ?? "").Trim());
        if (!found.Success) return "";
        return DescriptionTransfers.GetValueOrDefault(found.Groups[1].Value.Trim().ToLowerInvariant(), "");
    }

    private static string TransferFromSidecar(string parentPath, string suffix, string[] keys)
    {
        JsonElement record;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(parentPath + suffix, Encoding.UTF8));
            record = document.RootElement.Clone();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return "";
        }
        foreach (var key in keys)
        {
            if (record.ValueKind != JsonValueKind.Object || !record.TryGetProperty(key, out var next)) return "";
            record = next;
        }
        var value = record.ValueKind switch
        {
            JsonValueKind.String => record.GetString() ?? "",
            JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => "",
            _ => record.GetRawText(),
        };
        value = value.ToLowerInvariant();
        return SdrTransfers.Contains(value) ? value : "";
    }

    /// <summary>
    /// The SDR transfer the parent profile was built against, and where it came from: the request,
    /// the validation sidecar, the measurements sidecar, the ICC description, or gamma22 by default.
    /// sRGB and pure 2.2 differ by a factor of three at 5% drive, so an unresolved transfer would
    /// chase an error that exists only in the target model.
    /// </summary>
    private static (string Transfer, string Source) ResolveTransfer(FineTuneRequest request, byte[] data, Dictionary<string, (int Offset, int Size)> tags)
    {
        var requested = (request.TargetTransfer ?? "").ToLowerInvariant();
        if (SdrTransfers.Contains(requested)) return (requested, "request");
        var found = TransferFromSidecar(request.ParentPath, ".validation.json", ["target_transfer"]);
        if (found.Length > 0) return (found, "validation");
        found = TransferFromSidecar(request.ParentPath, ".measurements.json", ["build_config", "target_transfer"]);
        if (found.Length > 0) return (found, "measurements");
        found = TransferFromDescription(ReadTextTag(data, tags, "desc"));
        if (found.Length > 0) return (found, "description");
        return ("gamma22", "default");
    }

    private static (string[] Format, List<string[]> Rows, string Text) ParseTarg(byte[] data, Dictionary<string, (int Offset, int Size)> tags)
    {
        var (offset, size) = tags["targ"];
        var text = Encoding.Latin1.GetString(data, offset + 8, Math.Max(0, size - 8));
        string[]? format = null;
        var rows = new List<string[]>();
        bool inData = false, take = false;
        foreach (var line in Regex.Split(text, "\r\n|\r|\n"))
        {
            if (line.StartsWith("BEGIN_DATA_FORMAT", StringComparison.Ordinal))
            {
                take = true;
                continue;
            }
            if (take)
            {
                format = Split(line);
                take = false;
                continue;
            }
            if (line.Trim() == "BEGIN_DATA")
            {
                inData = true;
                continue;
            }
            if (line.Trim() == "END_DATA")
            {
                inData = false;
                continue;
            }
            if (inData && Split(line) is { Length: > 0 } fields) rows.Add(fields);
        }
        return (format ?? [], rows, text);
    }

    private static string[] Split(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new IccProfileException("The embedded characterization has an unreadable value");

    private static int Field(string[] format, string name)
    {
        int index = Array.IndexOf(format, name);
        if (index < 0) throw new IccProfileException("The embedded characterization lacks the " + name + " field");
        return index;
    }

    private static double R3(double value) => Math.Round(value, 3, MidpointRounding.ToEven);

    private static double[] Round(IEnumerable<double> values, int digits) => values.Select(v => Math.Round(v, digits, MidpointRounding.ToEven)).ToArray();

    private static double DeItp(double[] a, double[] b) => ColorDifference.DeltaEItp(new CieXyz(a[0], a[1], a[2]), new CieXyz(b[0], b[1], b[2]));

    /// <summary>CIEDE2000 against a 203 cd/m2 diffuse white, the metric colour acceptance is judged in.</summary>
    private static double De2000(double[] a, double[] b, CieXyz labWhite) =>
        ColorDifference.DeltaE2000(new CieXyz(a[0], a[1], a[2]), new CieXyz(b[0], b[1], b[2]), labWhite, LabRatioPolicy.RatioFloor1eMinus9);

    /// <summary>
    /// Maps D65 wire colorimetry to the gamut the profile asks the display for: the wire primaries with
    /// the target white in place of D65. Null for D65.
    /// </summary>
    private static Matrix3? WireWhiteAdaptation(bool hdr, Chromaticity white)
    {
        if (white == Illuminants.D65) return null;
        (double X, double Y)[] primaries = hdr ? [(0.708, 0.292), (0.170, 0.797), (0.131, 0.046)] : [(0.640, 0.330), (0.300, 0.600), (0.150, 0.060)];
        static Matrix3 From(double[][] m) => new(m[0][0], m[0][1], m[0][2], m[1][0], m[1][1], m[1][2], m[2][0], m[2][1], m[2][2]);
        return Inverse(From(WindowsHdrMhc2.WireMatrix(hdr))) is { } inverse ? From(WindowsHdrMhc2.XyMatrix(primaries, (white.X, white.Y))) * inverse : null;
    }

    // ---- Neutral samples ----

    private sealed class NeutralSample
    {
        public double Code;
        public double Request;
        public double Target;
        public double MeasuredY;
        public double[] Measured = [];
        public bool Rolloff;
        public double DeItp;
        public double[] Gains = [];
        public double[] Effective = [];
        public bool Mhc2Endpoint;
    }

    private sealed class ColorSample
    {
        public double[] Measured = [];
        public double[] Target = [];
        public int LevelIndex;
    }

    /// <summary>
    /// Makes MHC2 residuals match what the hardware can distinguish. The HDR shoulder is one
    /// physical output state, so it gets one robust white-balance correction; the exact maximum-code
    /// sample is kept out of that pool and corrected raise-only. In the toe, broad trends are kept
    /// but point chroma below the meter's reliable floor is suppressed and neighbours are smoothed
    /// in log-gain space.
    /// </summary>
    private static void RegularizeMhc2NeutralSamples(List<NeutralSample> samples, double damping)
    {
        var plateau = samples.Where(s => s.Rolloff).ToList();
        NeutralSample? endpoint = null;
        foreach (var sample in plateau)
        {
            if (endpoint is null || sample.Code > endpoint.Code) endpoint = sample;
        }
        if (endpoint is not null && endpoint.Code < 0.999) endpoint = null;
        var plateauBody = plateau.Where(s => !ReferenceEquals(s, endpoint)).ToList();
        if (plateau.Count > 0)
        {
            var pool = plateauBody.Count > 0 ? plateauBody : plateau;
            double peak = pool.Max(s => s.MeasuredY);
            var stable = pool.Where(s => s.MeasuredY >= 0.985 * peak).ToList();
            if (stable.Count < 3) stable = pool;
            var pooled = Enumerable.Range(0, 3).Select(channel => Math.Exp(Median(stable.Select(s => Math.Log(Math.Max(s.Gains[channel], 1e-6)))))).ToArray();
            double top = pooled.Max();
            pooled = pooled.Select(g => g / top).ToArray();
            foreach (var sample in plateauBody) sample.Gains = pooled.ToArray();
            if (endpoint is not null)
            {
                // The shoulder cannot be lowered below the held body, so express the same ratio by
                // raising the weak channels instead.
                double floor = Math.Max(endpoint.Gains.Min(), 1e-6);
                endpoint.Gains = endpoint.Gains.Select(g => Math.Min(1.12, g / floor)).ToArray();
                endpoint.Mhc2Endpoint = true;
            }
        }

        var body = samples.Where(s => !s.Rolloff).ToList();
        var original = new Dictionary<double, double[]>();
        foreach (var sample in body) original[sample.Code] = sample.Gains.Select(g => Math.Log(Math.Max(g, 1e-6))).ToArray();
        foreach (var sample in body)
        {
            // Above 45% the meter has ample signal and the response changes fast near the knee.
            if (sample.Code > 0.45) continue;
            var weightedChroma = new double[3];
            double weightSum = 0.0;
            foreach (var neighbour in body)
            {
                double distance = Math.Abs(neighbour.Code - sample.Code);
                if (distance >= 0.101) continue;
                double kernel = Math.Max(0.0, 1.0 - distance / 0.101);
                double neighbourSignal = Math.Max(neighbour.Target, neighbour.MeasuredY);
                double reliability = Smoothstep((neighbourSignal - 0.12) / 0.88);
                double weight = kernel * (0.20 + 0.80 * reliability);
                var logs = original[neighbour.Code];
                double neighbourCommon = (logs[0] + logs[1] + logs[2]) / 3.0;
                for (int channel = 0; channel < 3; channel++) weightedChroma[channel] += weight * (logs[channel] - neighbourCommon);
                weightSum += weight;
            }
            if (weightSum <= 0.0) continue;
            var ownLogs = original[sample.Code];
            double common = (ownLogs[0] + ownLogs[1] + ownLogs[2]) / 3.0;
            var chroma = weightedChroma.Select(v => v / weightSum).ToArray();
            double signal = Math.Max(sample.Target, sample.MeasuredY);
            // Luminance becomes useful before chromaticity; below 0.12 cd/m2 both are left alone.
            double luminanceStrength = Smoothstep((signal - 0.12) / 0.68);
            double chromaStrength = Smoothstep((signal - 0.25) / 1.75);
            sample.Gains = Enumerable.Range(0, 3).Select(channel => Math.Exp(common * luminanceStrength + chroma[channel] * chromaStrength)).ToArray();
        }

        foreach (var sample in samples) sample.Effective = sample.Gains.Select(g => 1.0 + damping * (g - 1.0)).ToArray();
    }

    /// <summary>
    /// A small measured-XYZ to target-XYZ correction for MHC2, which has no 3D table. Samples are
    /// fitted chromaticity-normalised with a weak identity prior, the target white is kept invariant and the move
    /// per pass is bounded. Null when there are too few samples or the ΔE2000 gain is negligible.
    /// </summary>
    private static Matrix3? Mhc2ResidualMatrix(List<(double[] Measured, double[] Target)> samples, double damping, double[] white, CieXyz labWhite)
    {
        if (samples.Count < 6) return null;
        var gram = new double[3, 3];
        var cross = new double[3, 3];
        foreach (var (measured, target) in samples)
        {
            double scale = Math.Max(target[1], 1e-6);
            var m = measured.Select(v => v / scale).ToArray();
            var t = target.Select(v => v / scale).ToArray();
            for (int row = 0; row < 3; row++)
            {
                for (int column = 0; column < 3; column++)
                {
                    gram[row, column] += m[row] * m[column];
                    cross[row, column] += t[row] * m[column];
                }
            }
        }
        const double ridge = 0.25;
        for (int index = 0; index < 3; index++)
        {
            gram[index, index] += ridge;
            cross[index, index] += ridge;
        }
        if (Inverse(ToMatrix(gram)) is not { } inverse) return null;
        var fitted = ToArray(ToMatrix(cross) * inverse);
        double whiteNorm = white.Sum(v => v * v);
        // Project onto C * white = white so colour reads cannot fight the neutral ladder.
        var fittedWhite = Apply(ToMatrix(fitted), white);
        var whiteError = Enumerable.Range(0, 3).Select(row => white[row] - fittedWhite[row]).ToArray();
        for (int row = 0; row < 3; row++) for (int column = 0; column < 3; column++) fitted[row, column] += whiteError[row] * white[column] / whiteNorm;
        var delta = new double[3, 3];
        for (int row = 0; row < 3; row++) for (int column = 0; column < 3; column++) delta[row, column] = damping * (fitted[row, column] - (row == column ? 1.0 : 0.0));
        // Re-project the damped delta so it has exactly zero effect on white.
        var drift = Apply(ToMatrix(delta), white);
        for (int row = 0; row < 3; row++) for (int column = 0; column < 3; column++) delta[row, column] -= drift[row] * white[column] / whiteNorm;
        const double diagonalBound = 0.04, crossBound = 0.025;
        double limit = 1.0;
        for (int row = 0; row < 3; row++)
        {
            for (int column = 0; column < 3; column++)
            {
                double bound = row == column ? diagonalBound : crossBound;
                if (Math.Abs(delta[row, column]) > bound) limit = Math.Min(limit, bound / Math.Abs(delta[row, column]));
            }
        }
        var correctionArray = new double[3, 3];
        for (int row = 0; row < 3; row++) for (int column = 0; column < 3; column++) correctionArray[row, column] = (row == column ? 1.0 : 0.0) + delta[row, column] * limit;
        var correction = ToMatrix(correctionArray);
        if (Inverse(correction) is null) return null;
        double beforeMean = samples.Sum(s => De2000(s.Measured, s.Target, labWhite)) / samples.Count;
        double afterMean = samples.Sum(s => De2000(Apply(correction, s.Measured), s.Target, labWhite)) / samples.Count;
        // A least-squares XYZ improvement is not automatically a perceptual one.
        double minimumGain = Math.Max(0.01, beforeMean * 0.01);
        if (afterMean > beforeMean - minimumGain) return null;
        return correction;
    }

    private static Matrix3 ToMatrix(double[,] m) => new(m[0, 0], m[0, 1], m[0, 2], m[1, 0], m[1, 1], m[1, 2], m[2, 0], m[2, 1], m[2, 2]);

    private static double[,] ToArray(Matrix3 m) => new[,] { { m.M00, m.M01, m.M02 }, { m.M10, m.M11, m.M12 }, { m.M20, m.M21, m.M22 } };

    /// <summary>The complete neutral-axis output of Windows HDR MHC2 (matrix then curves) as three curves.</summary>
    private static double[][] Mhc2NeutralCurves(Matrix3 matrix, IReadOnlyList<double[]> adjustmentLuts, int entries = 4096)
    {
        var inverseWire = Inverse(Bt2020Wire) ?? throw new IccProfileException("BT.2020 wire matrix is invalid");
        var curves = new[] { new double[entries], new double[entries], new double[entries] };
        for (int index = 0; index < entries; index++)
        {
            double position = index / (double)(entries - 1);
            double linearValue = PqToNits(position) / 10000.0;
            var target = Apply(inverseWire, Apply(matrix, Apply(Bt2020Wire, [linearValue, linearValue, linearValue])));
            for (int channel = 0; channel < 3; channel++)
            {
                double encoded = NitsToPq(Math.Max(0.0, target[channel]) * 10000.0);
                encoded = SampleUniform(adjustmentLuts[channel], encoded);
                curves[channel][index] = Math.Max(0.0, Math.Min(1.0, encoded));
            }
        }
        return curves.Select(c => IsotonicValues(c)).ToArray();
    }

    /// <summary>Replaces C_old(base) with C_new(base) in every mft2 B2A output shaper.</summary>
    private static void RemapB2aOutputCalibration(byte[] data, Dictionary<string, (int Offset, int Size)> tags, double[][] oldCurves, double[][] newCurves)
    {
        bool changed = false;
        foreach (var tag in new[] { "B2A0", "B2A1" })
        {
            if (!tags.TryGetValue(tag, out var entry)) continue;
            var (off, size) = entry;
            if (size < 52 || Encoding.Latin1.GetString(data, off, 4) != "mft2") continue;
            int inputs = data[off + 8], outputs = data[off + 9], grid = data[off + 10];
            int inEntries = Be16(data, off + 48), outEntries = Be16(data, off + 50);
            if (inputs != 3 || outputs != 3 || grid < 2 || Math.Min(inEntries, outEntries) < 2) continue;
            long outOff = off + 52 + inputs * inEntries * 2 + (long)Math.Pow(grid, inputs) * outputs * 2;
            if (outOff + outputs * outEntries * 2 > off + size) throw new IccProfileException("The profile has a truncated B2A output shaper");
            for (int channel = 0; channel < 3; channel++)
            {
                int @base = (int)outOff + channel * outEntries * 2;
                int previous = 0;
                for (int index = 0; index < outEntries; index++)
                {
                    double composed = Be16(data, @base + index * 2) / 65535.0;
                    double raw = InvertValues(oldCurves[channel], composed);
                    double updated = SampleUniform(newCurves[channel], raw);
                    int value = Math.Max(previous, Code16(updated));
                    Put16(data, @base + index * 2, value);
                    previous = value;
                }
            }
            changed = true;
        }
        if (!changed) throw new IccProfileException("The profile lacks the B2A shapers required by its calibration contract");
    }

    private static double[] InterpolateGains(List<(double Position, double[] Gains)> points, double position)
    {
        if (position <= points[0].Position) return points[0].Gains;
        for (int i = 1; i < points.Count; i++)
        {
            if (points[i].Position >= position)
            {
                var (n0, g0) = points[i - 1];
                var (n1, g1) = points[i];
                double t = n1 == n0 ? 0.0 : (position - n0) / (n1 - n0);
                return [g0[0] + t * (g1[0] - g0[0]), g0[1] + t * (g1[1] - g0[1]), g0[2] + t * (g1[2] - g0[2])];
            }
        }
        return points[^1].Gains;
    }

    /// <summary>The PQ roll-off target used when measuring and scoring the grey ladder.</summary>
    internal static double HdrGreyTarget(double code, double mastering, double displayPeak) =>
        Bt2390Tonemap(Math.Min(PqToNits(code), mastering), mastering, 0.995 * displayPeak);

    /// <summary>
    /// Port of the WebUI BT.2390 EETF: a Hermite spline in the normalised PQ domain from the
    /// mastering peak into the display peak. Unlike <see cref="TransferFunctions.Bt2390ToneMap"/>
    /// the result is not capped at the display peak and zero encodes to PQ's true value.
    /// </summary>
    private static double Bt2390Tonemap(double source, double masterPeak, double displayPeak)
    {
        if (masterPeak <= 0.0 || displayPeak <= 0.0) return source;
        if (displayPeak >= masterPeak) return Math.Min(source, masterPeak);
        if (source <= 0.0) return 0.0;
        double emax = NitsToPq(masterPeak);
        if (emax <= 0.0) return source;
        double e1 = NitsToPq(source) / emax;
        double maxLum = NitsToPq(displayPeak) / emax;
        double knee = 1.5 * maxLum - 0.5;
        double e2;
        if (e1 < knee || knee >= 1.0)
        {
            e2 = e1;
        }
        else
        {
            double t = (e1 - knee) / (1.0 - knee);
            double t2 = t * t, t3 = t2 * t;
            e2 = (2.0 * t3 - 3.0 * t2 + 1.0) * knee + (t3 - 2.0 * t2 + t) * (1.0 - knee) + (-2.0 * t3 + 3.0 * t2) * maxLum;
        }
        return PqToNits(e2 * emax);
    }

    private sealed record PassOutput(FineTuneResult Result, bool Converged, string TargText);

    private sealed class NeutralKeyComparer : IComparer<(double Code, double[] Xyz)>
    {
        public static readonly NeutralKeyComparer Instance = new();

        public int Compare((double Code, double[] Xyz) a, (double Code, double[] Xyz) b)
        {
            int order = a.Code.CompareTo(b.Code);
            for (int i = 0; order == 0 && i < 3; i++) order = a.Xyz[i].CompareTo(b.Xyz[i]);
            return order;
        }
    }

    /// <summary>The fine-tune pass itself: reads, decides, edits and writes the profile.</summary>
    private static PassOutput Tune(FineTuneRequest request, string outputStem, string outputDirectory)
    {
        var parentPath = request.ParentPath;
        double damping = Math.Max(0.1, Math.Min(1.0, request.Damping));
        var data = File.ReadAllBytes(parentPath);
        var tags = TagTable(data);
        var measuredProfileData = data.ToArray();
        if (!tags.ContainsKey("targ") || !tags.ContainsKey("lumi")) throw new IccProfileException("The profile lacks the embedded characterization fine-tune needs");
        double lumi = S15(data, tags["lumi"].Offset + 12);
        var (fmt, rows, targText) = ParseTarg(data, tags);
        bool hasMhc2 = tags.ContainsKey("MHC2");
        var calibrationContract = ReadTextTag(data, tags, "pGCm");
        bool mirrorsMhc2InB2a = calibrationContract == "mhc2+b2a-shapers";
        var (transfer, transferSource) = ResolveTransfer(request, data, tags);

        // Grey residuals from the fine-tune reads.
        var reads = new List<(double Code, double Y, double X, double Z)>();
        foreach (var row in request.Readings)
        {
            if (row.Error) continue;
            if (!(row.RCode == row.GCode && row.GCode == row.BCode) || row.InputMax <= 0) continue;
            double maximum = row.InputMax;
            double code = row.RCode / maximum;
            if (!(code > 0.0)) continue;
            reads.Add((code, row.Y, row.X, row.Z));
        }
        if (reads.Count < 8) throw new IccProfileException("Fine tuning needs at least 8 valid neutral reads");
        reads.Sort();

        // Collapse repeats to medians by luminance; X and Z travel with it.
        var grouped = new List<(double Code, List<(double Y, double X, double Z)> Samples)>();
        foreach (var (code, y, x, z) in reads)
        {
            if (grouped.Count > 0 && Math.Abs(code - grouped[^1].Code) < 1e-6) grouped[^1].Samples.Add((y, x, z));
            else grouped.Add((code, [(y, x, z)]));
        }

        // The measured neutral response and native primaries of the embedded characterization.
        int ri = Field(fmt, "RGB_R"), gi = Field(fmt, "RGB_G"), bi = Field(fmt, "RGB_B");
        int xi = Field(fmt, "XYZ_X"), yi = Field(fmt, "XYZ_Y"), zi = Field(fmt, "XYZ_Z");
        var neutralXyz = rows
            .Where(r => Math.Abs(Number(r[ri]) - Number(r[gi])) < 0.3 && Math.Abs(Number(r[gi]) - Number(r[bi])) < 0.3)
            .Select(r => (Code: (Number(r[ri]) + Number(r[gi]) + Number(r[bi])) / 300.0,
                          Xyz: new[] { Number(r[xi]) * lumi / 100.0, Number(r[yi]) * lumi / 100.0, Number(r[zi]) * lumi / 100.0 }))
            .ToList();
        neutralXyz.Sort(NeutralKeyComparer.Instance);
        var neutral = neutralXyz.Select(n => (Code: n.Code, Y: n.Xyz[1])).ToList();
        if (neutral.Count < 4) throw new IccProfileException("The embedded characterization has no neutral axis");
        double ymax = neutral.Max(n => n.Y);
        double ymin = neutral.Min(n => n.Y);

        double NeutralAt(double codeValue)
        {
            var (prevCode, prevY) = neutral[0];
            foreach (var (codeI, yI) in neutral.Skip(1))
            {
                if (codeI >= codeValue)
                {
                    double span = codeI - prevCode;
                    double t = span <= 0 ? 0.0 : (codeValue - prevCode) / span;
                    return prevY + t * (yI - prevY);
                }
                (prevCode, prevY) = (codeI, yI);
            }
            return neutral[^1].Y;
        }

        // HDR or SDR? Only a PQ or HLG cicp marks HDR, an SDR cicp marks SDR, and anything else is
        // settled by the embedded neutral response: at half drive a PQ panel sits near pq(0.5) =
        // 92 cd/m2 whatever its peak, an SDR panel near white * 0.5^2.2.
        int? cicpTransfer = tags.TryGetValue("cicp", out var cicpEntry) ? data[cicpEntry.Offset + 9] : null;
        bool isHdr;
        if (cicpTransfer is 16 or 18) isHdr = true;
        else if (cicpTransfer is 1 or 4 or 6 or 8 or 13 or 14 or 15) isHdr = false;
        else
        {
            double measuredHalf = Math.Max(NeutralAt(0.5), 1e-6);
            double pqErr = Math.Abs(Math.Log(measuredHalf / Math.Max(PqToNits(0.5), 1e-6)));
            double sdrHalf = Math.Max(ymin + (lumi - ymin) * Math.Pow(0.5, 2.2), 1e-6);
            double sdrErr = Math.Abs(Math.Log(measuredHalf / sdrHalf));
            isHdr = pqErr < sdrErr;
        }

        var primaries = new Dictionary<int, (double Drive, double[] Xyz)>();
        foreach (var r in rows)
        {
            var drive = new[] { Number(r[ri]), Number(r[gi]), Number(r[bi]) };
            for (int ch = 0; ch < 3; ch++)
            {
                double others = Enumerable.Range(0, 3).Where(k => k != ch).Max(k => drive[k]);
                if (drive[ch] >= 99.0 && others <= 0.5)
                {
                    if (!primaries.TryGetValue(ch, out var current) || drive[ch] > current.Drive)
                    {
                        primaries[ch] = (drive[ch], [Number(r[xi]) * lumi / 100.0, Number(r[yi]) * lumi / 100.0, Number(r[zi]) * lumi / 100.0]);
                    }
                }
            }
        }
        Matrix3? primaryMatrix = null;
        Matrix3 primaryInverse = default;
        List<(double X, double Y)>[]? panelChannelSamples = null;
        if (primaries.Count == 3)
        {
            var cols = Enumerable.Range(0, 3).Select(ch => primaries[ch].Xyz).ToArray();
            var candidate = new Matrix3(cols[0][0], cols[1][0], cols[2][0], cols[0][1], cols[1][1], cols[2][1], cols[0][2], cols[1][2], cols[2][2]);
            if (Inverse(candidate) is { } inverse)
            {
                primaryMatrix = candidate;
                primaryInverse = inverse;
                // MHC2 curves output raw panel drive, not PQ light. Recover each physical channel's
                // response from the embedded neutral ramp so a gain can be inverted in that domain.
                var blackXyz = neutralXyz[0].Xyz;
                var axes = new Matrix3(
                    primaries[0].Xyz[0] - blackXyz[0], primaries[1].Xyz[0] - blackXyz[0], primaries[2].Xyz[0] - blackXyz[0],
                    primaries[0].Xyz[1] - blackXyz[1], primaries[1].Xyz[1] - blackXyz[1], primaries[2].Xyz[1] - blackXyz[1],
                    primaries[0].Xyz[2] - blackXyz[2], primaries[1].Xyz[2] - blackXyz[2], primaries[2].Xyz[2] - blackXyz[2]);
                if (Inverse(axes) is { } axesInverse)
                {
                    var rawSamples = new[] { new List<(double, double)>(), new List<(double, double)>(), new List<(double, double)>() };
                    foreach (var (code, xyz) in neutralXyz)
                    {
                        var response = Apply(axesInverse, [xyz[0] - blackXyz[0], xyz[1] - blackXyz[1], xyz[2] - blackXyz[2]]);
                        for (int channel = 0; channel < 3; channel++) rawSamples[channel].Add((code, Math.Max(0.0, response[channel])));
                    }
                    var fitted = rawSamples.Select(s => IsotonicChannelSamples(s)).ToArray();
                    if (fitted.All(curve => curve is not null)) panelChannelSamples = fitted.Select(f => f!.Select(p => (p.Code, p.Response)).ToList()).ToArray();
                }
            }
        }

        double[] ChannelGains(double[] measuredXyz, double[] targetXyz)
        {
            if (primaryMatrix is not null)
            {
                var rgbM = Apply(primaryInverse, measuredXyz);
                var rgbT = Apply(primaryInverse, targetXyz);
                if (rgbM.Min() > 1e-6) return Enumerable.Range(0, 3).Select(k => Math.Max(0.5, Math.Min(2.0, rgbT[k] / rgbM[k]))).ToArray();
            }
            double ratio = Math.Max(0.5, Math.Min(2.0, targetXyz[1] / Math.Max(measuredXyz[1], 1e-9)));
            return [ratio, ratio, ratio];
        }

        double SdrTargetFor(string name, double code)
        {
            double linear;
            if (name == "srgb") linear = TransferFunctions.SrgbDecode(code);
            else if (name == "gamma24") linear = Math.Pow(code, 2.4);
            else if (name == "bt1886")
            {
                const double gamma = 2.4;
                double lw = lumi, lb = Math.Max(0.0, ymin);
                double a = Math.Pow(Math.Pow(lw, 1.0 / gamma) - Math.Pow(lb, 1.0 / gamma), gamma);
                double b = Math.Pow(lb, 1.0 / gamma) / Math.Max(Math.Pow(lw, 1.0 / gamma) - Math.Pow(lb, 1.0 / gamma), 1e-9);
                return a * Math.Pow(Math.Max(code + b, 0.0), gamma);
            }
            else linear = Math.Pow(code, 2.2);
            return ymin + (lumi - ymin) * linear;
        }

        double SdrTarget(double code) => SdrTargetFor(transfer, code);

        var whiteTarget = request.TargetWhite is { IsValid: true } xy ? xy : Illuminants.D65;
        double[] Neutral(double y) => [y * whiteTarget.X / whiteTarget.Y, y, y * (1 - whiteTarget.X - whiteTarget.Y) / whiteTarget.Y];
        // Colour errors are judged against the white the profile aims at.
        var labWhite = whiteTarget == Illuminants.D65 ? LabWhite
            : new CieXyz(RefNits * whiteTarget.X / whiteTarget.Y, RefNits, RefNits * (1 - whiteTarget.X - whiteTarget.Y) / whiteTarget.Y);
        var whiteAdaptation = WireWhiteAdaptation(isHdr, whiteTarget);
        double mastering = 1000.0;
        foreach (var row in request.Readings)
        {
            if (row.MaxLuma is { } candidate && candidate > 0.0)
            {
                mastering = candidate;
                break;
            }
        }

        double LevelTargetNits(double code)
        {
            // The verification chart's target: PQ decode capped at the mastering peak, rolled into
            // the profile peak with BT.2390.
            if (isHdr) return HdrGreyTarget(code, mastering, ymax);
            return Math.Min(SdrTarget(code), 0.995 * ymax);
        }

        // Colour targets for cLUT cell edits and the MHC2 residual matrix. HDR Yn is relative to the
        // mastering reference, SDR Yn to the profile white.
        var colorLevels = new List<FineTuneColorLevel>();
        var colorSamples = new List<ColorSample>();
        foreach (var row in request.ColorReadings)
        {
            if (row.Error || row.TargetYn is null) continue;
            double tx = row.TargetX, ty = row.TargetY;
            double referenceNits = isHdr ? (row.MaxLuma is { } maxLuma && maxLuma != 0 ? maxLuma : 1000.0) : lumi;
            double targetY = row.TargetYn.Value * referenceNits;
            if (ty <= 0.0 || targetY < 0.05) continue;
            var target = new[] { targetY * tx / ty, targetY, targetY * (1.0 - tx - ty) / ty };
            var measured = new[] { row.X, row.Y, row.Z };
            if (measured[1] <= 0.0) continue;
            bool reachable = true;
            if (primaryMatrix is not null)
            {
                var rgbTarget = Apply(primaryInverse, target);
                reachable = rgbTarget.Min() >= -0.02 && rgbTarget.Max() <= 1.0;
            }
            else if (targetY > 0.95 * ymax) reachable = false;
            if (!reachable) continue;
            var gains = MaskWeakChannels(ChannelGains(measured, target), measured);
            colorLevels.Add(new FineTuneColorLevel
            {
                Name = row.Name ?? "",
                TargetNits = R3(target[1]),
                MeasuredNits = R3(measured[1]),
                De2000 = R3(De2000(measured, target, labWhite)),
                Gains = Round(gains, 4),
            });
            bool chromatic = Math.Abs(tx - whiteTarget.X) > 0.002 || Math.Abs(ty - whiteTarget.Y) > 0.002;
            if (chromatic && targetY >= 0.5) colorSamples.Add(new ColorSample { Measured = measured, Target = target, LevelIndex = colorLevels.Count - 1 });
        }

        double[] MaskWeakChannels(double[] gains, double[] measured)
        {
            if (primaryMatrix is null) return gains;
            var rgbM = Apply(primaryInverse, measured);
            double strongest = rgbM.Max();
            if (!(strongest > 0)) return gains;
            return gains.Select((gain, channel) => rgbM[channel] > 0.12 * strongest ? gain : 1.0).ToArray();
        }

        double rolloffStart = 0.90 * ymax;
        var neutralSamples = new List<NeutralSample>();
        foreach (var (code, samples) in grouped)
        {
            samples.Sort();
            var (y, x, z) = samples[samples.Count / 2];
            if (y <= 0.0) continue;
            double request0 = isHdr ? PqToNits(code) : SdrTarget(code);
            double target = LevelTargetNits(code);
            if (target < 0.02) continue;
            bool inRolloff = isHdr && request0 >= rolloffStart;
            double[] gains;
            if (inRolloff)
            {
                // The panel pins the luminance here; correct only the balance.
                gains = ChannelGains([x, y, z], Neutral(y));
                double top = gains.Max();
                gains = gains.Select(g => g / top).ToArray();
            }
            else gains = ChannelGains([x, y, z], Neutral(target));
            // Convergence is judged against the absolute target below the rolloff and against the selected white
            // at the achieved luminance inside it.
            var reference = inRolloff ? Neutral(y) : Neutral(target);
            neutralSamples.Add(new NeutralSample
            {
                Code = code, Request = request0, Target = target, MeasuredY = y, Measured = [x, y, z],
                Rolloff = inRolloff, DeItp = DeItp([x, y, z], reference), Gains = gains,
            });
        }

        if (hasMhc2 && isHdr) RegularizeMhc2NeutralSamples(neutralSamples, damping);
        else foreach (var sample in neutralSamples) sample.Effective = sample.Gains.Select(g => 1.0 + damping * (g - 1.0)).ToArray();

        var levels = new List<FineTuneLevel>();
        var keyed = new List<(double Position, double[] Gains)>();
        var mhc2Keyed = new List<(double Position, double[] Gains)>();
        var shape = new List<(double Code, double Measured, double Target, bool Rolloff)>();
        foreach (var sample in neutralSamples)
        {
            var effective = sample.Effective;
            levels.Add(new FineTuneLevel
            {
                Pct = Math.Round(sample.Code * 100.0, 1, MidpointRounding.ToEven),
                TargetNits = R3(sample.Target),
                MeasuredNits = R3(sample.MeasuredY),
                Rolloff = sample.Rolloff,
                DeItp = R3(sample.DeItp),
                Gains = Round(sample.Gains, 4),
                BeforeErrPct = Math.Round((sample.MeasuredY / sample.Target - 1.0) * 100.0, 2, MidpointRounding.ToEven),
                PredictedErrPct = Math.Round((sample.MeasuredY * ((effective[0] + effective[1] + effective[2]) / 3.0) / sample.Target - 1.0) * 100.0, 2, MidpointRounding.ToEven),
            });
            keyed.Add((Math.Min(sample.Request, 0.995 * ymax), effective));
            mhc2Keyed.Add((sample.Code, effective));
            shape.Add((sample.Code, sample.MeasuredY, sample.Target, sample.Rolloff));
        }
        if (keyed.Count < 6) throw new IccProfileException("Too few usable neutral reads above the meter floor");
        keyed = keyed.OrderBy(k => k.Position).ToList();
        mhc2Keyed = mhc2Keyed.OrderBy(k => k.Position).ToList();

        // A session tolerance: when every level is already inside it, report convergence instead of
        // accumulating micro-edits pass after pass.
        double targetDe = request.TargetDe;
        double worstDe = levels.Max(l => l.DeItp);
        var inrDe = levels.Where(l => !l.Rolloff).Select(l => l.DeItp).ToList();
        var topDe = levels.Where(l => l.Rolloff).Select(l => l.DeItp).ToList();
        var beforeDe = new FineTuneBeforeDe
        {
            InrangeMean = inrDe.Count > 0 ? R3(inrDe.Sum() / inrDe.Count) : null,
            InrangeMax = inrDe.Count > 0 ? R3(inrDe.Max()) : null,
            RolloffMean = topDe.Count > 0 ? R3(topDe.Sum() / topDe.Count) : null,
            RolloffMax = topDe.Count > 0 ? R3(topDe.Max()) : null,
        };
        var chromaticDes = colorSamples.Select(s => colorLevels[s.LevelIndex].De2000).ToList();
        var colorDe = chromaticDes.Count > 0
            ? new FineTuneColorDe { Mean = R3(chromaticDes.Sum() / chromaticDes.Count), Max = R3(chromaticDes.Max()), Patches = chromaticDes.Count }
            : null;

        // The mean of the two largest errors: still dominated by the worst region, no longer vetoed
        // by one noisy reading.
        static double RobustWorst(List<double> values)
        {
            if (values.Count == 0) return 0.0;
            var ranked = values.OrderByDescending(v => v).ToList();
            return ranked.Take(2).Sum() / Math.Min(2, ranked.Count);
        }

        // A region's grade: the mean is the authority, with some worst-point pressure.
        static double BandScore(List<double> values)
        {
            if (values.Count == 0) return 0.0;
            return 0.75 * (values.Sum() / values.Count) + 0.25 * RobustWorst(values);
        }

        // Half of the absolute worst point is kept as a safety rail, so a broken isolated level
        // cannot win merely because the colour mean improved.
        double pointGuard = 0.5 * worstDe;
        double selectionScore = Math.Max(Math.Max(BandScore(inrDe), BandScore(topDe)), Math.Max(pointGuard, colorDe?.Mean ?? 0.0));
        string mode = (hasMhc2 ? "mhc2" : "b2a") + (isHdr ? "-hdr" : "-sdr");
        var checkpoint = CheckpointSession(request, outputStem, outputDirectory, measuredProfileData, selectionScore, beforeDe, parentPath, mode, colorDe, worstDe);
        int? sessionBestPass = checkpoint is not null && NumberOf(checkpoint["best_pass"]) is { } bestPass ? (int)bestPass : null;
        double? sessionBestWorst = checkpoint is not null ? NumberOf(checkpoint["best_worst_de"]) : null;
        double? sessionBestScore = checkpoint is not null ? NumberOf(checkpoint["best_score"]) : null;
        double targetColorDe = request.TargetColorDe;
        bool colorConverged = colorDe is null || targetColorDe <= 0.0 || colorDe.Mean <= targetColorDe;
        var parentName = Path.GetFileName(parentPath);
        var sortedLevels = levels.OrderBy(l => l.Pct).ToList();
        if (targetDe > 0.0 && worstDe <= targetDe && colorConverged)
        {
            return new PassOutput(new FineTuneResult
            {
                Converged = true,
                File = parentName,
                Parent = parentName,
                Mode = mode,
                TargetTransfer = isHdr ? null : transfer,
                TargetTransferSource = isHdr ? null : transferSource,
                WorstDe = R3(worstDe),
                BeforeDe = beforeDe,
                ColorDe = colorDe,
                SelectionScore = R3(selectionScore),
                SessionBestPass = sessionBestPass,
                SessionBestWorstDe = sessionBestWorst,
                SessionBestScore = sessionBestScore,
                Levels = sortedLevels,
                ColorLevels = colorLevels,
                Pass = request.Pass,
            }, true, targText);
        }

        // A wrong target model: the bottom of the ladder off by tens of percent in one direction
        // while everything from the mid range up is on target. Acting on it would crush the shadows.
        // Levels under 0.2 cd/m2 are excluded because meter noise exceeds the signal there.
        var inrange = shape.Where(s => !s.Rolloff).ToList();
        var shadow = inrange.Where(s => s.Code < 0.25 && s.Target >= 0.2).Select(s => s.Measured / s.Target - 1.0).OrderBy(v => v).ToList();
        var bodyErrors = inrange.Where(s => s.Code >= 0.35).Select(s => Math.Abs(s.Measured / s.Target - 1.0)).ToList();
        if (shadow.Count >= 3 && bodyErrors.Count >= 3 && bodyErrors.Max() <= 0.10
            && (shadow[0] > 0.0 || shadow[^1] < 0.0) && Math.Abs(shadow[shadow.Count / 2]) >= 0.25)
        {
            var message = string.Create(CultureInfo.InvariantCulture,
                $"The measured grey ladder tracks its target to within {PyRound0(bodyErrors.Max() * 100.0)}% above 35% drive but is {PyRound0(Math.Abs(shadow[shadow.Count / 2]) * 100.0)}% off below 25%. That is a target mismatch, not a display error, and correcting it would crush the shadows. This profile is being evaluated as {(isHdr ? "HDR PQ" : transfer)} (transfer resolved from: {transferSource}).");
            if (!isHdr)
            {
                var scored = new List<(double Worst, string Name)>();
                foreach (var name in SdrTransfers)
                {
                    double worst = 0.0;
                    foreach (var (code, measured, _, _) in inrange)
                    {
                        double want = SdrTargetFor(name, code);
                        if (want >= 0.02) worst = Math.Max(worst, Math.Abs(measured / want - 1.0));
                    }
                    scored.Add((worst, name));
                }
                scored = scored.OrderBy(s => s.Worst).ThenBy(s => s.Name, StringComparer.Ordinal).ToList();
                if (scored[0].Name != transfer)
                {
                    message += string.Create(CultureInfo.InvariantCulture,
                        $" The readings fit {scored[0].Name} far better ({PyRound0(scored[0].Worst * 100.0)}% worst error against {PyRound0(scored.First(s => s.Name == transfer).Worst * 100.0)}%). Rebuild the profile or pass target_transfer.");
                }
            }
            throw new IccProfileException(message);
        }

        double[] ResidualGains(double nits) => InterpolateGains(keyed, nits);
        double[] Mhc2ResidualGains(double sourceCode) => InterpolateGains(mhc2Keyed, sourceCode);

        double MeasuredLum(double code)
        {
            if (code <= neutral[0].Code) return neutral[0].Y;
            for (int i = 1; i < neutral.Count; i++)
            {
                if (neutral[i].Code >= code)
                {
                    var (c0, y0) = neutral[i - 1];
                    var (c1, y1) = neutral[i];
                    double t = c1 == c0 ? 0.0 : (code - c0) / (c1 - c0);
                    return y0 + t * (y1 - y0);
                }
            }
            return neutral[^1].Y;
        }

        double CodeForLum(double target)
        {
            if (target <= neutral[0].Y) return neutral[0].Code;
            for (int i = 1; i < neutral.Count; i++)
            {
                if (neutral[i].Y >= target)
                {
                    var (c0, y0) = neutral[i - 1];
                    var (c1, y1) = neutral[i];
                    double t = y1 == y0 ? 0.0 : (target - y0) / (y1 - y0);
                    return c0 + t * (c1 - c0);
                }
            }
            return neutral[^1].Code;
        }

        // Slope of the neutral response just below the knee, in wire code per unit log-luminance.
        // Inside the plateau the luminance inverse is degenerate, so balance corrections move codes
        // along this slope.
        double kneeC1 = CodeForLum(0.85 * ymax);
        double kneeC2 = CodeForLum(0.60 * ymax);
        double kneeSlope = (kneeC1 - kneeC2) / Math.Max(Math.Log(0.85) - Math.Log(0.60), 1e-9);

        var applied = new List<double>();
        Matrix3? matrixCorrection = null;
        const double bound = 2.5 / 1023.0;
        const double plateauBound = 3.0 / 1023.0;
        // MHC2 corrections live in the normalised signal domain of the curve, where the corridor's
        // code bound would take dozens of passes; curve edits get a proportionally larger step.
        const double curveBound = 0.06;

        if (hasMhc2)
        {
            int off = tags["MHC2"].Offset;
            int entries = (int)Be32(data, off + 8);
            int matrixOffset = (int)Be32(data, off + 20);
            var currentMatrix = new Matrix3(
                S15(data, off + matrixOffset + 0), S15(data, off + matrixOffset + 4), S15(data, off + matrixOffset + 8),
                S15(data, off + matrixOffset + 16), S15(data, off + matrixOffset + 20), S15(data, off + matrixOffset + 24),
                S15(data, off + matrixOffset + 32), S15(data, off + matrixOffset + 36), S15(data, off + matrixOffset + 40));
            var originalMatrix = currentMatrix;
            var matrixSamples = colorSamples.Select(s => (s.Measured, s.Target)).ToList();
            matrixCorrection = Mhc2ResidualMatrix(matrixSamples, damping, Neutral(1), labWhite);
            if (matrixCorrection is { } correction)
            {
                // The builder's MHC2 direction is physical * inverse(wire) * matrix; a correction
                // mapping measured XYZ back to target XYZ belongs on the right of the matrix.
                // That side is the D65 wire domain, where a neutral source is D65, while the fit lives in
                // the measured domain, where neutral is the target white. S maps one to the other, so the
                // correction is carried across as S^-1 * C * S and keeps wire D65 fixed.
                var inputCorrection = whiteAdaptation is { } s && Inverse(s) is { } inverseS ? inverseS * (correction * s) : correction;
                var updatedMatrix = currentMatrix * inputCorrection;
                if (updatedMatrix.ToArray().All(v => double.IsFinite(v) && Math.Abs(v) < 4.0))
                {
                    for (int row = 0; row < 3; row++)
                    {
                        for (int column = 0; column < 3; column++) PutS15(data, off + matrixOffset + row * 16 + column * 4, updatedMatrix[row, column]);
                    }
                    currentMatrix = updatedMatrix;
                    double move = 0.0;
                    for (int row = 0; row < 3; row++) for (int column = 0; column < 3; column++) move = Math.Max(move, Math.Abs(correction[row, column] - (row == column ? 1.0 : 0.0)));
                    if (move >= 1e-5) applied.Add(move);
                    foreach (var sample in colorSamples)
                    {
                        var predicted = Apply(correction, sample.Measured);
                        colorLevels[sample.LevelIndex] = colorLevels[sample.LevelIndex] with { PredictedDe2000 = R3(De2000(predicted, sample.Target, labWhite)) };
                    }
                }
                else matrixCorrection = null;
            }
            var lutOffsets = new[] { (int)Be32(data, off + 24), (int)Be32(data, off + 28), (int)Be32(data, off + 32) };
            var originalLuts = new List<double[]>();
            for (int ch = 0; ch < 3; ch++)
            {
                int @base = off + lutOffsets[ch] + 8;
                originalLuts.Add(Enumerable.Range(0, entries).Select(index => S15(data, @base + index * 4)).ToArray());
            }
            // MHC2's matrix precedes its curves, so a neutral source enters the three curves at
            // different post-matrix PQ positions; map each curve input back to the source code.
            var inverseWire = isHdr ? XyzToRgb2020 : RgbColorSpace.Bt709.XyzToRgb;
            var mhc2NeutralGains = Apply(inverseWire, Apply(currentMatrix, D65Xyz(1.0)));
            if (mhc2NeutralGains.Min() <= 1e-6) mhc2NeutralGains = [1.0, 1.0, 1.0];
            var updatedLuts = new List<double[]>();
            var endpointSample = neutralSamples.FirstOrDefault(s => s.Mhc2Endpoint);
            int endpointStart = Mhc2EndpointStart(entries);
            for (int ch = 0; ch < 3; ch++)
            {
                int @base = off + lutOffsets[ch] + 8;
                var originalCurve = Enumerable.Range(0, entries).Select(index => S15(data, @base + index * 4)).ToArray();
                var updatedCurve = originalCurve.ToArray();
                for (int index = 0; index < entries; index++)
                {
                    double position = index / (entries - 1.0);
                    double curveRequest, eff;
                    if (isHdr)
                    {
                        double sourceNits = PqToNits(position) / mhc2NeutralGains[ch];
                        double sourceCode = NitsToPq(sourceNits);
                        curveRequest = sourceNits;
                        eff = Mhc2ResidualGains(sourceCode)[ch];
                    }
                    else
                    {
                        curveRequest = SdrTarget(TransferFunctions.SrgbEncodeBounded(TransferFunctions.SrgbDecodeBounded(position) / mhc2NeutralGains[ch]));
                        eff = ResidualGains(Math.Min(curveRequest, 0.995 * ymax))[ch];
                    }
                    if (curveRequest < 0.02) continue;
                    if (Math.Abs(eff - 1.0) < 0.0005) continue;
                    double old = originalCurve[index];
                    double clipped = Math.Max(0.0, Math.Min(1.0, old));
                    double updated;
                    if (isHdr && index >= endpointStart && endpointSample is not null)
                    {
                        // Exact maximum code is rebuilt from the held shoulder below on every pass.
                        updated = clipped;
                    }
                    else if (isHdr && panelChannelSamples is not null)
                    {
                        double response = SamplePairs(panelChannelSamples[ch], clipped);
                        updated = InvertPairs(panelChannelSamples[ch], Math.Max(0.0, Math.Min(1.0, response * eff)));
                    }
                    else if (isHdr) updated = NitsToPq(PqToNits(clipped) * eff);
                    else
                    {
                        double linear = transfer != "srgb" ? Math.Pow(clipped, 2.2) : TransferFunctions.SrgbDecode(clipped);
                        linear = Math.Max(0.0, Math.Min(1.0, linear * eff));
                        updated = transfer != "srgb" ? Math.Pow(linear, 1.0 / 2.2) : TransferFunctions.SrgbEncode(linear);
                    }
                    double delta = Math.Max(-curveBound, Math.Min(curveBound, updated - clipped));
                    updatedCurve[index] = old + delta;
                    if (Math.Abs(delta) >= 0.5 / 65536.0) applied.Add(Math.Abs(eff - 1.0));
                }
                updatedCurve = IsotonicValues(updatedCurve);
                if (isHdr)
                {
                    var tailSource = endpointSample is not null ? originalCurve.Take(endpointStart).ToArray() : originalCurve;
                    int tail = StableTailStart(tailSource);
                    if (tail < entries - 1)
                    {
                        // Hold the shoulder independently of exact maximum code.
                        double held = Math.Max(updatedCurve[tail], tail > 0 ? updatedCurve[tail - 1] : 0.0);
                        double endpointValue = endpointSample is not null
                            ? Math.Min(held + 0.035, held * endpointSample.Effective[ch])
                            : Math.Max(held, updatedCurve[^1]);
                        int bodyEnd = endpointSample is not null ? endpointStart : entries;
                        for (int index = tail; index < bodyEnd; index++) updatedCurve[index] = held;
                        for (int index = bodyEnd; index < entries; index++) updatedCurve[index] = endpointValue;
                    }
                }
                for (int index = 0; index < entries; index++) PutS15(data, @base + index * 4, updatedCurve[index]);
                updatedLuts.Add(updatedCurve);
            }
            if (mirrorsMhc2InB2a)
            {
                if (!isHdr) throw new IccProfileException("The B2A/MHC2 calibration contract requires HDR PQ");
                var oldCurves = Mhc2NeutralCurves(originalMatrix, originalLuts);
                var newCurves = Mhc2NeutralCurves(currentMatrix, updatedLuts);
                RemapB2aOutputCalibration(data, tags, oldCurves, newCurves);
            }
            // With the "mhc2-common-tone+b2a-shapers" contract the cLUT was fitted from the
            // characterization directly and these readings measured Windows handling only, so its
            // independently calibrated shapers are kept.
            if (tags.TryGetValue("vcgt", out var vcgtEntry))
            {
                int voff = vcgtEntry.Offset;
                int vchannels = Be16(data, voff + 12), ventries = Be16(data, voff + 14), vwidth = Be16(data, voff + 16);
                if (vwidth == 2 && vchannels == 3)
                {
                    int vbase = voff + 18;
                    for (int ch = 0; ch < 3; ch++)
                    {
                        double previous = 0.0;
                        for (int index = 0; index < ventries; index++)
                        {
                            double position = index / (ventries - 1.0);
                            int pos = vbase + (ch * ventries + index) * 2;
                            int value;
                            if (isHdr)
                            {
                                // vcgt is the neutral-axis clone of matrix plus MHC2; rebuild it
                                // from those updated stages.
                                double curveInput = NitsToPq(PqToNits(position) * mhc2NeutralGains[ch]);
                                double updated = SampleUniform(updatedLuts[ch], curveInput);
                                previous = Math.Max(previous, Math.Max(0.0, Math.Min(1.0, updated)));
                                value = Code16(previous);
                            }
                            else
                            {
                                double vRequest = SdrTarget(position);
                                if (vRequest < 0.02) continue;
                                double eff = ResidualGains(Math.Min(vRequest, 0.995 * ymax))[ch];
                                if (Math.Abs(eff - 1.0) < 0.0005) continue;
                                double old = Be16(data, pos) / 65535.0;
                                double linear = transfer != "srgb" ? Math.Pow(old, 2.2) : TransferFunctions.SrgbDecode(old);
                                linear = Math.Max(0.0, Math.Min(1.0, linear * eff));
                                double updated = transfer != "srgb" ? Math.Pow(linear, 1.0 / 2.2) : TransferFunctions.SrgbEncode(linear);
                                double delta = Math.Max(-curveBound, Math.Min(curveBound, updated - old));
                                value = Code16(old + delta);
                            }
                            Put16(data, pos, value);
                        }
                    }
                }
            }
        }
        else
        {
            const double encode = 32768.0 / 65535.0;
            var d50 = Illuminants.IccD50Xyz;
            foreach (var tag in new[] { "B2A0", "B2A1" })
            {
                if (!tags.TryGetValue(tag, out var entry)) continue;
                int off = entry.Offset;
                int grid = data[off + 10];
                int inEntries = Be16(data, off + 48), outEntries = Be16(data, off + 50);
                int inOff = off + 52;
                int clutOff = inOff + 3 * inEntries * 2;
                int outOff = clutOff + grid * grid * grid * 3 * 2;

                double AxisNode(int ch, double relative)
                {
                    double enc = Math.Min(1.0, Math.Max(0.0, relative * encode));
                    double position = enc * (inEntries - 1);
                    int low = Math.Min((int)position, inEntries - 2);
                    double fraction = position - low;
                    int @base = inOff + ch * inEntries * 2;
                    double t = (Be16(data, @base + low * 2) * (1.0 - fraction) + Be16(data, @base + (low + 1) * 2) * fraction) / 65535.0;
                    return t * (grid - 1);
                }

                const int span = 2;
                for (int j = 0; j < grid; j++)
                {
                    double yRel = TableInvert(data, inOff + 1 * inEntries * 2, inEntries, j / (grid - 1.0)) / encode;
                    double nits = Math.Min(yRel, 1.9) * lumi;
                    if (nits < 0.02) continue;
                    var gains = ResidualGains(Math.Min(nits, 0.995 * ymax));
                    if (gains.Max(g => Math.Abs(g - 1.0)) < 0.0005) continue;
                    double fx = AxisNode(0, d50.X * Math.Min(yRel, 1.9));
                    double fz = AxisNode(2, d50.Z * Math.Min(yRel, 1.9));
                    for (int i = Math.Max(0, (int)fx - span); i < Math.Min(grid, (int)fx + span + 2); i++)
                    {
                        for (int k = Math.Max(0, (int)fz - span); k < Math.Min(grid, (int)fz + span + 2); k++)
                        {
                            int basePos = clutOff + ((i * grid + j) * grid + k) * 3 * 2;
                            for (int ch = 0; ch < 3; ch++)
                            {
                                double node = Be16(data, basePos + ch * 2) / 65535.0;
                                double wire = TableSample(data, outOff + ch * outEntries * 2, outEntries, node);
                                double current = MeasuredLum(wire);
                                double eff = gains[ch];
                                double delta;
                                if (current >= rolloffStart)
                                {
                                    // Plateau: the luminance inverse is flat, so move along the knee slope.
                                    delta = Math.Log(Math.Max(eff, 1e-6)) * kneeSlope;
                                    delta = Math.Max(-plateauBound, Math.Min(plateauBound, delta));
                                }
                                else
                                {
                                    double wanted = CodeForLum(current * eff);
                                    delta = Math.Max(-bound, Math.Min(bound, wanted - wire));
                                }
                                if (Math.Abs(delta) < 0.25 / 1023.0) continue;
                                double newNode = TableInvert(data, outOff + ch * outEntries * 2, outEntries, wire + delta);
                                Put16(data, basePos + ch * 2, Code16(newNode));
                            }
                        }
                    }
                    applied.Add(gains.Max(g => Math.Abs(g - 1.0)));
                }
            }
        }

        // Local cLUT colour corrections: only the cell around each colour's PCS position is edited.
        // In an MHC2+cLUT profile the two stages serve independent consumers, so B2A gets the full
        // measured residual rather than one reduced by a matrix stage absent from that path.
        if (colorSamples.Count > 0 && tags.ContainsKey("B2A0"))
        {
            var adapt = ChromaticAdaptation.AdaptationMatrix(D65White, Illuminants.IccD50Xyz) ?? Matrix3.Identity;
            // Each patch is looked up where a colour-managed app sends its source, so a target in the
            // white-adapted gamut is first taken back to that D65 source.
            if (whiteAdaptation is { } wireToTarget && Inverse(wireToTarget) is { } targetToWire) adapt *= targetToWire;
            const double encode = 32768.0 / 65535.0;

            double LocalSlope(double wire)
            {
                double low = Math.Max(0.02, wire - 0.06);
                double high = Math.Min(0.98, wire + 0.06);
                double yLow = Math.Max(MeasuredLum(low), 1e-4);
                double yHigh = Math.Max(MeasuredLum(high), yLow * 1.0001);
                return (high - low) / (Math.Log(yHigh) - Math.Log(yLow));
            }

            const double colorBound = 2.5 / 1023.0;
            foreach (var sample in colorSamples)
            {
                var target = sample.Target;
                var measured = sample.Measured;
                var gains = MaskWeakChannels(ChannelGains(measured, target), measured);
                if (hasMhc2 && matrixCorrection is { } correction)
                {
                    colorLevels[sample.LevelIndex] = colorLevels[sample.LevelIndex] with { PostMatrixDe2000 = R3(De2000(Apply(correction, measured), target, labWhite)) };
                }
                // Fine-tune moves only: a colour cell never shifts by more than a few percent per pass.
                var effective = gains.Select(g => Math.Max(0.90, Math.Min(1.11, 1.0 + damping * (g - 1.0)))).ToArray();
                if (effective.Max(e => Math.Abs(e - 1.0)) < 0.0015) continue;
                var pcs = Apply(adapt, target.Select(c => c / lumi).ToArray());
                foreach (var tag in new[] { "B2A0", "B2A1" })
                {
                    if (!tags.TryGetValue(tag, out var entry)) continue;
                    int off = entry.Offset;
                    int grid = data[off + 10];
                    int inEntries = Be16(data, off + 48), outEntries = Be16(data, off + 50);
                    int inOff = off + 52;
                    int clutOff = inOff + 3 * inEntries * 2;
                    int outOff = clutOff + grid * grid * grid * 3 * 2;
                    var coords = new double[3];
                    for (int ch = 0; ch < 3; ch++)
                    {
                        double t = TableSample(data, inOff + ch * inEntries * 2, inEntries, pcs[ch] * encode);
                        coords[ch] = Math.Max(0.0, Math.Min(1.0, t)) * (grid - 1);
                    }
                    var baseIdx = coords.Select(c => Math.Min((int)c, grid - 2)).ToArray();
                    var frac = Enumerable.Range(0, 3).Select(ch => coords[ch] - baseIdx[ch]).ToArray();
                    for (int di = 0; di < 2; di++)
                    {
                        for (int dj = 0; dj < 2; dj++)
                        {
                            for (int dk = 0; dk < 2; dk++)
                            {
                                double weight = (di == 1 ? frac[0] : 1.0 - frac[0]) * (dj == 1 ? frac[1] : 1.0 - frac[1]) * (dk == 1 ? frac[2] : 1.0 - frac[2]);
                                if (weight < 0.05) continue;
                                int pos = clutOff + (((baseIdx[0] + di) * grid + (baseIdx[1] + dj)) * grid + (baseIdx[2] + dk)) * 3 * 2;
                                for (int ch = 0; ch < 3; ch++)
                                {
                                    double node = Be16(data, pos + ch * 2) / 65535.0;
                                    double wire = TableSample(data, outOff + ch * outEntries * 2, outEntries, node);
                                    if (wire < 0.01) continue;
                                    double delta = Math.Log(Math.Max(effective[ch], 1e-6)) * LocalSlope(wire) * weight;
                                    delta = Math.Max(-colorBound, Math.Min(colorBound, delta));
                                    if (Math.Abs(delta) < 0.2 / 1023.0) continue;
                                    double newNode = TableInvert(data, outOff + ch * outEntries * 2, outEntries, wire + delta);
                                    Put16(data, pos + ch * 2, Code16(newNode));
                                }
                            }
                        }
                    }
                }
                applied.Add(effective.Max(e => Math.Abs(e - 1.0)));
            }
        }
        if (applied.Count == 0) throw new IccProfileException("No corrections were applicable");

        var outName = outputStem + ".icc";
        var outPath = Path.Combine(outputDirectory, outName);
        File.WriteAllBytes(outPath, data);

        var result = new FineTuneResult
        {
            Converged = false,
            WorstDe = R3(worstDe),
            File = outName,
            Parent = parentName,
            Mode = mode,
            TargetTransfer = isHdr ? null : transfer,
            TargetTransferSource = isHdr ? null : transferSource,
            ChromaCapable = primaryMatrix is not null,
            BeforeDe = beforeDe,
            ColorDe = colorDe,
            SelectionScore = R3(selectionScore),
            SessionBestPass = sessionBestPass,
            SessionBestWorstDe = sessionBestWorst,
            SessionBestScore = sessionBestScore,
            ReadsUsed = keyed.Count,
            Damping = damping,
            MaxCorrectionPct = Math.Round(applied.Max() * 100.0, 2, MidpointRounding.ToEven),
            MeanCorrectionPct = Math.Round(applied.Sum() / applied.Count * 100.0, 2, MidpointRounding.ToEven),
            Levels = sortedLevels,
            ColorLevels = colorLevels,
            Mhc2MatrixCorrection = matrixCorrection is { } m
                ? [Round([m.M00, m.M01, m.M02], 7), Round([m.M10, m.M11, m.M12], 7), Round([m.M20, m.M21, m.M22], 7)]
                : null,
            Pass = request.Pass,
            OutputPath = outPath,
        };
        return new PassOutput(result, false, targText);
    }

    /// <summary>A value rounded to a whole number half to even, as "{:.0f}" formats it.</summary>
    private static string PyRound0(double value) => Math.Round(value, 0, MidpointRounding.ToEven).ToString("0", CultureInfo.InvariantCulture);
}
