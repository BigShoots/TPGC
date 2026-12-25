using System.Globalization;
using static Tpgc.Calibration.Lut.LutMath;

namespace Tpgc.Calibration.Lut;

/// <summary>The outcome of a solve: the cube and how it was made.</summary>
public sealed class LutSolveResult
{
    /// <summary>Nodes per axis of <see cref="CubeValues"/>.</summary>
    public required int CubeSize { get; init; }

    /// <summary>
    /// 12-bit output values (0 to 4095), three per node, red SLOWEST and blue fastest. Use
    /// <see cref="CubeFile.ToCubeText"/> to write a standard .cube.
    /// </summary>
    public required ushort[] CubeValues { get; init; }

    public required LutSolveReport Report { get; init; }

    /// <summary>The profiling method the cube is labelled with.</summary>
    public required string Method { get; init; }
    public required string SignalMode { get; init; }
    public required string TargetGamut { get; init; }

    /// <summary>The curve the signal is labelled with (for the file name and title).</summary>
    public required string TargetGamma { get; init; }

    /// <summary>The curve the solve worked in (differs from <see cref="TargetGamma"/> in the LG HDR domain).</summary>
    public required string SolveGamma { get; init; }

    /// <summary>Number of profiling readings used.</summary>
    public required int ProfileNodes { get; init; }
    public bool NeutralAxisIdentity { get; init; }
    public string NeutralAxisSource { get; init; } = "";
    public bool MidSatMatrixBlend { get; init; }
    public bool ChromaLumaCompensation { get; init; }

    /// <summary>The solved model, for building further cubes such as the LG payload.</summary>
    internal LutSolver.Model Model { get; init; } = null!;
}

/// <summary>
/// Solves a corrective 3D LUT from measured profiling patches. This is a port of the PGenerator+
/// stand-alone solve (meter_lg_3d_autocal.pl in solve_only mode): a matrix model from the white,
/// red, green, blue and black corners; then either the measured forward model inverted per node
/// (skeleton and hybrid profiles) or bounded per-node residual corrections on top of the matrix
/// (lattice profiles).
/// </summary>
public static class LutSolver
{
    private static readonly int[] RampLevels = [0, 2, 5, 8, 12, 16, 20, 30, 40, 50, 60, 70, 80, 88, 94, 98, 100];
    private static readonly string[] Kinds = ["red", "green", "blue"];

    /// <summary>Runs the solve.</summary>
    /// <exception cref="LutSolveException">The readings cannot be solved.</exception>
    public static LutSolveResult Solve(LutSolveRequest request, IProgress<LutSolveProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var signal = request.NormalizedSignalMode;
        var method = request.NormalizedMethod;
        bool matrixOnly = request.MatrixOnly || signal == "hdr10";
        var gamut = LutSolveRequest.SanitizeTargetGamut(request.TargetGamut, signal);
        var gamma = LutSolveRequest.SanitizeTargetGamma(request.TargetGamma, signal);
        progress?.Report(new LutSolveProgress("Building model", "Solving 3D LUT from lattice readings", 5));

        var corners = new Dictionary<string, double[]>();
        var nodes = new List<Node>();
        var unusable = new List<string>();
        foreach (var rd in request.Readings)
        {
            if (rd is null || !LutSolveRequest.TryParseTriplet(rd.Name, out var fr, out var fg, out var fb)) continue;
            if (!Representable(rd.X) || !Representable(rd.Y) || !Representable(rd.Z))
            {
                unusable.Add(rd.Name);
                continue;
            }
            var xyz = new[] { rd.X, rd.Y, rd.Z };
            string Corner(double v) => v >= 0.999 ? "1" : v <= 0.001 ? "0" : "x";
            var ck = Corner(fr) + "," + Corner(fg) + "," + Corner(fb);
            var kind = ck switch { "1,1,1" => "white", "1,0,0" => "red", "0,1,0" => "green", "0,0,1" => "blue", "0,0,0" => "black", _ => null };
            if (kind is not null) corners[kind] = xyz;
            nodes.Add(new Node(fr, fg, fb, xyz));
        }
        if (unusable.Count > 0)
        {
            var shown = string.Join(", ", unusable.Take(5));
            if (unusable.Count > 5) shown += " and " + (unusable.Count - 5) + " more";
            throw new LutSolveException($"{unusable.Count} lattice readings are not usable ({shown}) - re-measure the lattice");
        }
        foreach (var need in new[] { "white", "red", "green", "blue" })
        {
            if (!corners.ContainsKey(need))
                throw new LutSolveException($"Lattice readings are missing the 100% {need} corner - measure the full lattice first");
        }

        var model = BuildModel(request, signal, gamut, gamma, method, corners);
        LutSolveReport report = new() { Mode = "matrix_only" };
        if (!matrixOnly)
        {
            var fm = method is "skeleton" or "hybrid" && !request.DisableForwardModel ? BuildForwardModel(model, nodes) : null;
            if (fm is not null)
            {
                model.ForwardModel = fm;
                report = new LutSolveReport
                {
                    Mode = "measured_inverse",
                    ForwardRampLevels = fm.RampLevelCount,
                    ForwardNonAdditiveRms = fm.NonAdditiveRms,
                    ForwardNonAdditiveCount = fm.NonAdditiveCount,
                    NodesUsed = nodes.Count,
                };
            }
            else
            {
                var (grid, residualReport, reason) = BuildResidualGrid(model, nodes, request, method);
                if (grid is not null)
                {
                    model.Residual = grid;
                    report = residualReport!;
                }
                else
                {
                    report = new LutSolveReport { Mode = "matrix_only", ResidualSkipReason = reason ?? "unavailable" };
                }
            }
        }

        int size = request.NormalizedCubeSize;
        progress?.Report(new LutSolveProgress($"Building colour model from {nodes.Count} profile readings", "Building model", 20));
        progress?.Report(new LutSolveProgress($"Generating {size}³ export cube ({size * size * size} nodes)", $"Generating {size}³ cube", 45));
        var cube = GenerateCube(model, size, redSlowest: true, progress, cancellationToken);
        progress?.Report(new LutSolveProgress($"Writing {size}³ .cube export", "Writing .cube", 90));

        return new LutSolveResult
        {
            CubeSize = size,
            CubeValues = cube,
            Report = report,
            Method = method,
            SignalMode = signal,
            TargetGamut = gamut,
            TargetGamma = gamma,
            SolveGamma = model.TargetGamma,
            ProfileNodes = nodes.Count,
            NeutralAxisIdentity = model.NeutralAxisIdentity,
            NeutralAxisSource = model.NeutralAxisIdentity
                ? model.NeutralNeighborhood
                    ? "exact diagonal identity with balanced points beside grey after current 1D greyscale path"
                    : "exact diagonal identity after current 1D greyscale path"
                : "greyscale included in 3D cube (export / complete-LUT mode)",
            MidSatMatrixBlend = model.MidSatBlend,
            ChromaLumaCompensation = model.ChromaLumaComp,
            Model = model,
        };
    }

