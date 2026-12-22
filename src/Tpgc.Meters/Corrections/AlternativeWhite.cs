using System.Globalization;
using Tpgc.Core.Color;

namespace Tpgc.Meters.Corrections;

/// <summary>Match daylight or a reference display under a second observer and return CIE 1931 xy.</summary>
public static class AlternativeWhite
{
    // PGAlternativeWhite.pm tables, XYZ at 380..780 nm (1 nm), then D65 at 5 nm.
    private static readonly double[][] Tables = ReadTables();

    private static double[][] ReadTables()
    {
        using var reader = new StreamReader(typeof(AlternativeWhite).Assembly
            .GetManifestResourceStream("Tpgc.Meters.Corrections.Observers.txt")!);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(row => row.Split(' ').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray()).ToArray();
    }

    public static Chromaticity Match(SpectralCorrection display, string observer, SpectralCorrection? reference = null)
    {
        int offset = observer switch
        {
            "1964_10" => 3, "2015_2" => 6, "2015_10" => 9, "1978_2" => 12,
            _ => throw new ArgumentException("Unknown observer.")
        };
        var (standard, alternate) = Analyse(display, offset, false);
        CieXyz target;
        if (reference is null)
            target = Integrate(Tables[15], 380, 780, display, offset);
        else
        {
            var (from, to) = Analyse(reference, offset, true);
            target = MatchMix(from, to, new Chromaticity(.3127, .329).ToUnitXyz());
        }
        var xy = MatchMix(alternate, standard, target.Scale(1 / target.Y)).ToChromaticity();
        if (!xy.IsValid) throw new InvalidDataException("Invalid white point.");
        return xy;
    }

    private static CieXyz Integrate(IReadOnlyList<double> values, double start, double end, SpectralCorrection range, int offset)
    {
        CieXyz sum = default;
        for (int nm = (int)Math.Max(380, Math.Ceiling(range.StartNm)); nm <= Math.Min(780, range.EndNm); nm++)
        {
            double pos = (nm - start) * (values.Count - 1) / (end - start);
            int i = Math.Clamp((int)pos, 0, values.Count - 2);
            double power = values[i] + (pos - i) * (values[i + 1] - values[i]);
            int k = nm - 380;
            sum += new CieXyz(Tables[offset][k], Tables[offset + 1][k], Tables[offset + 2][k]).Scale(power);
        }
        return sum;
    }

    private static (CieXyz[], CieXyz[]) Analyse(SpectralCorrection d, int offset, bool reference)
    {
        if (d.Samples.Count < 3 || (!reference && d.Samples.Count > 4) || d.StartNm > 450 || d.EndNm < 650 || d.Bands < 2)
            throw new InvalidDataException("Choose a single display profile with RGB spectra covering 450 to 650 nm.");
        CieXyz[] Read(int observer) => d.Samples.Select(s => Integrate(s.Values, d.StartNm, d.EndNm, d, observer)).ToArray();
        var std = Read(0);
        var alt = Read(offset);
        if (std.Concat(alt).Any(s => !(s.Y > 0))) throw new InvalidDataException("Empty spectrum.");
        var xy = std.Select(s => s.ToChromaticity()).ToArray();
        var indices = Enumerable.Range(0, xy.Length).ToArray();
        int r = indices.MaxBy(i => xy[i].X), g = indices.MaxBy(i => xy[i].Y), b = indices.MinBy(i => xy[i].Y);
        int[] rgb = [r, g, b];
        if (rgb.Distinct().Count() != 3 || xy[r].X < .55 || xy[g].Y < .5 || xy[b].Y > .2)
            throw new InvalidDataException("Cannot identify RGB primaries in this profile.");
        if (xy.Length == 4)
        {
            int w = 6 - r - g - b;
            if (double.Hypot(xy[w].X - .3127, xy[w].Y - .329) > .1)
                throw new InvalidDataException("The white spectrum is too far from D65.");
            rgb = [r, g, b, w];
        }
        return (rgb.Select(i => std[i]).ToArray(), rgb.Select(i => alt[i]).ToArray());
    }

    // Use the least added light from two primaries plus measured white, falling back to RGB alone.
    private static CieXyz MatchMix(CieXyz[] source, CieXyz[] result, CieXyz target)
    {
        static Matrix3? Inverse(CieXyz a, CieXyz b, CieXyz c) =>
            new Matrix3(a.X,b.X,c.X, a.Y,b.Y,c.Y, a.Z,b.Z,c.Z).Inverse();
        if (source.Length == 4)
        {
            var w = source[3];
            double best = double.PositiveInfinity;
            CieXyz mix = default;
            for (int i = 0; i < 3; i++)
            {
                int j = (i + 1) % 3;
                if (Inverse(source[i], source[j], target.Scale(-1)) is not { } inv) continue;
                var (a,b,y) = inv.Transform(-w.X,-w.Y,-w.Z);
                double added = a * source[i].Y + b * source[j].Y;
                if (y <= 0 || a * source[i].Y < -1e-9 * w.Y || b * source[j].Y < -1e-9 * w.Y || added >= best) continue;
                best = added;
                mix = result[3] + result[i].Scale(a) + result[j].Scale(b);
            }
            if (double.IsFinite(best)) return mix;
        }
        if (Inverse(source[0], source[1], source[2]) is { } matrix)
        {
            var (r,g,b) = matrix.Transform(target.X,target.Y,target.Z);
            if (r > 0 && g > 0 && b > 0) return result[0].Scale(r) + result[1].Scale(g) + result[2].Scale(b);
        }
        throw new InvalidDataException("The display cannot reproduce the selected white.");
    }
}
