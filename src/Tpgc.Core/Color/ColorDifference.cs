namespace Tpgc.Core.Color;

/// <summary>Colour difference formulas. Unless stated, the first argument is the measurement and the second the reference.</summary>
public static class ColorDifference
{
    private const double Pow25To7 = 6103515625.0;

    /// <summary>CIE 1976 delta E: Euclidean distance in L*a*b*.</summary>
    public static double DeltaE76(CieLab a, CieLab b)
    {
        double dl = a.L - b.L, da = a.A - b.A, db = a.B - b.B;
        return Math.Sqrt(dl * dl + da * da + db * db);
    }

    /// <summary>
    /// CIE 1994 delta E with SL = 1, SC = 1 + 0.045 C1 and SH = 1 + 0.015 C1, where C1 is the chroma
    /// of the first colour. Weights of zero are treated as 1.
    /// </summary>
    public static double DeltaE94(CieLab a, CieLab b, double kL = 1, double kC = 1, double kH = 1)
    {
        if (kL == 0) kL = 1;
        if (kC == 0) kC = 1;
        if (kH == 0) kH = 1;
        double dl = a.L - b.L;
        double c1 = Hypot(a.A, a.B), c2 = Hypot(b.A, b.B);
        double dc = c1 - c2;
        double da = a.A - b.A, db = a.B - b.B;
        double dhSq = Math.Max(0, da * da + db * db - dc * dc);
        double sc = 1 + 0.045 * c1, sh = 1 + 0.015 * c1;
        return Math.Sqrt(Math.Pow(dl / kL, 2) + Math.Pow(dc / (kC * sc), 2) + dhSq / Math.Pow(kH * sh, 2));
    }

    /// <summary>CMC(l:c) delta E. Weights of zero are treated as 1.</summary>
    public static double DeltaECmc(CieLab a, CieLab b, double l = 1, double c = 1)
    {
        if (l == 0) l = 1;
        if (c == 0) c = 1;
        double c1 = Hypot(a.A, a.B), c2 = Hypot(b.A, b.B);
        double dc = c1 - c2, dl = a.L - b.L;
        double da = a.A - b.A, db = a.B - b.B;
        double dhSq = Math.Max(0, da * da + db * db - dc * dc);
        double h1 = Math.Atan2(a.B, a.A) * 180 / Math.PI;
        if (h1 < 0) h1 += 360;
        double f = Math.Sqrt(Math.Pow(c1, 4) / (Math.Pow(c1, 4) + 1900));
        double t = h1 >= 164 && h1 <= 345
            ? 0.56 + Math.Abs(0.2 * Math.Cos((h1 + 168) * Math.PI / 180))
            : 0.36 + Math.Abs(0.4 * Math.Cos((h1 + 35) * Math.PI / 180));
        double sl = a.L < 16 ? 0.511 : 0.040975 * a.L / (1 + 0.01765 * a.L);
        double sc = 0.0638 * c1 / (1 + 0.0131 * c1) + 0.638;
        double sh = sc * (f * t + 1 - f);
        return Math.Sqrt(Math.Pow(dl / (l * sl), 2) + Math.Pow(dc / (c * sc), 2) + dhSq / (sh * sh));
    }

    /// <summary>CIEDE2000 with kL = kC = kH = 1.</summary>
    public static double DeltaE2000(CieLab a, CieLab b) => DeltaE2000Core(a, b, null);

    /// <summary>CIEDE2000 between two XYZ colours relative to a white.</summary>
    public static double DeltaE2000(CieXyz a, CieXyz b, CieXyz white, LabRatioPolicy policy = LabRatioPolicy.SignedLinear)
        => DeltaE2000(a.ToLab(white, policy), b.ToLab(white, policy));