    /// <summary>
    /// Builds the cube of a solve again at another size and in the LG payload order (red fastest,
    /// blue slowest), for upload to an LG TV.
    /// </summary>
    public static ushort[] GenerateLgPayload(LutSolveResult result, int size, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (size is not (17 or 33)) throw new ArgumentOutOfRangeException(nameof(size), "LG 3D LUT grids are 17 or 33 points.");
        return GenerateCube(result.Model, size, redSlowest: false, null, cancellationToken);
    }

    private static bool Representable(double v) => !double.IsNaN(v) && !double.IsInfinity(v) && Math.Abs(v) <= 10_000_000;

    // ---- Model ----

    internal sealed record Node(double Fr, double Fg, double Fb, double[] Xyz);

    internal sealed class Model
    {
        public required string Method;
        public required string SignalMode;
        public required string TargetGamma;
        public required string TargetGamut;
        public required double[] Black;
        public required double BlackY;
        public required Dictionary<string, Dictionary<int, double[]>> Contrib;
        public required SortedDictionary<int, double[]> WhiteAxis;
        public required double WhiteY;
        public required double ChromaticWhiteY;
        public required double[][] PeakInverse;
        public required Dictionary<string, double> PeakY;
        public double[][]? GamutDriveMatrix;
        public bool ChromaLumaComp;
        public double ChromaLumaStrength;
        public bool MidSatBlend;
        public double MidSatStrength;
        public required double[][] TargetMatrix;
        public bool RetargetWhite;
        public bool NeutralAxisIdentity;
        public bool NeutralNeighborhood;
        public ForwardModel? ForwardModel;
        public ResidualGrid? Residual;
    }

    private static Model BuildModel(LutSolveRequest request, string signal, string gamut, string signalGamma, string method, Dictionary<string, double[]> corners)
    {
        // The stand-alone solve honours the chosen curve and gamut. The LG AutoCal domain is the
        // TV's calibration gamma (2.2 for HDR) and, for HDR, the BT.2020 container.
        string gamma = request.SolveOnly ? signalGamma : signal == "hdr10" ? "2.2" : signalGamma;
        if (signal == "hdr10" && !request.SolveOnly) gamut = "bt2020";
        // Every 3D solve treats an unknown curve as the 2.4 power.
        if (gamma is not ("bt1886" or "2.2" or "2.4" or "srgb" or "st2084")) gamma = "2.4";

        var black = corners.TryGetValue("black", out var k) ? k : [0, 0, 0];
        double blackY = black[1];
        var custom = gamut != "p3dci" && request.TargetWhite is { IsValid: true } ? request.TargetWhite : null;
        var targetMatrix = GamutRgbToXyz(gamut, custom);
        var fallbackWhite = RgbToXyz(targetMatrix, 1, 1, 1, 100);
        var profileWhite = corners.TryGetValue("white", out var w) ? w : fallbackWhite;
        double profileWhiteY = profileWhite[1] != 0 ? profileWhite[1] : 100;
        if (request.TargetWhiteLuminance is > 0) profileWhiteY = request.TargetWhiteLuminance.Value;
        if (request.TargetBlackLuminance is >= 0) blackY = request.TargetBlackLuminance.Value;

        var contrib = new Dictionary<string, Dictionary<int, double[]>>();
        foreach (var kind in Kinds) contrib[kind] = new Dictionary<int, double[]>();
        var whiteAxis = new SortedDictionary<int, double[]>();
        foreach (var level in RampLevels)
        {
            if (level == 0)
            {
                whiteAxis[0] = black;
                foreach (var kind in Kinds) contrib[kind][0] = [0, 0, 0];
                continue;
            }
            foreach (var kind in Kinds)
            {
                var peak = corners[kind];
                if (level == 100)
                {
                    contrib[kind][level] = Sub(peak, black);
                    continue;
                }
                double lin = TargetRelativeLuminance(gamma, level / 100.0, profileWhiteY, blackY);
                contrib[kind][level] = Scale(Sub(peak, black), lin);
            }
            if (level == 100 && corners.ContainsKey("white"))
            {
                whiteAxis[level] = corners["white"];
            }
            else
            {
                double lin = TargetRelativeLuminance(gamma, level / 100.0, profileWhiteY, blackY);
                whiteAxis[level] = Add(black, Scale(Sub(corners["white"], black), lin));
            }
        }
        var white100 = whiteAxis[100];
        double whiteY = white100[1] != 0 ? white100[1] : 100;

        double peakLin = TargetRelativeLuminance(gamma, 1.0, whiteY, black[1]);
        if (peakLin <= 1e-9) peakLin = 1;
        var peakMatrix = FromColumns(Scale(contrib["red"][100], 1 / peakLin), Scale(contrib["green"][100], 1 / peakLin), Scale(contrib["blue"][100], 1 / peakLin));
        var peakInverse = Inverse(peakMatrix) ?? XyzToRgbInverse(gamut, whiteY) ??
        [
            [3.2406 / whiteY, -1.5372 / whiteY, -0.4986 / whiteY],
            [-0.9689 / whiteY, 1.8758 / whiteY, 0.0415 / whiteY],
            [0.0557 / whiteY, -0.2040 / whiteY, 1.0570 / whiteY],
        ];
        var peakY = new Dictionary<string, double>();
        foreach (var kind in Kinds) peakY[kind] = contrib[kind][100][1] > 0 ? contrib[kind][100][1] : 1;

        // A WRGB OLED makes white partly with its white sub-pixel, so chromatic content can only
        // reach the additive sum of the primaries. Chromatic targets are scaled to that sum.
        double addY = 0;
        bool havePrimaries = true;
        foreach (var kind in Kinds)
        {
            double py = contrib[kind][100][1] > 0 ? contrib[kind][100][1] : 0;
            if (py <= 0) havePrimaries = false;
            addY += py;
        }
        double chromaticWhiteY = whiteY;
        var displayType = (request.DisplayType ?? "").ToLowerInvariant();
        string force = "";
        if (displayType == "oled_generic" || displayType.Contains("woled") || displayType.Contains("wrgb")) force = "wrgb";
        else if (System.Text.RegularExpressions.Regex.IsMatch(displayType, "qdoled|qd[-_]oled|amoled|rgb[-_]?oled|joled|lcd|crt|plasma|projector")) force = "additive";
        if (force == "wrgb" && havePrimaries && addY > 0) chromaticWhiteY = addY;
        else if (force == "additive") { }
        else if (havePrimaries && addY > 0 && addY < whiteY * 0.98) chromaticWhiteY = addY;

        bool volumeMethod = method is "hybrid" or "skeleton";
        bool chromaComp = whiteY > 0 && chromaticWhiteY > 0 && chromaticWhiteY < whiteY * 0.98
            && (request.ChromaLumaCompensation ?? volumeMethod);
        // Near-additive WRGB panels can reach reference white on the volume profiles.
        bool useWhite = signal == "sdr" && volumeMethod && whiteY > 0
            && (force == "wrgb" || (force == "" && chromaticWhiteY < whiteY * 0.9999))
            && chromaticWhiteY >= whiteY * 0.90 && chromaticWhiteY <= whiteY * 1.10;
        if (useWhite) chromaticWhiteY = whiteY;
        bool midSat = volumeMethod && (request.MidSatMatrixBlend ?? !useWhite);

        // LG uses a separate 1D LUT. Only standalone cubes that own greyscale
        // should compensate the panel white and reserve headroom for that correction.
        bool retarget = request.SolveOnly && request.IncludeGreyscale != false && gamut != "p3dci";
        var drive = BuildGamutDriveMatrix(contrib, targetMatrix, signal, gamma,
            retarget ? Sub(white100, black) : null, custom, out double factor);
        if (factor > 0)
        {
            var unit = Multiply(targetMatrix, [1, 1, 1]);
            foreach (int level in whiteAxis.Keys.ToArray())
                if (level > 0) whiteAxis[level] = Add(black, Scale(unit, Math.Max(0, whiteAxis[level][1] - black[1]) * factor));
            whiteY = black[1] + (whiteY - black[1]) * factor;
            chromaticWhiteY *= factor;
        }
        return new Model
        {
            Method = method,
            SignalMode = signal,
            TargetGamma = gamma,
            TargetGamut = gamut,
            Black = black,
            BlackY = blackY,
            Contrib = contrib,
            WhiteAxis = whiteAxis,
            WhiteY = whiteY,
            ChromaticWhiteY = chromaticWhiteY,
            PeakInverse = peakInverse,
            PeakY = peakY,
            TargetMatrix = targetMatrix,
            RetargetWhite = factor > 0,
            GamutDriveMatrix = drive,
            ChromaLumaComp = chromaComp,
            ChromaLumaStrength = request.ChromaLumaCompensationStrength is > 0 ? request.ChromaLumaCompensationStrength.Value : 0.8,
            MidSatBlend = midSat,
            MidSatStrength = request.MidSatMatrixBlendStrength is > 0 ? request.MidSatMatrixBlendStrength.Value : 0.55,
            NeutralAxisIdentity = request.IncludeGreyscale is { } include ? !include : !request.SolveOnly,
            NeutralNeighborhood = request.NeutralNeighborhoodIdentity,
        };
    }

