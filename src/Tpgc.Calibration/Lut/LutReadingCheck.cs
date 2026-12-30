namespace Tpgc.Calibration.Lut;

/// <summary>Stops a 3D LUT from being built on readings no display can give.</summary>
public static class LutReadingCheck
{
    // The primaries of any display lie much further apart than this in CIE 1931 xy.
    private const double Closest = 0.08;

    private static readonly (string Name, double R, double G, double B)[] Primaries = [("red", 1, 0, 0), ("green", 0, 1, 0), ("blue", 0, 0, 1)];

    /// <summary>
    /// What is wrong with the full red, green and blue readings, or null. Two that measure the same colour mean
    /// that the screen did not change between them, and the LUT would then show one of them as the other.
    /// </summary>
    public static string? Problem(IEnumerable<LutReading> readings)
    {
        var found = new List<(string Name, double X, double Y)>();
        var all = readings.ToList();
        foreach (var (name, red, green, blue) in Primaries)
        {
            if (all.LastOrDefault(x => LutSolveRequest.TryParseTriplet(x.Name, out double a, out double b, out double c)
                && Math.Abs(a - red) + Math.Abs(b - green) + Math.Abs(c - blue) < 0.002) is not { } r) continue;
            double sum = r.X + r.Y + r.Z;
            if (!(sum > 0)) return $"The {name} patch measured black, so no 3D LUT was made. Check that the patches change on the screen, then run it again.";
            found.Add((name, r.X / sum, r.Y / sum));
        }
        for (int i = 0; i < found.Count; i++)
            for (int j = i + 1; j < found.Count; j++)
                if (Math.Sqrt(Math.Pow(found[i].X - found[j].X, 2) + Math.Pow(found[i].Y - found[j].Y, 2)) < Closest)
                    return $"The {found[i].Name} and {found[j].Name} patches measured the same colour, so the screen did not change between them. No 3D LUT was made. Run it again.";
        return null;
    }
}
