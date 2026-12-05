using System;
using System.Collections.Generic;
using System.Linq;

namespace Tpgc.Calibration.Lut;

/// <summary>
/// One white/red/green/blue drift anchor: the 100% primaries read at one moment of a long
/// profiling run. XYZ triples are as measured (black is taken off when correcting).
/// </summary>
/// <param name="Seconds">When the anchor was read, in seconds from the start of the run.</param>
public sealed record DriftAnchor(double Seconds, double[] White, double[] Red, double[] Green, double[] Blue)
{
    public double WhiteY => White[1];
}

/// <summary>What the drift correction did, for the run summary.</summary>
/// <param name="Enabled">True when at least two anchors were read and readings were corrected.</param>
/// <param name="DeltaPercent">Change of the white anchor luminance from the first to the last anchor.</param>
public sealed record DriftSummary(bool Enabled, int Anchors, int Corrected, double StartY, double EndY, double DeltaPercent, double ElapsedSeconds)
{
    /// <summary>A one-line description, or an empty string when nothing was corrected.</summary>
    public string Describe() => !Enabled ? ""
        : FormattableString.Invariant($"Drift corrected over {Anchors} anchors: white {StartY:0.##} → {EndY:0.##} cd/m² ({DeltaPercent:+0.00;-0.00;0.00}%) in {ElapsedSeconds / 60:0.#} min");
}

/// <summary>
/// Multi-anchor WRGB drift correction for the volume profiles (lattice, skeleton, hybrid) of
/// 3D LUT AutoCal, after the PGenerator+ worker: every profile reading is mapped back to the
/// first anchor by the first anchor's primary matrix times the inverse of the primary matrix
/// interpolated at the reading's time between the anchors around it.
/// </summary>
public static class VolumeDrift
{
    /// <summary>An anchor is due after this many seconds since the last one.</summary>
    public const double IntervalSeconds = 180;

    /// <summary>An anchor is due after this many profile patches since the last one.</summary>
    public const int IntervalPatches = 40;

    /// <summary>True for the profiling methods that take drift anchors (not the 5-point matrix).</summary>
    public static bool AppliesTo(string method) => method is "lattice" or "skeleton" or "hybrid";

    /// <summary>The anchors around a time and the fraction of the way from the first to the second.</summary>
    public static (DriftAnchor A, DriftAnchor B, double Fraction) Bracket(IReadOnlyList<DriftAnchor> anchors, double seconds)
    {
        if (anchors.Count == 0) throw new ArgumentException("No drift anchors.", nameof(anchors));
        var sorted = anchors.OrderBy(a => a.Seconds).ToList();
        if (sorted.Count == 1 || seconds <= sorted[0].Seconds) return (sorted[0], sorted[0], 0);
        if (seconds >= sorted[^1].Seconds) return (sorted[^1], sorted[^1], 0);
        for (int i = 0; i < sorted.Count - 1; i++)
        {
            double t0 = sorted[i].Seconds, t1 = sorted[i + 1].Seconds;
            if (seconds > t1) continue;
            double span = t1 - t0;
            double f = span > 1e-9 ? (seconds - t0) / span : 0;
            return (sorted[i], sorted[i + 1], LutMath.Clamp(f, 0, 1));
        }
        return (sorted[^1], sorted[^1], 0);
    }

    private static double[][] Primaries(DriftAnchor a, double[] black) =>
        LutMath.FromColumns(LutMath.Sub(a.Red, black), LutMath.Sub(a.Green, black), LutMath.Sub(a.Blue, black));

    private static double[][] Interpolate(DriftAnchor a, DriftAnchor b, double f, double[] black)
    {
        double[] Mix(double[] x, double[] y) => LutMath.Add(LutMath.Scale(LutMath.Sub(x, black), 1 - f), LutMath.Scale(LutMath.Sub(y, black), f));
        return LutMath.FromColumns(Mix(a.Red, b.Red), Mix(a.Green, b.Green), Mix(a.Blue, b.Blue));
    }

    /// <summary>
    /// One reading mapped back to the first anchor. Returned unchanged with fewer than two
    /// anchors or when the interpolated primaries cannot be inverted.
    /// </summary>
    public static double[] Correct(double[] xyz, double[] black, double seconds, IReadOnlyList<DriftAnchor> anchors)
    {
        if (anchors.Count < 2) return xyz;
        var first = anchors.OrderBy(a => a.Seconds).First();
        var (a, b, f) = Bracket(anchors, seconds);
        if (LutMath.Inverse(Interpolate(a, b, f, black)) is not { } inverse) return xyz;
        var map = LutMath.Multiply(Primaries(first, black), inverse);
        return LutMath.Add(black, LutMath.Multiply(map, LutMath.Sub(xyz, black)));
    }

    /// <summary>
    /// Corrects every profile reading. The black reference is the profile's 0/0/0 reading when
    /// there is one; readings without a time are left alone.
    /// </summary>
    public static (List<LutReading> Readings, DriftSummary Summary) CorrectAll(
        IReadOnlyList<(LutReading Reading, double Seconds)> readings, IReadOnlyList<DriftAnchor> anchors)
    {
        var black = new double[3];
        foreach (var (reading, _) in readings)
        {
            if (LutSolveRequest.TryParseTriplet(reading.Name, out var r, out var g, out var b) && r == 0 && g == 0 && b == 0)
            {
                black = [reading.X, reading.Y, reading.Z];
                break;
            }
        }
        var sorted = anchors.OrderBy(a => a.Seconds).ToList();
        var output = new List<LutReading>(readings.Count);
        int corrected = 0;
        foreach (var (reading, seconds) in readings)
        {
            if (sorted.Count < 2)
            {
                output.Add(reading);
                continue;
            }
            var c = Correct([reading.X, reading.Y, reading.Z], black, seconds, sorted);
            output.Add(reading with { X = c[0], Y = c[1], Z = c[2] });
            corrected++;
        }
        double startY = sorted.Count > 0 ? sorted[0].WhiteY : 0, endY = sorted.Count > 0 ? sorted[^1].WhiteY : 0;
        var summary = new DriftSummary(
            corrected > 0 && sorted.Count >= 2, sorted.Count, corrected, startY, endY,
            startY > 0 ? (endY - startY) / startY * 100 : 0,
            sorted.Count > 0 ? sorted[^1].Seconds - sorted[0].Seconds : 0);
        return (output, summary);
    }
}