    private static double[] RgbToXyz(double[][] m, double r, double g, double b, double whiteY)
    {
        if (!(whiteY > 0)) whiteY = 100;
        return
        [
            (m[0][0] * r + m[0][1] * g + m[0][2] * b) * whiteY,
            (m[1][0] * r + m[1][1] * g + m[1][2] * b) * whiteY,
            (m[2][0] * r + m[2][1] * g + m[2][2] * b) * whiteY,
        ];
    }

    private static double[][]? XyzToRgbInverse(string gamut, double whiteY)
    {
        if (!(whiteY > 0)) whiteY = 100;
        var inv = Inverse(GamutRgbToXyz(gamut));
        if (inv is null) return null;
        foreach (var row in inv)
            for (int i = 0; i < 3; i++) row[i] /= whiteY;
        return inv;
    }

    private static double[]? NativeColumn(double[] xyz)
    {
        double sum = xyz[0] + xyz[1] + xyz[2];
        if (sum <= 0) return null;
        return XyToXyzUnit(xyz[0] / sum, xyz[1] / sum);
    }

    // A white-preserving 3x3 that maps the target primaries onto the measured native primaries,
    // applied in the calibration gamma domain.
    private static double[][]? BuildGamutDriveMatrix(Dictionary<string, Dictionary<int, double[]>> contrib, double[][] target, string mode, string gamma,
        double[]? measured, Tpgc.Core.Color.Chromaticity? selectedWhite, out double factor)
    {
        factor = 0;
        bool useMatrix = gamma is "2.2" or "2.4" || (mode == "sdr" && gamma == "bt1886");
        if (!useMatrix && measured is null) return null;
        var r = NativeColumn(contrib["red"][100]);
        var g = NativeColumn(contrib["green"][100]);
        var b = NativeColumn(contrib["blue"][100]);
        if (r is null || g is null || b is null) return null;
        var m = FromColumns(r, g, b);
        var inv = Inverse(m);
        if (inv is null) return null;
        // Without a retarget the panel's own white is taken to be the selected white or D65, whatever the
        // white of the target gamut: with P3-DCI the greys then move from D65 to the DCI white.
        var white = selectedWhite is { } sw ? XyToXyzUnit(sw.X, sw.Y) : XyToXyzUnit(0.3127, 0.3290);
        if (measured is not null && measured[1] > 0)
        {
            var gains = Multiply(inv, Scale(measured, 1 / measured[1]));
            var targetGains = Multiply(inv, white);
            if (gains.Min() > 0 && targetGains.Min() > 0)
            {
                var ratios = targetGains.Zip(gains, (a, b) => a / b);
                factor = 1 / ratios.Max();
                var panel = FromColumns(Scale(r, gains[0]), Scale(g, gains[1]), Scale(b, gains[2]));
                if (!useMatrix) return null;
                double factorCopy = factor;
                if (Inverse(panel) is { } inverse)
                    return Multiply(inverse, target).Select(row => Scale(row, factorCopy)).ToArray();
                factor = 0;
            }
        }
        if (!useMatrix) return null;
        var s = Multiply(inv, white);
        var native = FromColumns(Scale(r, s[0]), Scale(g, s[1]), Scale(b, s[2]));
        var invNative = Inverse(native);
        if (invNative is null) return null;
        return Multiply(invNative, target);
    }

    private static double[] InterpolateByLevel(SortedDictionary<int, double[]> samples, double level)
    {
        var levels = samples.Keys.ToArray();
        if (levels.Length == 0) return [0, 0, 0];
        if (level <= levels[0]) return samples[levels[0]];
        if (level >= levels[^1]) return samples[levels[^1]];
        for (int i = 1; i < levels.Length; i++)
        {
            if (level > levels[i]) continue;
            double l0 = levels[i - 1], l1 = levels[i];
            double t = (level - l0) / (l1 - l0);
            return Add(Scale(samples[levels[i - 1]], 1 - t), Scale(samples[levels[i]], t));
        }
        return samples[levels[^1]];
    }

