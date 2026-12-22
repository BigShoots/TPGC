using System.Globalization;
using System.Text.RegularExpressions;

namespace Tpgc.Calibration.Lut;

/// <summary>One measured profiling patch: its name as "R/G/B" signal percentages and its XYZ.</summary>
public sealed record LutReading(string Name, double X, double Y, double Z);

/// <summary>
/// What the 3D LUT solver is asked to do. The fields follow the body of the PGenerator+ solve
/// request (POST /api/3d-lut/solve); unset optional fields take the same defaults.
/// </summary>
public sealed record LutSolveRequest
{
    /// <summary>The measured profiling patches. Names that are not "R/G/B" percentages are ignored.</summary>
    public required IReadOnlyList<LutReading> Readings { get; init; }

    /// <summary>"sdr" or "hdr10". Anything else is solved as SDR, as on the Pi.</summary>
    public string SignalMode { get; init; } = "sdr";

    /// <summary>"bt709", "bt2020", "p3d65", "p3dci", or "auto"/null to follow the signal.</summary>
    public Tpgc.Core.Color.Chromaticity? TargetWhite { get; init; }
    public string? TargetGamut { get; init; }

    /// <summary>"bt1886", "2.2", "2.4", "srgb", "st2084", or empty for the signal's default.</summary>
    public string? TargetGamma { get; init; }

    /// <summary>The display type the meter correction was chosen for ("oled_generic", "qdoled", ...).</summary>
    public string DisplayType { get; init; } = "";

    /// <summary>The profiling method: "matrix", "lattice", "skeleton" or "hybrid".</summary>
    public string Method { get; init; } = "matrix";

    /// <summary>Export cube size: 17, 33 or 65. Other values give 33.</summary>
    public int CubeSize { get; init; } = 33;

    /// <summary>
    /// Solve the grey axis into the cube (true) or keep it as identity (false). Null follows the
    /// mode: included for a stand-alone solve, identity for the LG AutoCal solve.
    /// </summary>
    public bool? IncludeGreyscale { get; init; }

    /// <summary>Hybrid and skeleton: blend the inverse toward the matrix at mid saturation. Null means on.</summary>
    public bool? MidSatMatrixBlend { get; init; }

    /// <summary>Strength of <see cref="MidSatMatrixBlend"/>; null or non-positive gives 0.55.</summary>
    public double? MidSatMatrixBlendStrength { get; init; }

    /// <summary>WRGB chromatic luminance compensation; null follows the method.</summary>
    public bool? ChromaLumaCompensation { get; init; }

    /// <summary>Strength of the chromatic luminance compensation; null or non-positive gives 0.8.</summary>
    public double? ChromaLumaCompensationStrength { get; init; }

    /// <summary>Skip the forward model and residuals: a matrix-only cube. HDR10 always solves this way.</summary>
    public bool MatrixOnly { get; init; }

    /// <summary>Do not build the measured forward model even for skeleton and hybrid profiles.</summary>
    public bool DisableForwardModel { get; init; }

    /// <summary>Operator target white in cd/m2 that replaces the measured white for the curve; null uses the reading.</summary>
    public double? TargetWhiteLuminance { get; init; }

    /// <summary>Operator target black in cd/m2 that replaces the measured black for the curve; null uses the reading.</summary>
    public double? TargetBlackLuminance { get; init; }

    /// <summary>Residual cap in drive fraction; null uses the method default.</summary>
    public double? ResidualCap { get; init; }

    /// <summary>Residual noise floor; null gives 0.</summary>
    public double? ResidualNoiseFloor { get; init; }

    /// <summary>Residual neighbour smoothing 0 to 1; null uses the method default.</summary>
    public double? ResidualSmooth { get; init; }

    /// <summary>Darkest node luminance (cd/m2) used for residuals; null gives 0.15.</summary>
    public double? ResidualMinY { get; init; }

    /// <summary>Keep the nodes next to the grey axis as identity too (older LG generations).</summary>
    public bool NeutralNeighborhoodIdentity { get; init; }

    /// <summary>
    /// True for the stand-alone export solve (any display). False solves in the LG AutoCal domain:
    /// gamma 2.2 for HDR, the BT.2020 container for HDR and identity greys by default.
    /// </summary>
    public bool SolveOnly { get; init; } = true;

    /// <summary>The signal mode after the Pi's normalisation: "sdr" or "hdr10".</summary>
    public string NormalizedSignalMode => SanitizeSignalMode(SignalMode);

