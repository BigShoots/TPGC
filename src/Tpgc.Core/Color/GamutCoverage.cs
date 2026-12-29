namespace Tpgc.Core.Color;

/// <summary>How much of a target gamut a measured one covers.</summary>
public static class GamutCoverage
{
    /// <summary>
    /// The area the two triangles have in common over the area of the target, in percent, or null
    /// when the target has no area. Both are red, green and blue in the same chromaticity diagram.
    /// </summary>
    public static double? Percent(IReadOnlyList<(double X, double Y)> measured, IReadOnlyList<(double X, double Y)> target)
    {
        ArgumentNullException.ThrowIfNull(measured);
        ArgumentNullException.ThrowIfNull(target);
        var signed = Area(target);
        if (measured.Count < 3 || Math.Abs(signed) < 1e-9) return null;
        var turn = Math.Sign(signed);
        var shape = measured.ToList();

        // Cut the measured shape along each side of the target.
        for (var i = 0; i < target.Count && shape.Count > 0; i++)
        {
            var (a, b) = (target[i], target[(i + 1) % target.Count]);
            double Side((double X, double Y) p) => turn * (((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X)));
            var kept = new List<(double X, double Y)>();
            for (var k = 0; k < shape.Count; k++)
            {
                var (p, q) = (shape[k], shape[(k + 1) % shape.Count]);
                var (sp, sq) = (Side(p), Side(q));
                if (sp >= 0) kept.Add(p);
                if (sp * sq < 0)
                {
                    var t = sp / (sp - sq);
                    kept.Add((p.X + (t * (q.X - p.X)), p.Y + (t * (q.Y - p.Y))));
                }
            }

            shape = kept;
        }

        return shape.Count < 3 ? 0 : Math.Min(100, Math.Abs(Area(shape) / signed) * 100);
    }

    private static double Area(IReadOnlyList<(double X, double Y)> points)
    {
        double sum = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var (a, b) = (points[i], points[(i + 1) % points.Count]);
            sum += (a.X * b.Y) - (b.X * a.Y);
        }

        return sum / 2;
    }
}