    /// <summary>
    /// CIEDE2000 with the lightness weight replaced by a luminance-dependent threshold
    /// (<see cref="LightnessThreshold"/>) when either luminance is positive. With both at zero it
    /// equals <see cref="DeltaE2000(CieLab, CieLab)"/>.
    /// </summary>
    public static double DeltaE2000Jnd(CieLab a, CieLab b, double measuredNits, double referenceNits)
    {
        measuredNits = TransferFunctions.Finite(measuredNits);
        referenceNits = TransferFunctions.Finite(referenceNits);
        if (measuredNits > 0 || referenceNits > 0)
            return DeltaE2000Core(a, b, LightnessThreshold(Math.Max(Math.Max(measuredNits, referenceNits), 0.005)));
        return DeltaE2000Core(a, b, null);
    }

    /// <summary>
    /// Just-noticeable L* step at a luminance in cd/m2: a Weber fraction of 0.0106 * sqrt(100/L)
    /// carried through the slope of L* against a 100 cd/m2 white, never below 0.05.
    /// </summary>
    public static double LightnessThreshold(double nits)
    {
        double lc = Math.Max(0.005, nits);
        double dlOverL = 0.0106 * Math.Sqrt(100 / lc);
        const double yn = 100;
        double r = lc / yn;
        double slope = r > 0.008856 ? (1.0 / 3.0) * Math.Pow(r, -2.0 / 3.0) : 903.2963 / 116;
        double dLstar = 116 * slope * (lc * dlOverL) / yn;
        return Math.Max(dLstar, 0.05);
    }

    private static double DeltaE2000Core(CieLab lab1, CieLab lab2, double? lightnessWeight)
    {
        const double rad = Math.PI / 180;
        double dl = lab2.L - lab1.L;
        double c1 = Math.Sqrt(lab1.A * lab1.A + lab1.B * lab1.B);
        double c2 = Math.Sqrt(lab2.A * lab2.A + lab2.B * lab2.B);
        double cb = (c1 + c2) / 2;
        double cb7 = Math.Pow(cb, 7);
        double g = 0.5 * (1 - Math.Sqrt(cb7 / (cb7 + Pow25To7)));
        double a1p = lab1.A * (1 + g), a2p = lab2.A * (1 + g);
        double c1p = Math.Sqrt(a1p * a1p + lab1.B * lab1.B);
        double c2p = Math.Sqrt(a2p * a2p + lab2.B * lab2.B);
        double dcp = c2p - c1p;
        double h1p = a1p == 0 && lab1.B == 0 ? 0 : Math.Atan2(lab1.B, a1p) * 180 / Math.PI;
        if (h1p < 0) h1p += 360;
        double h2p = a2p == 0 && lab2.B == 0 ? 0 : Math.Atan2(lab2.B, a2p) * 180 / Math.PI;
        if (h2p < 0) h2p += 360;
        double cprod = c1p * c2p;
        double dhp = 0;
        if (cprod != 0)
        {
            dhp = h2p - h1p;
            if (dhp > 180) dhp -= 360;
            else if (dhp < -180) dhp += 360;
        }
        double dHp = 2 * Math.Sqrt(cprod) * Math.Sin(dhp * Math.PI / 360);
        double lbp = (lab1.L + lab2.L) / 2;
        double cbp = (c1p + c2p) / 2;
        double hbp;
        if (cprod == 0) hbp = h1p + h2p;
        else if (Math.Abs(h1p - h2p) <= 180) hbp = (h1p + h2p) / 2;
        else if (h1p + h2p < 360) hbp = (h1p + h2p + 360) / 2;
        else hbp = (h1p + h2p - 360) / 2;
        double t = 1 - 0.17 * Math.Cos((hbp - 30) * rad) + 0.24 * Math.Cos(2 * hbp * rad)
            + 0.32 * Math.Cos((3 * hbp + 6) * rad) - 0.20 * Math.Cos((4 * hbp - 63) * rad);
        double sl = lightnessWeight ?? 1 + 0.015 * Math.Pow(lbp - 50, 2) / Math.Sqrt(20 + Math.Pow(lbp - 50, 2));
        double sc = 1 + 0.045 * cbp;
        double sh = 1 + 0.015 * cbp * t;
        double cbp7 = Math.Pow(cbp, 7);
        double rt = -2 * Math.Sqrt(cbp7 / (cbp7 + Pow25To7))
            * Math.Sin(60 * Math.Exp(-Math.Pow((hbp - 275) / 25, 2)) * rad);
        return Math.Sqrt(Math.Pow(dl / sl, 2) + Math.Pow(dcp / sc, 2) + Math.Pow(dHp / sh, 2)
            + rt * (dcp / sc) * (dHp / sh));
    }