    private static double[] InterpolateByLevel(Dictionary<int, double[]> samples, double level)
        => InterpolateByLevel(new SortedDictionary<int, double[]>(samples), level);

    private static double[][] MatrixForLevel(Model model, double level)
    {
        double lin = TargetRelativeLuminance(model.TargetGamma, level / 100, model.WhiteY, model.Black[1]);
        if (lin <= 1e-9) lin = 1;
        var cols = Kinds.Select(kind => Scale(InterpolateByLevel(model.Contrib[kind], level), 1 / lin)).ToArray();
        return FromColumns(cols[0], cols[1], cols[2]);
    }

    private static double[] TargetRgbToXyz(Model model, double r, double g, double b, double whiteY)
    {
        if (!(whiteY > 0)) whiteY = 100;
        var gamma = model.TargetGamma;
        if (gamma == "bt1886")
        {
            var black = model.Black;
            double blackY = black[1];
            double range = whiteY - blackY;
            if (range <= 1e-9) range = whiteY;
            double lr = TargetRelativeLuminance(gamma, r, whiteY, blackY);
            double lg = TargetRelativeLuminance(gamma, g, whiteY, blackY);
            double lb = TargetRelativeLuminance(gamma, b, whiteY, blackY);
            return Add(black, RgbToXyz(model.TargetMatrix, lr, lg, lb, range));
        }
        return RgbToXyz(model.TargetMatrix, TargetLinear(gamma, r), TargetLinear(gamma, g), TargetLinear(gamma, b), whiteY);
    }

    // ---- Prepared per-size state ----

    private sealed class Prepared
    {
        public int Size;
        public double[] TargetGrid = [];
        public double[] SeedGrid = [];
        public Dictionary<string, double[]> Curves = new();
        public double[][][] LevelInverse = [];
    }

    private static Prepared Prepare(Model model, int size)
    {
        if (size < 2) size = 17;
        double nodeWhite = model.ChromaticWhiteY > 0 ? model.ChromaticWhiteY : model.WhiteY;
        if (!(nodeWhite > 0)) nodeWhite = 100;
        var state = new Prepared { Size = size, TargetGrid = new double[size] };
        for (int i = 0; i < size; i++)
        {
            double signal = (double)i / (size - 1);
            state.TargetGrid[i] = model.TargetGamma == "bt1886"
                ? TargetRelativeLuminance("bt1886", signal, nodeWhite, model.Black[1])
                : TargetLinear(model.TargetGamma, signal);
        }
        if (model.GamutDriveMatrix is not null)
        {
            state.SeedGrid = new double[size];
            for (int i = 0; i < size; i++) state.SeedGrid[i] = TargetLinear(model.TargetGamma, (double)i / (size - 1));
            return state;
        }
        foreach (var kind in Kinds)
        {
            double peak = model.PeakY[kind];
            if (peak == 0) peak = 1;
            var curve = new double[RampLevels.Length];
            for (int i = 0; i < RampLevels.Length; i++)
            {
                double y = 0;
                if (RampLevels[i] != 0)
                {
                    var v = model.Contrib[kind].TryGetValue(RampLevels[i], out var c) ? c : [0, 0, 0];
                    y = v[1] / peak;
                }
                if (y < 0) y = 0;
                curve[i] = y;
            }
            state.Curves[kind] = curve;
        }
        state.LevelInverse = new double[size][][];
        for (int i = 0; i < size; i++)
        {
            double level = 100.0 * i / (size - 1);
            state.LevelInverse[i] = Inverse(MatrixForLevel(model, level)) ?? model.PeakInverse;
        }
        return state;
    }

    private static double ChannelInverseLevel(Prepared state, string kind, double linear)
    {
        linear = Clamp(linear, 0, 1);
        var curve = state.Curves[kind];
        for (int i = 1; i < RampLevels.Length; i++)
        {
            if (linear > curve[i]) continue;
            double y0 = curve[i - 1], y1 = curve[i];
            double l0 = RampLevels[i - 1], l1 = RampLevels[i];
            if (Math.Abs(y1 - y0) < 1e-9) return l1;
            return l0 + (linear - y0) / (y1 - y0) * (l1 - l0);
        }
        return 100;
    }

    private static double[] PreparedTarget(Model model, Prepared state, int ri, int gi, int bi)
    {
        int size = state.Size;
        if (ri == gi && gi == bi) return InterpolateByLevel(model.WhiteAxis, (double)ri / (size - 1) * 100);
        double whiteY = model.ChromaticWhiteY > 0 ? model.ChromaticWhiteY : model.WhiteY;
        if (!(whiteY > 0)) whiteY = 100;
        var grid = state.TargetGrid;
        if (model.TargetGamma == "bt1886")
        {
            double range = whiteY - model.Black[1];
            if (range <= 1e-9) range = whiteY;
            return Add(model.Black, RgbToXyz(model.TargetMatrix, grid[ri], grid[gi], grid[bi], range));
        }
        return RgbToXyz(model.TargetMatrix, grid[ri], grid[gi], grid[bi], whiteY);
    }

    private static double[] SolveOutputRgb(Model model, double[] target, int ri, int gi, int bi, Prepared state)
    {
        var delta = Sub(target, model.Black);
        int maxIndex = Math.Max(Math.Max(ri, gi), bi);
        var lin = Multiply(state.LevelInverse[maxIndex], delta);
        var pct = new double[3];
        for (int i = 0; i < 3; i++) pct[i] = ChannelInverseLevel(state, Kinds[i], Clamp(lin[i], 0, 1));
        double max = Math.Max(Math.Max(pct[0], pct[1]), pct[2]);
        if (max > 100) for (int i = 0; i < 3; i++) pct[i] *= 100 / max;
        for (int i = 0; i < 3; i++) pct[i] = Clamp(pct[i], 0, 100);
        return pct;
    }

    private static double GammaExponent(string gamma) => gamma is "2.4" or "bt1886" ? 2.4 : 2.2;

