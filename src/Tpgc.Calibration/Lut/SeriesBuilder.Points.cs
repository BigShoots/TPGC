namespace Tpgc.Calibration.Series;

public static partial class SeriesBuilder
{
    /// <summary>
    /// Builds a series of RGB patches given as signal fractions (0 to 1 per channel), coded in the
    /// range and depth of <paramref name="options"/> exactly as lattice nodes are. Each patch is
    /// named "R/G/B" in percent with one decimal, the name the 3D LUT solver reads.
    /// </summary>
    /// <param name="options">Signal settings; the series type is ignored.</param>
    /// <param name="fractions">The patches in measuring order.</param>
    /// <param name="title">Title of the series.</param>
    public static MeasurementSeries BuildPoints(SeriesOptions options, IEnumerable<(double R, double G, double B)> fractions, string title)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(fractions);
        var context = new BuildContext(options);
        var range = ResolveChromaRange(context);
        static string Percent(double fraction) => (Round(fraction * 1000) / 10).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        bool seenWhite = false, seenBlack = false;
        var drafts = new List<Draft>();
        foreach (var (fr, fg, fb) in fractions)
        {
            bool white = fr >= 1 && fg >= 1 && fb >= 1, black = fr <= 0 && fg <= 0 && fb <= 0;
            drafts.Add(new Draft
            {
                Name = Percent(fr) + "/" + Percent(fg) + "/" + Percent(fb),
                R = Round(range.Min + Clamp01(fr) * range.Span),
                G = Round(range.Min + Clamp01(fg) * range.Span),
                B = Round(range.Min + Clamp01(fb) * range.Span),
                InputMax = range.InputMax,
                Range = range.Range,
                Kind = SeriesStepKind.Custom,
                IsWhite = white && !seenWhite,
                IsBlack = black && !seenBlack,
            });
            seenWhite |= white;
            seenBlack |= black;
        }
        return new MeasurementSeries
        {
            Type = "lattice",
            Title = title,
            Signal = options.Signal,
            Steps = drafts.Select(d => d.ToStep(options)).ToList(),
        };
    }
}