    /// <summary>
    /// Converts absolute XYZ (cd/m2) to ICtCp: XYZ to BT.2020 RGB with negatives clipped to zero,
    /// to LMS, PQ encoding, then the BT.2100 ICtCp matrix.
    /// </summary>
    public static ICtCp XyzToICtCp(CieXyz xyz)
    {
        double x = TransferFunctions.Finite(xyz.X), y = TransferFunctions.Finite(xyz.Y), z = TransferFunctions.Finite(xyz.Z);
        double r = 1.7166511880 * x - 0.3556707838 * y - 0.2533662814 * z;
        double g = -0.6666843518 * x + 1.6164812366 * y + 0.0157685458 * z;
        double b = 0.0176398574 * x - 0.0427706133 * y + 0.9421031212 * z;
        if (r < 0) r = 0;
        if (g < 0) g = 0;
        if (b < 0) b = 0;
        double l = (1688 * r + 2146 * g + 262 * b) / 4096;
        double m = (683 * r + 2951 * g + 462 * b) / 4096;
        double s = (99 * r + 309 * g + 3688 * b) / 4096;
        double lp = TransferFunctions.PqEncode(l), mp = TransferFunctions.PqEncode(m), sp = TransferFunctions.PqEncode(s);
        return new ICtCp(
            0.5 * lp + 0.5 * mp,
            (6610 * lp - 13613 * mp + 7003 * sp) / 4096,
            (17933 * lp - 17390 * mp - 543 * sp) / 4096);
    }

    /// <summary>
    /// Delta E ITP (BT.2124) between two absolute XYZ colours in cd/m2:
    /// 720 * sqrt(dI^2 + 0.25 dT^2 + dP^2).
    /// </summary>
    public static double DeltaEItp(CieXyz a, CieXyz b)
    {
        var p = XyzToICtCp(a);
        var q = XyzToICtCp(b);
        double di = p.I - q.I, dt = p.T - q.T, dp = p.P - q.P;
        return 720 * Math.Sqrt(di * di + 0.25 * dt * dt + dp * dp);
    }

    /// <summary>Delta E ITP without the intensity term: 720 * sqrt(0.25 dT^2 + dP^2).</summary>
    public static double DeltaEItpChromaOnly(CieXyz a, CieXyz b)
    {
        var p = XyzToICtCp(a);
        var q = XyzToICtCp(b);
        double dt = p.T - q.T, dp = p.P - q.P;
        return 720 * Math.Sqrt(0.25 * dt * dt + dp * dp);
    }

    /// <summary>
    /// Chromaticity-only difference: 1300 times the distance in u'v'. Zero when either colour has no
    /// defined chromaticity.
    /// </summary>
    public static double DeltaUv(CieXyz a, CieXyz b)
    {
        double d = a.X + 15 * a.Y + 3 * a.Z, dr = b.X + 15 * b.Y + 3 * b.Z;
        if (d <= 0 || dr <= 0) return 0;
        double u = 4 * a.X / d, v = 9 * a.Y / d;
        double ur = 4 * b.X / dr, vr = 9 * b.Y / dr;
        return 1300 * Math.Sqrt((u - ur) * (u - ur) + (v - vr) * (v - vr));
    }