    private static double[] GamutMatrixOutput(Model model, int ri, int gi, int bi, Prepared state)
    {
        var m = model.GamutDriveMatrix!;
        double gexp = GammaExponent(model.TargetGamma);
        var lin = new[] { state.SeedGrid[ri], state.SeedGrid[gi], state.SeedGrid[bi] };
        var output = Multiply(m, lin);
        if (model.ChromaLumaComp)
        {
            double wy = model.WhiteY, cw = model.ChromaticWhiteY;
            if (wy > 0 && cw > 0 && cw < wy * 0.98)
            {
                int mx = Math.Max(Math.Max(ri, gi), bi), mn = Math.Min(Math.Min(ri, gi), bi);
                if (mx > 0 && mx > mn)
                {
                    double sat = (double)(mx - mn) / mx;
                    double w = Clamp(sat * sat * (1 - sat) * 6.75, 0, 1);
                    double strength = model.ChromaLumaStrength > 0 ? model.ChromaLumaStrength : 0.8;
                    if (strength > 1.5) strength = 1.5;
                    double scale = Math.Pow(cw / wy, w * strength);
                    output = Scale(output, scale);
                }
            }
        }
        return output.Select(v => Math.Pow(Clamp(v, 0, 1), 1.0 / gexp) * 100).ToArray();
    }

    private static double[]? NeutralIdentityOutput(Model model, int r, int g, int b, int size)
    {
        if (!model.NeutralAxisIdentity) return null;
        if (size < 2) size = 2;
        int den = size - 1;
        int min = Math.Min(Math.Min(r, g), b), max = Math.Max(Math.Max(r, g), b);
        if (!model.NeutralNeighborhood)
        {
            if (!(r == g && g == b)) return null;
        }
        else if (max - min > 1) return null;
        return [100.0 * r / den, 100.0 * g / den, 100.0 * b / den];
    }

    private static double[] NodeOutput(Model model, int r, int g, int b, Prepared state)
    {
        int size = state.Size;
        var neutral = NeutralIdentityOutput(model, r, g, b, size);
        if (neutral is not null) return GreyNeighbourOutput(model, r, g, b, state) ?? neutral;
        return SolvedOutput(model, r, g, b, state);
    }

    // A point one step beside grey on a TV that mixes those points into the greys. At low light
    // these cover most pale colours, so the solved value is used with the average change of its
    // group of three taken out: the greys do not move. Null for grey and next to black.
    private static double[]? GreyNeighbourOutput(Model model, int r, int g, int b, Prepared state)
    {
        if (!model.NeutralNeighborhood) return null;
        int k = Math.Min(Math.Min(r, g), b), count = r + g + b - 3 * k;
        if (k < 1 || count is < 1 or > 2) return null;
        double den = state.Size - 1;
        var mean = new double[3];
        double[]? own = null;
        for (int odd = 0; odd < 3; odd++)
        {
            var p = LutCorrection.GreyNeighbour(k, odd, count);
            var output = SolvedOutput(model, p[0], p[1], p[2], state);
            for (int c = 0; c < 3; c++) mean[c] += (output[c] - 100 * p[c] / den) / 3;
            if (p[0] == r && p[1] == g && p[2] == b) own = output;
        }
        return Sub(own!, mean);
    }

    private static double[] SolvedOutput(Model model, int r, int g, int b, Prepared state)
    {
        int size = state.Size;
        if (model.ForwardModel is { } fm)
        {
            var target = PreparedTarget(model, state, r, g, b);
            var seed = model.GamutDriveMatrix is not null
                ? GamutMatrixOutput(model, r, g, b, state)
                : SolveOutputRgb(model, target, r, g, b, state);
            var inv = FmInvert(fm, target, seed);
            int den = Math.Max(size - 1, 1);
            double fr = (double)r / den, fg = (double)g / den, fb = (double)b / den;
            double mx = Math.Max(Math.Max(fr, fg), fb), mn = Math.Min(Math.Min(fr, fg), fb);
            double sat = mx > 1e-9 ? (mx - mn) / mx : 0;
            if (sat < 0.12)
            {
                double w = sat <= 0.03 ? 0 : (sat - 0.03) / (0.12 - 0.03);
                return [seed[0] * (1 - w) + inv[0] * w, seed[1] * (1 - w) + inv[1] * w, seed[2] * (1 - w) + inv[2] * w];
            }
            if (model.MidSatBlend)
            {
                double env = Clamp(sat * sat * (1 - sat) * 6.75, 0, 1);
                double strength = model.MidSatStrength > 0 ? model.MidSatStrength : 0.55;
                if (strength > 1.0) strength = 1.0;
                double w = env * strength;
                if (w > 0) return [inv[0] * (1 - w) + seed[0] * w, inv[1] * (1 - w) + seed[1] * w, inv[2] * (1 - w) + seed[2] * w];
            }
            return inv;
        }
        double[] output = model.GamutDriveMatrix is not null
            ? GamutMatrixOutput(model, r, g, b, state)
            : SolveOutputRgb(model, PreparedTarget(model, state, r, g, b), r, g, b, state);
        if (model.Residual is not null) output = ApplyResidual(model.Residual, output, r, g, b, size);
        return output;
    }

    private static ushort[] GenerateCube(Model model, int size, bool redSlowest, IProgress<LutSolveProgress>? progress, CancellationToken cancellationToken)
    {
        var state = Prepare(model, size);
        var values = new ushort[size * size * size * 3];
        int done = 0;
        Parallel.For(0, size, new ParallelOptions { CancellationToken = cancellationToken }, outer =>
        {
            for (int middle = 0; middle < size; middle++)
            {
                for (int inner = 0; inner < size; inner++)
                {
                    int r, g, b;
                    if (redSlowest) (r, g, b) = (outer, middle, inner);
                    else (r, g, b) = (inner, middle, outer);
                    var output = NodeOutput(model, r, g, b, state);
                    int index = ((outer * size + middle) * size + inner) * 3;
                    for (int c = 0; c < 3; c++) values[index + c] = (ushort)(int)(Clamp(output[c], 0, 100) * 4095 / 100 + 0.5);
                }
            }
            int finished = Interlocked.Increment(ref done);
            progress?.Report(new LutSolveProgress($"Generating {size}³ export cube ({size * size * size} nodes)",
                $"Generating {size}³ cube", 45 + 45.0 * finished / size));
        });
        return values;
    }

    // ---- Measured forward model (skeleton and hybrid) ----

    internal sealed class ForwardModel
    {
        public required double[] Black;
        public required List<(double Level, double[] Xyz)>[] Ramp;
        public List<(double[] F, double[] D)> NonAdditive = [];
        public int RampLevelCount;
        public double NonAdditiveRms;
        public int NonAdditiveCount;
    }

    private static string Key4(double v) => v.ToString("F4", CultureInfo.InvariantCulture);

