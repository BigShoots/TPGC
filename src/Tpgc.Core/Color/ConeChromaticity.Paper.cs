namespace Tpgc.Core.Color;

/// <summary>A focal colour of Cao, Pokorny and Smith (2005), in the paper's MacLeod-Boynton coordinates.</summary>
public sealed record MbFocalColour(string Name, double L, double S);

/// <summary>
/// Colour-appearance data from Cao, Pokorny and Smith (2005), Vision Research 45, 1929–1934,
/// figures 1a and 1b. The paper uses Smith-Pokorny fundamentals with equal energy at
/// (0.66, 1.0); <see cref="PaperToChart"/> maps its coordinates onto the CIE 170-2 display scale.
/// </summary>
public static partial class ConeChromaticity
{
    /// <summary>Table 3: the focal colours.</summary>
    public static IReadOnlyList<MbFocalColour> PaperFocalColours { get; } =
    [
        new("Red", 0.777, 0.54), new("Green", 0.630, 0.44), new("Blue", 0.595, 2.72), new("Yellow", 0.687, 0.13),
        new("Purple", 0.659, 2.15), new("Orange", 0.730, 0.33), new("Pink", 0.687, 1.15), new("White", 0.660, 0.87),
    ];

    // Table 4: the OSA-UCS sample gamut. Straight edges are s = a + b l; the lower-left edge is a cubic.
    private const double GamutUpper = 2.91, GamutLower = 0.13;
    private const double RightA = 14.98, RightB = -18.50;
    private const double UpperLeftA = 79.44, UpperLeftB = -131.18;
    private const double LowerLeftA = 1417.43, LowerLeftB = -6522.35, LowerLeftC = 10007.04, LowerLeftD = -5118.66;

    /// <summary>The lowest and highest paper s of the sample gamut.</summary>
    public static (double Lower, double Upper) PaperGamutS => (GamutLower, GamutUpper);

    // Table 2: the White centroid ellipse (semi-axes a, b along an axis rotated theta from l).
    private const double WhiteA = 0.127, WhiteB = 0.004, WhiteTheta = 92.68, WhiteL = 0.661, WhiteS = 0.905;

    // Table 4: equal-probability boundaries s = a + b l between adjacent names. The Red-Pink
    // intercept is +38.40: with -38.40 the Red and Pink focal colours fall on the same side.
    private static readonly (string First, string Second, double A, double B)[] RegionEdges =
    [
        ("Blue", "Purple", 31.95, -47.44), ("Purple", "Pink", 0.89, 0.47),
        ("Blue", "Green", 1.74, -1.05), ("Green", "Yellow", 37.17, -54.08),
        ("Yellow", "Orange", 8.08, -10.98), ("Orange", "Pink", 1.58, -1.32),
        ("Orange", "Red", 5.02, -5.97), ("Red", "Pink", 38.40, -50.85),
    ];

    /// <summary>A paper chromaticity in this display's MacLeod-Boynton coordinates.</summary>
    public static (double L, double S) PaperToChart(double l, double s, bool tenDegree = false)
    {
        var f = Factors(tenDegree);
        var (lc, mc, sc) = (tenDegree ? ToLms10 : ToLms2).Transform(1, 1, 1);
        double L = f[0] * lc, M = f[1] * mc, S = f[2] * sc, lm = L + M;
        var lE = RelativeL(L / lm, tenDegree);
        var sE = S / lm;
        var r = 0.66 / 0.34 * ((1 - lE) / lE);
        return (l / (l + r * (1 - l)), sE * s);
    }

    /// <summary>True when a paper chromaticity lies inside the Table 4 sample gamut.</summary>
    public static bool PaperGamutContains(double l, double s)
    {
        var cubic = LowerLeftA + LowerLeftB * l + LowerLeftC * l * l + LowerLeftD * l * l * l;
        return s <= GamutUpper + 1e-9 && s >= GamutLower - 1e-9 && s <= RightA + RightB * l + 1e-9
            && s >= UpperLeftA + UpperLeftB * l - 1e-9 && s >= cubic - 1e-6;
    }

    /// <summary>
    /// The colour name of a paper chromaticity: White inside the White ellipse, otherwise the name
    /// that wins most of its Table 4 pairwise boundaries, ties going to the nearer focal colour.
    /// </summary>
    public static string PaperRegion(double l, double s)
    {
        var theta = WhiteTheta * Math.PI / 180;
        double dx = l - WhiteL, dy = s - WhiteS;
        double u = dx * Math.Cos(theta) + dy * Math.Sin(theta), v = -dx * Math.Sin(theta) + dy * Math.Cos(theta);
        if (u * u / (WhiteA * WhiteA) + v * v / (WhiteB * WhiteB) <= 1) return "White";
        var wins = PaperFocalColours.ToDictionary(f => f.Name, _ => 0);
        foreach (var (first, second, a, b) in RegionEdges)
        {
            var reference = PaperFocalColours.First(f => f.Name == first);
            var above = s > a + b * l;
            var referenceAbove = reference.S > a + b * reference.L;
            wins[above == referenceAbove ? first : second]++;
        }
        string best = "";
        int bestScore = -1;
        var bestDistance = double.PositiveInfinity;
        foreach (var f in PaperFocalColours)
        {
            // l spans about 39 times less than s, so it is weighted to count comparably.
            var d = Math.Sqrt(Math.Pow((f.L - l) * 39, 2) + Math.Pow(f.S - s, 2));
            var score = wins[f.Name];
            if (score > bestScore || (score == bestScore && d < bestDistance))
            {
                best = f.Name;
                bestScore = score;
                bestDistance = d;
            }
        }
        return best;
    }
}