    /// <summary>
    /// CIE 1976 L*u*v* delta E. Each colour has its own white luminance for L*; the adaptation white
    /// sets u'n, v'n. L* uses the short constants 0.008856 and 903.3.
    /// </summary>
    public static double DeltaELuv(CieXyz a, double whiteYa, CieXyz b, double whiteYb, CieXyz adaptationWhite)
    {
        double l1 = Lightness.FromLuminanceShort(a.Y, whiteYa), l2 = Lightness.FromLuminanceShort(b.Y, whiteYb);
        double d1 = a.X + 15 * a.Y + 3 * a.Z, d2 = b.X + 15 * b.Y + 3 * b.Z;
        double dn = adaptationWhite.X + 15 * adaptationWhite.Y + 3 * adaptationWhite.Z;
        if (d1 <= 0 || dn <= 0) return Math.Abs(l1 - l2);
        double un = 4 * adaptationWhite.X / dn, vn = 9 * adaptationWhite.Y / dn;
        double u1 = 13 * l1 * (4 * a.X / d1 - un), v1 = 13 * l1 * (9 * a.Y / d1 - vn);
        double u2 = d2 > 0 ? 13 * l2 * (4 * b.X / d2 - un) : 0, v2 = d2 > 0 ? 13 * l2 * (9 * b.Y / d2 - vn) : 0;
        return Math.Sqrt((l1 - l2) * (l1 - l2) + (u1 - u2) * (u1 - u2) + (v1 - v2) * (v1 - v2));
    }

    /// <summary>
    /// The L*u*v* delta E offered as the "Luv 1976" chart option. It keeps a long-standing variant of
    /// u' = 4x / (10x + 3) in place of 4x / (-2x + 12y + 3); v' is standard. The white chromaticity
    /// goes through the same formulas.
    /// </summary>
    public static double DeltaELuvLegacy(CieXyz a, double whiteYa, CieXyz b, double whiteYb, Chromaticity white)
    {
        double l1 = Lightness.FromLuminance(a.Y, whiteYa), l2 = Lightness.FromLuminance(b.Y, whiteYb);
        double uw = 4 * white.X / (10 * white.X + 3);
        double vw = 9 * white.Y / (-2 * white.X + 12 * white.Y + 3);
        var (ua, va) = LegacyUv(a);
        var (ub, vb) = LegacyUv(b);
        double u1 = 13 * l1 * (ua - uw), v1 = 13 * l1 * (va - vw);
        double u2 = 13 * l2 * (ub - uw), v2 = 13 * l2 * (vb - vw);
        double dl = l1 - l2, du = u1 - u2, dv = v1 - v2;
        return Math.Sqrt(dl * dl + du * du + dv * dv);
    }

    private static (double U, double V) LegacyUv(CieXyz c)
    {
        double s = c.X + c.Y + c.Z;
        if (s <= 0) return (0, 0);
        double x = c.X / s, y = c.Y / s;
        return (4 * x / (10 * x + 3), 9 * y / (-2 * x + 12 * y + 3));
    }

    private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
}

/// <summary>Correlated colour temperature.</summary>
public static class ColorTemperature
{
    /// <summary>
    /// McCamy's cubic approximation from xy: n = (x - 0.3320) / (0.1858 - y),
    /// CCT = 449 n^3 + 3525 n^2 + 6823.3 n + 5520.33. Returns null for y at or below zero, at the
    /// denominator singularity, and for results outside 1000 to 25000 K.
    /// </summary>
    public static double? McCamy(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
        if (y <= 0) return null;
        double d = 0.1858 - y;
        if (Math.Abs(d) <= 1e-15) return null;
        double n = (x - 0.3320) / d;
        double cct = 449 * n * n * n + 3525 * n * n + 6823.3 * n + 5520.33;
        return cct >= 1000 && cct <= 25000 ? cct : null;
    }

    /// <summary>McCamy CCT of a chromaticity.</summary>
    public static double? McCamy(Chromaticity c) => McCamy(c.X, c.Y);

    /// <summary>
    /// McCamy CCT of an XYZ colour, rounded to a whole kelvin. Returns 0 when the colour is black or
    /// the estimate is out of range.
    /// </summary>
    public static int McCamyRounded(CieXyz xyz)
    {
        double total = xyz.X + xyz.Y + xyz.Z;
        if (!(total > 1e-15)) return 0;
        double? cct = McCamy(xyz.X / total, xyz.Y / total);
        return cct is { } k ? (int)Math.Round(k, MidpointRounding.ToEven) : 0;
    }
}