    private static ForwardModel? BuildForwardModel(Model model, List<Node> nodes)
    {
        if (nodes.Count == 0) return null;
        const double monoThreshold = 0.08;
        var rampH = new[] { new Dictionary<string, double[]>(), new Dictionary<string, double[]>(), new Dictionary<string, double[]>() };
        foreach (var n in nodes)
        {
            var f = new[] { n.Fr, n.Fg, n.Fb };
            int hot = 0, dom = -1;
            for (int ch = 0; ch < 3; ch++) if (f[ch] > monoThreshold) { hot++; dom = ch; }
            if (hot == 1) rampH[dom][Key4(f[dom])] = n.Xyz;
        }
        var ramp = new List<(double, double[])>[3];
        for (int ch = 0; ch < 3; ch++)
        {
            rampH[ch].TryAdd("0.0000", model.Black);
            if (rampH[ch].Count < 4) return null;
            ramp[ch] = rampH[ch].Keys.Select(k => double.Parse(k, CultureInfo.InvariantCulture)).OrderBy(v => v)
                .Select(v => (v, rampH[ch][Key4(v)])).ToList();
        }
        var fm = new ForwardModel { Black = model.Black, Ramp = ramp, RampLevelCount = ramp[0].Count };
        double sum = 0;
        int count = 0;
        foreach (var n in nodes)
        {
            var add = FmAdditive(fm, n.Fr, n.Fg, n.Fb);
            var d = Sub(n.Xyz, add);
            double mag2 = d[0] * d[0] + d[1] * d[1] + d[2] * d[2];
            int hot = (n.Fr > monoThreshold ? 1 : 0) + (n.Fg > monoThreshold ? 1 : 0) + (n.Fb > monoThreshold ? 1 : 0);
            // The pure primaries count as samples too, with next to no difference. Without them the correction
            // measured on mixes spreads onto them, and the cube asks for less light than they need.
            fm.NonAdditive.Add(([n.Fr, n.Fg, n.Fb], d));
            if (hot <= 1 && mag2 < 0.05) continue;
            sum += mag2;
            count++;
        }
        fm.NonAdditiveRms = count > 0 ? Math.Sqrt(sum / count) : 0;
        fm.NonAdditiveCount = count;
        return fm;
    }

    private static double[] RampInterp(List<(double Level, double[] Xyz)> arr, double f)
    {
        int n = arr.Count;
        if (n == 0) return [0, 0, 0];
        if (f < 0) f = 0;
        if (f > 1) f = 1;
        if (f <= arr[0].Level) return arr[0].Xyz;
        for (int i = 0; i < n - 1; i++)
        {
            var (l0, x0) = arr[i];
            var (l1, x1) = arr[i + 1];
            if (f <= l1)
            {
                double t = l1 > l0 ? (f - l0) / (l1 - l0) : 0;
                return [x0[0] * (1 - t) + x1[0] * t, x0[1] * (1 - t) + x1[1] * t, x0[2] * (1 - t) + x1[2] * t];
            }
        }
        return arr[n - 1].Xyz;
    }

    private static double[] FmAdditive(ForwardModel fm, double dr, double dg, double db)
    {
        var r = RampInterp(fm.Ramp[0], dr);
        var g = RampInterp(fm.Ramp[1], dg);
        var b = RampInterp(fm.Ramp[2], db);
        var bl = fm.Black;
        return [r[0] + g[0] + b[0] - 2 * bl[0], r[1] + g[1] + b[1] - 2 * bl[1], r[2] + g[2] + b[2] - 2 * bl[2]];
    }

    private static double[] FmNonAdditive(ForwardModel fm, double dr, double dg, double db)
    {
        var points = fm.NonAdditive;
        if (points.Count == 0) return [0, 0, 0];
        double sw = 0, a0 = 0, a1 = 0, a2 = 0;
        foreach (var (f, d) in points)
        {
            double e0 = f[0] - dr, e1 = f[1] - dg, e2 = f[2] - db;
            double d2 = 0;
            d2 += e0 * e0;
            d2 += e1 * e1;
            d2 += e2 * e2;
            if (d2 < 1e-12) return [d[0], d[1], d[2]];
            double w = 1.0 / (d2 * d2 + 1e-8);
            sw += w;
            a0 += w * d[0];
            a1 += w * d[1];
            a2 += w * d[2];
        }
        if (sw <= 0) return [0, 0, 0];
        return [a0 / sw, a1 / sw, a2 / sw];
    }

    private static double[] FmForward(ForwardModel fm, double dr, double dg, double db)
    {
        var add = FmAdditive(fm, dr, dg, db);
        var corr = FmNonAdditive(fm, dr, dg, db);
        return [add[0] + corr[0], add[1] + corr[1], add[2] + corr[2]];
    }

    private static (double[] Error, double Norm) FmError(ForwardModel fm, double[] target, double[] d)
    {
        var f = FmForward(fm, d[0], d[1], d[2]);
        var e = Sub(target, f);
        return (e, Math.Sqrt(e[0] * e[0] + e[1] * e[1] + e[2] * e[2]));
    }

