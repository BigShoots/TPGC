using Tpgc.Core.Color;

namespace Tpgc.Calibration.Series;

public static partial class SeriesBuilder
{
    private static List<Draft> BuildLattice(BuildContext c, out string title)
    {
        var p = c.Options.Lattice ?? new LatticeOptions();
        var range = ResolveChromaRange(c);
        int size = Math.Max(3, Math.Min(50, p.Size));
        int grey = p.GreyPoints < 2 ? 0 : Math.Min(101, p.GreyPoints);
        double threshold = Math.Max(0, Math.Min(50, p.ThresholdPercent));
        double peak = Math.Max(100, Math.Min(10000, p.PeakNits));

        // Position of node i on an axis as a signal fraction. Light spacing puts the nodes at equal
        // steps of light and encodes them; the two ends are exact in either case.
        double Fraction(int i, int divisions)
        {
            double t = (double)i / divisions;
            if (!p.LightSpacing) return t;
            if (i == 0) return 0;
            if (i == divisions) return 1;
            if (p.Pq)
            {
                double top = TransferFunctions.PqEncode(peak);
                return top > 0 ? TransferFunctions.PqEncode(t * peak) / top : t;
            }
            return Math.Pow(t, 1 / 2.4);
        }

        // A fraction as a percentage with one decimal, for patch names.
        static string Percent(double fraction) => (Round(fraction * 1000) / 10).ToString("0.#",
            System.Globalization.CultureInfo.InvariantCulture);

        var steps = new List<Draft>();
        void Add(string name, double fr, double fg, double fb, SeriesStepKind kind, double? stimulus)
        {
            steps.Add(new Draft
            {
                Name = name,
                R = Round(range.Min + fr * range.Span),
                G = Round(range.Min + fg * range.Span),
                B = Round(range.Min + fb * range.Span),
                InputMax = range.InputMax,
                Range = range.Range,
                Kind = kind,
                Stimulus = stimulus,
                IsWhite = fr >= 1 && fg >= 1 && fb >= 1,
                IsBlack = fr <= 0 && fg <= 0 && fb <= 0,
            });
        }

        // Optional grey ramp: white first, then black upwards.
        if (grey >= 2)
        {
            Add("G 100%", 1, 1, 1, SeriesStepKind.Greyscale, 100);
            for (int i = 0; i < grey; i++)
            {
                double f = (double)i / (grey - 1);
                if (f >= 1) continue;
                Add("G " + Percent(f) + "%", f, f, f, SeriesStepKind.Greyscale, f * 100);
            }
        }

        int divisions = size - 1;
        var axisFractions = Enumerable.Range(0, size).Select(i => Fraction(i, divisions)).ToArray();
        var nodes = new List<(double R, double G, double B)>();
        foreach (double fr in axisFractions)
        {
            foreach (double fg in axisFractions)
            {
                foreach (double fb in axisFractions)
                {
                    if (threshold > 0 && (0.2126 * fr + 0.7152 * fg + 0.0722 * fb) * 100 < threshold) continue;
                    nodes.Add((fr, fg, fb));
                }
            }
        }

        var ordered = nodes;
        if (p.Order == LatticeOrder.Spread && nodes.Count > 1)
        {
            // Step through the list with a stride near 0.618 of its length that shares no factor
            // with it, so every node is visited once.
            int total = nodes.Count;
            int stride = Math.Max(1, (int)(total * 0.618034));
            while (Gcd(stride, total) != 1) stride++;
            ordered = new List<(double, double, double)>(total);
            int index = 0;
            for (int k = 0; k < total; k++)
            {
                ordered.Add(nodes[index]);
                index = (index + stride) % total;
            }
        }
        if (p.Reverse) ordered = Enumerable.Reverse(ordered).ToList();

        // The corners white, red, green, blue and black lead, so the display's white and its
        // channel peaks are known from the first few readings.
        static int CornerRank((double R, double G, double B) n)
        {
            bool One(double v) => v >= 1;
            bool Zero(double v) => v <= 0;
            if (One(n.R) && One(n.G) && One(n.B)) return 0;
            if (One(n.R) && Zero(n.G) && Zero(n.B)) return 1;
            if (Zero(n.R) && One(n.G) && Zero(n.B)) return 2;
            if (Zero(n.R) && Zero(n.G) && One(n.B)) return 3;
            if (Zero(n.R) && Zero(n.G) && Zero(n.B)) return 4;
            return -1;
        }
        var corners = ordered.Where(n => CornerRank(n) >= 0).OrderBy(CornerRank).ToList();
        if (corners.Count > 0) ordered = [.. corners, .. ordered.Where(n => CornerRank(n) < 0)];

        foreach (var (fr, fg, fb) in ordered)
            Add(Percent(fr) + "/" + Percent(fg) + "/" + Percent(fb), fr, fg, fb, SeriesStepKind.Custom, null);

        // Only the first white and the first black serve as references.
        bool seenWhite = false, seenBlack = false;
        foreach (var step in steps)
        {
            if (step.IsWhite) { step.IsWhite = !seenWhite; seenWhite = true; }
            if (step.IsBlack) { step.IsBlack = !seenBlack; seenBlack = true; }
        }

        title = "Lattice " + size + "x" + size + "x" + size;
        return steps;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}