    /// <summary>The method after normalisation (unknown names and every HDR10 solve become matrix).</summary>
    public string NormalizedMethod
    {
        get
        {
            var m = (Method ?? "").Trim().ToLowerInvariant();
            if (m is not ("matrix" or "lattice" or "skeleton" or "hybrid")) m = "matrix";
            if (NormalizedSignalMode == "hdr10") m = "matrix";
            return m;
        }
    }

    /// <summary>The export cube size after normalisation.</summary>
    public int NormalizedCubeSize => CubeSize is 17 or 33 or 65 ? CubeSize : 33;

    private static string Compact(string? v) => Regex.Replace((v ?? "").Trim().ToLowerInvariant(), "[^a-z0-9]+", "");

    /// <summary>Maps a signal mode label to "sdr" or "hdr10".</summary>
    public static string SanitizeSignalMode(string? raw) => Compact(raw) switch
    {
        "hdr" or "hdr10" or "pq" or "st2084" => "hdr10",
        _ => "sdr",
    };

    /// <summary>Maps a gamut label to a gamut key, with the signal's default for "auto" or unknown.</summary>
    public static string SanitizeTargetGamut(string? raw, string signalMode)
    {
        var fallback = signalMode == "hdr10" ? "bt2020" : "bt709";
        return Compact(raw) switch
        {
            "p3" or "p3d65" or "displayp3" => "p3d65",
            "dci" or "dcip3" or "p3dci" => "p3dci",
            "2020" or "rec2020" or "bt2020" => "bt2020",
            // As on the Pi, BT.709 is only ever the SDR default: an HDR10 solve asking for it gets BT.2020.
            _ => fallback,
        };
    }

    /// <summary>Maps a curve label to a curve key, with the signal's default for empty or unknown.</summary>
    public static string SanitizeTargetGamma(string? raw, string signalMode)
    {
        bool hdr = signalMode == "hdr10";
        var fallback = hdr ? "st2084" : "bt1886";
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        return Compact(raw) switch
        {
            "bt1886" or "1886" => "bt1886",
            "srgb" => "srgb",
            "22" or "gamma22" => "2.2",
            "24" or "gamma24" => "2.4",
            "st2084" or "smpte2084" or "pq" => hdr ? "st2084" : "bt1886",
            _ => fallback,
        };
    }

    /// <summary>Parses an "R/G/B" percentage name into signal fractions.</summary>
    public static bool TryParseTriplet(string? name, out double r, out double g, out double b)
    {
        r = g = b = 0;
        var m = Regex.Match(name ?? "", @"^([0-9.]+)/([0-9.]+)/([0-9.]+)$");
        if (!m.Success) return false;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out r)
            || !double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out g)
            || !double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out b)) return false;
        r /= 100;
        g /= 100;
        b /= 100;
        return true;
    }
}

/// <summary>The solve could not run; the message says why, in the Pi's words.</summary>
public sealed class LutSolveException(string message) : Exception(message);

/// <summary>Progress of a solve, as the Pi's solve status reports it.</summary>
public sealed record LutSolveProgress(string Message, string CurrentName, double Percent);

/// <summary>How the cube was solved and the residual statistics, as in the Pi's solve report.</summary>
public sealed record LutSolveReport
{
    /// <summary>"matrix_only", "matrix_plus_residuals" or "measured_inverse".</summary>
    public required string Mode { get; init; }
    public int NodesUsed { get; init; }
    public string? ResidualSkipReason { get; init; }
    public int ForwardRampLevels { get; init; }
    public int ForwardNonAdditiveCount { get; init; }
    public double ForwardNonAdditiveRms { get; init; }
    public int NodesSkippedDark { get; init; }
    public int ChannelsCapped { get; init; }
    public int ChannelsShrunkToZero { get; init; }
    public double ResidualCap { get; init; }
    public double ResidualSmooth { get; init; }
    public double ResidualMinY { get; init; }
    public double ResidualNoiseFloor { get; init; }
    public double ResidualSignalRms { get; init; }
    public double ResidualSignalMax { get; init; }
    public double ResidualAppliedRms { get; init; }
    public double ResidualAppliedMax { get; init; }
    public double ResidualTargetErrorYRms { get; init; }
    public int AxisLevels { get; init; }

    /// <summary>The one-line description the WebUI shows when a solve finishes.</summary>
    public string Describe() => Mode switch
    {
        "measured_inverse" => $"measured inverse from {NodesUsed} nodes",
        "matrix_plus_residuals" => string.Create(CultureInfo.InvariantCulture,
            $"matrix + residuals from {NodesUsed} nodes, residual RMS {Math.Round(ResidualSignalRms * 1000) / 10}% signal"),
        _ => "matrix only" + (ResidualSkipReason is { Length: > 0 } reason ? $" ({reason})" : ""),
    };
}