    // Levenberg-Marquardt inversion of the forward model, seeded from the matrix drive and never
    // worse than the seed under the model. Returns drive percentages.
    private static double[] FmInvert(ForwardModel fm, double[] target, double[] seedPct)
    {
        var best = new double[3];
        for (int i = 0; i < 3; i++) { double v = seedPct[i] / 100; best[i] = v < 0 ? 0 : v > 1 ? 1 : v; }
        const double h = 0.015;
        var (bestErr, bestE) = FmError(fm, target, best);
        double lambda = 1e-2;
        for (int iter = 0; iter < 18; iter++)
        {
            if (bestE < 2e-4) break;
            var cols = new double[3][];
            for (int ch = 0; ch < 3; ch++)
            {
                var dp = (double[])best.Clone();
                var dm = (double[])best.Clone();
                dp[ch] = best[ch] + h; if (dp[ch] > 1) dp[ch] = 1;
                dm[ch] = best[ch] - h; if (dm[ch] < 0) dm[ch] = 0;
                double span = dp[ch] - dm[ch]; if (span <= 0) span = h;
                var fp = FmForward(fm, dp[0], dp[1], dp[2]);
                var fn = FmForward(fm, dm[0], dm[1], dm[2]);
                cols[ch] = [(fp[0] - fn[0]) / span, (fp[1] - fn[1]) / span, (fp[2] - fn[2]) / span];
            }
            var jtj = new double[3][];
            var jte = new double[3];
            for (int a = 0; a < 3; a++)
            {
                jtj[a] = new double[3];
                for (int bc = 0; bc < 3; bc++)
                {
                    double s = 0;
                    for (int row = 0; row < 3; row++) s += cols[a][row] * cols[bc][row];
                    jtj[a][bc] = s;
                }
                double t = 0;
                for (int row = 0; row < 3; row++) t += cols[a][row] * bestErr[row];
                jte[a] = t;
            }
            bool improved = false;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                var m = new double[3][];
                for (int a = 0; a < 3; a++)
                {
                    m[a] = new double[3];
                    for (int bc = 0; bc < 3; bc++)
                        m[a][bc] = jtj[a][bc] + (a == bc ? lambda * (jtj[a][a] != 0 ? jtj[a][a] : 1e-9) : 0);
                }
                var inv = Inverse(m);
                if (inv is not null)
                {
                    var step = Multiply(inv, jte);
                    double sn = Math.Sqrt(step[0] * step[0] + step[1] * step[1] + step[2] * step[2]);
                    if (sn > 0.25) step = Scale(step, 0.25 / sn);
                    var trial = new double[3];
                    for (int i = 0; i < 3; i++) { double v = best[i] + step[i]; trial[i] = v < 0 ? 0 : v > 1 ? 1 : v; }
                    var (te, tn) = FmError(fm, target, trial);
                    if (tn < bestE)
                    {
                        best = trial;
                        bestErr = te;
                        bestE = tn;
                        lambda *= 0.5;
                        if (lambda < 1e-6) lambda = 1e-6;
                        improved = true;
                        break;
                    }
                }
                lambda *= 4;
            }
            if (!improved) break;
        }
        return [best[0] * 100, best[1] * 100, best[2] * 100];
    }

    // ---- Residual grid (lattice profiles) ----

    internal sealed class ResidualGrid
    {
        public required double[] Fracs;
        public required Dictionary<(int, int, int), double[]> Corr;
    }

    private static double TrlSlope(Model model, double f)
    {
        const double h = 0.01;
        double lo = Math.Max(f - h, 0), hi = Math.Min(f + h, 1);
        double span = hi - lo;
        if (span <= 0) return 0.05;
        double slope = (TargetRelativeLuminance(model.TargetGamma, hi, model.WhiteY, model.BlackY)
            - TargetRelativeLuminance(model.TargetGamma, lo, model.WhiteY, model.BlackY)) / span;
        return slope > 0.05 ? slope : 0.05;
    }

    private static double[] BaselineDrivePct(Model model, double fr, double fg, double fb)
    {
        fr = Clamp(fr, 0, 1); fg = Clamp(fg, 0, 1); fb = Clamp(fb, 0, 1);
        if (!model.RetargetWhite && Math.Abs(fr - fg) < 1e-6 && Math.Abs(fg - fb) < 1e-6) return [fr * 100, fg * 100, fb * 100];
        if (model.GamutDriveMatrix is { } m)
        {
            double gexp = GammaExponent(model.TargetGamma);
            var lin = new[] { TargetLinear(model.TargetGamma, fr), TargetLinear(model.TargetGamma, fg), TargetLinear(model.TargetGamma, fb) };
            return Multiply(m, lin).Select(v => Math.Pow(Clamp(v, 0, 1), 1.0 / gexp) * 100).ToArray();
        }
        return [fr * 100, fg * 100, fb * 100];
    }

    private static double ResidualSatWeight(double sat)
    {
        if (!(sat >= 0)) sat = 0;
        if (sat <= 0.05) return 0;
        if (sat >= 0.22) return 1;
        return (sat - 0.05) / (0.22 - 0.05);
    }

    private static (ResidualGrid? Grid, LutSolveReport? Report, string? Reason) BuildResidualGrid(Model model, List<Node> nodes, LutSolveRequest request, string method)
    {
        if (nodes.Count == 0) return (null, null, "no interior nodes");
        bool sparse = method is "hybrid" or "skeleton";
        bool hasFm = model.ForwardModel is not null;
        double defaultCap = hasFm ? 0.15 : sparse ? 0.18 : 0.12;
        double cap = request.ResidualCap is > 0 ? request.ResidualCap.Value : defaultCap;
        double whiteY = model.WhiteY != 0 ? model.WhiteY : 100;
        var fracSet = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var n in nodes) { fracSet.Add(Key4(n.Fr)); fracSet.Add(Key4(n.Fg)); fracSet.Add(Key4(n.Fb)); }
        var fracs = fracSet.Select(k => double.Parse(k, CultureInfo.InvariantCulture)).OrderBy(v => v).ToArray();
        if (fracs.Length < 3) return (null, null, $"lattice too small ({fracs.Length} axis levels)");
        var fidx = new Dictionary<string, int>();
        for (int i = 0; i < fracs.Length; i++) fidx[Key4(fracs[i])] = i;
        double noiseFloor = request.ResidualNoiseFloor is >= 0 ? request.ResidualNoiseFloor.Value : 0.0;
        double smooth = request.ResidualSmooth is >= 0 ? request.ResidualSmooth.Value : sparse ? 0.05 : 0.20;
        if (smooth > 1) smooth = 1;
        double minY = request.ResidualMinY is >= 0 ? request.ResidualMinY.Value : 0.15;

        var corr = new Dictionary<(int, int, int), double[]>();
        var raw = new HashSet<(int, int, int)>();
        int used = 0, skipped = 0, capped = 0, shrunk = 0;
        double rmsSum = 0, maxAbs = 0, appliedSum = 0, errYSum = 0;
        int rmsN = 0, appliedN = 0, errYN = 0;
        foreach (var n in nodes)
        {
            double fr = n.Fr, fg = n.Fg, fb = n.Fb;
            var key = (fidx[Key4(fr)], fidx[Key4(fg)], fidx[Key4(fb)]);
            if (Math.Abs(fr - fg) < 0.001 && Math.Abs(fg - fb) < 0.001) { corr[key] = [0, 0, 0]; continue; }
            const double monoThreshold = 0.08;
            int nHot = (fr > monoThreshold ? 1 : 0) + (fg > monoThreshold ? 1 : 0) + (fb > monoThreshold ? 1 : 0);
            bool isMono = nHot <= 1;
            int dom = -1;
            if (isMono && nHot == 1)
            {
                if (fr >= fg && fr >= fb) dom = 0;
                if (fg > fr && fg >= fb) dom = 1;
                if (fb > fr && fb > fg) dom = 2;
            }
            if (nHot == 0) { corr[key] = [0, 0, 0]; continue; }
            var xyzM = n.Xyz;
            if (xyzM[1] < minY) { skipped++; continue; }
            double mx = Math.Max(Math.Max(fr, fg), fb), mn = Math.Min(Math.Min(fr, fg), fb);
            double sat = mx > 1e-9 ? (mx - mn) / mx : 0;
            double satW = ResidualSatWeight(sat);
            if (satW <= 0) { corr[key] = [0, 0, 0]; continue; }
            double cw = model.ChromaticWhiteY != 0 ? model.ChromaticWhiteY : whiteY;
            var xyzT = TargetRgbToXyz(model, fr, fg, fb, cw);
            var delta = Sub(xyzT, xyzM);
            errYSum += delta[1] * delta[1];
            errYN++;
            var seed = BaselineDrivePct(model, fr, fg, fb);
            var f = new[] { fr, fg, fb };
            var ideal = new double[3];
            if (hasFm)
            {
                var inv = FmInvert(model.ForwardModel!, xyzT, seed);
                for (int c = 0; c < 3; c++) ideal[c] = Clamp(inv[c], 0, 100);
            }
            else
            {
                var dlin = Multiply(model.PeakInverse, delta);
                double nodeY = xyzM[1];
                if (nodeY < 1) nodeY = 1;
                double floor = noiseFloor > 0 ? noiseFloor * Math.Sqrt(whiteY / nodeY) : 0;
                for (int ch = 0; ch < 3; ch++)
                {
                    double dsig = 0;
                    if (!isMono || ch == dom)
                    {
                        double sf = isMono && dom >= 0 ? f[dom] : f[ch];
                        double slope = TrlSlope(model, sf);
                        dsig = dlin[ch] / slope;
                        if (isMono && dom == ch)
                        {
                            double peakY = model.PeakY[Kinds[ch]];
                            if (peakY > 0) dsig = ((xyzT[1] - xyzM[1]) / peakY) / slope;
                        }
                    }
                    if (floor > 0)
                    {
                        double a = Math.Abs(dsig);
                        if (a <= floor) { dsig = 0; shrunk++; }
                        else dsig = dsig > 0 ? dsig - floor : dsig + floor;
                    }
                    ideal[ch] = Clamp(f[ch] * 100 + dsig * 100, 0, 100);
                }
            }
            if (isMono && dom >= 0)
                for (int ch = 0; ch < 3; ch++) if (ch != dom) ideal[ch] = seed[ch];
            var cvec = new double[3];
            for (int ch = 0; ch < 3; ch++)
            {
                double dsig = (ideal[ch] - seed[ch]) / 100.0 * satW;
                double a = Math.Abs(dsig);
                rmsSum += dsig * dsig;
                rmsN++;
                if (a > maxAbs) maxAbs = a;
                if (Math.Abs(dsig) > cap) { dsig = dsig > 0 ? cap : -cap; capped++; }
                appliedSum += dsig * dsig;
                appliedN++;
                cvec[ch] = dsig;
            }
            corr[key] = cvec;
            raw.Add(key);
            used++;
        }
        if (used == 0) return (null, null, "no usable interior nodes");

        // Light smoothing against residual-bearing neighbours only.
        var smoothed = new Dictionary<(int, int, int), double[]>();
        (int, int, int)[] steps = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)];
        foreach (var key in raw)
        {
            var sum = new double[3];
            int count = 0;
            foreach (var (di, dj, dk) in steps)
            {
                var nk = (key.Item1 + di, key.Item2 + dj, key.Item3 + dk);
                if (!raw.Contains(nk)) continue;
                var c = corr[nk];
                for (int ch = 0; ch < 3; ch++) sum[ch] += c[ch];
                count++;
            }
            if (count > 0 && smooth > 0)
            {
                var c = corr[key];
                double keep = 1 - smooth;
                smoothed[key] = [keep * c[0] + smooth * (sum[0] / count), keep * c[1] + smooth * (sum[1] / count), keep * c[2] + smooth * (sum[2] / count)];
            }
        }
        foreach (var (key, value) in smoothed) corr[key] = value;
        double postSum = 0, postMax = 0;
        int postN = 0;
        foreach (var key in raw)
        {
            foreach (var v in corr[key])
            {
                postSum += v * v;
                postN++;
                if (Math.Abs(v) > postMax) postMax = Math.Abs(v);
            }
        }
        var report = new LutSolveReport
        {
            Mode = "matrix_plus_residuals",
            NodesUsed = used,
            NodesSkippedDark = skipped,
            ChannelsCapped = capped,
            ChannelsShrunkToZero = shrunk,
            ResidualCap = cap,
            ResidualNoiseFloor = noiseFloor,
            ResidualSmooth = smooth,
            ResidualMinY = minY,
            ResidualSignalRms = rmsN > 0 ? Math.Sqrt(rmsSum / rmsN) : 0,
            ResidualSignalMax = maxAbs,
            ResidualAppliedRms = postN > 0 ? Math.Sqrt(postSum / postN) : appliedN > 0 ? Math.Sqrt(appliedSum / appliedN) : 0,
            ResidualAppliedMax = postMax,
            ResidualTargetErrorYRms = errYN > 0 ? Math.Sqrt(errYSum / errYN) : 0,
            AxisLevels = fracs.Length,
        };
        return (new ResidualGrid { Fracs = fracs, Corr = corr }, report, null);
    }

    private static double[] ApplyResidual(ResidualGrid grid, double[] output, int r, int g, int b, int size)
    {
        var fracs = grid.Fracs;
        int n = fracs.Length;
        if (n < 2 || size < 2) return output;
        int den = Math.Max(size - 1, 1);
        var f = new[] { Clamp((double)r / den, 0, 1), Clamp((double)g / den, 0, 1), Clamp((double)b / den, 0, 1) };
        var lo = new int[3];
        var t = new double[3];
        for (int ch = 0; ch < 3; ch++)
        {
            int c = 0;
            while (c < n - 2 && fracs[c + 1] <= f[ch]) c++;
            double span = fracs[c + 1] - fracs[c];
            double tt = span > 0 ? (f[ch] - fracs[c]) / span : 0;
            t[ch] = Clamp(tt, 0, 1);
            lo[ch] = c;
        }
        var add = new double[3];
        for (int di = 0; di <= 1; di++)
        for (int dj = 0; dj <= 1; dj++)
        for (int dk = 0; dk <= 1; dk++)
        {
            double w = (di == 1 ? t[0] : 1 - t[0]) * (dj == 1 ? t[1] : 1 - t[1]) * (dk == 1 ? t[2] : 1 - t[2]);
            if (w <= 0) continue;
            if (!grid.Corr.TryGetValue((lo[0] + di, lo[1] + dj, lo[2] + dk), out var c)) continue;
            for (int ch = 0; ch < 3; ch++) add[ch] += w * c[ch];
        }
        double mx = Math.Max(Math.Max(f[0], f[1]), f[2]), mn = Math.Min(Math.Min(f[0], f[1]), f[2]);
        double sat = mx > 1e-9 ? (mx - mn) / mx : 0;
        double satW = sat <= 0.05 ? 0 : sat >= 0.22 ? 1 : (sat - 0.05) / (0.22 - 0.05);
        if (satW <= 0) return output;
        return [output[0] + 100 * add[0] * satW, output[1] + 100 * add[1] * satW, output[2] + 100 * add[2] * satW];
    }
}
