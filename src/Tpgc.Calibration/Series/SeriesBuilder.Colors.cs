using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Series;

public static partial class SeriesBuilder
{
    // Dolby Vision with relative mapping runs the ColorChecker patches at this fraction of peak.
    private const double DvRelativeScale = 0.68;

    /// <summary>What the colour builders share: code range, gamuts and the encoders.</summary>
    private sealed class ColorWork
    {
        public ColorWork(BuildContext context)
        {
            C = context;
            Range = ResolveChromaRange(context);
            Gamuts = new GamutSetup(context);
            Hcfr = context.Options.Colors == ColorSet.HcfrGcdClassic;
        }

        public BuildContext C { get; }
        public ChromaRange Range { get; }
        public GamutSetup Gamuts { get; }
        public bool Hcfr { get; }

        public double ToCode(double signal) => Round(Range.Min + signal * Range.Span);

        public double CodeToSignal(double code) => Range.Span > 0 ? Clamp01((code - Range.Min) / Range.Span) : 0;

        /// <summary>
        /// Code of a ColorChecker channel in relative linear light. PQ modes place 1.0 at
        /// <paramref name="referenceNits"/>, or at display white when none is given.
        /// </summary>
        public double EncodeLinear(double linear, double? referenceNits = null)
        {
            linear = Clamp01(linear);
            if (C.DvRelative) linear = Math.Min(1, linear * DvRelativeScale);
            double signal;
            if (C.PqCoded) signal = TransferFunctions.PqEncode(linear * (referenceNits ?? C.PqWhiteReference));
            else if (C.Mode == SignalMode.Hlg) signal = TransferFunctions.HlgOetf(linear);
            else if (C.Mode == SignalMode.DolbyVision) signal = linear > 0 ? Math.Pow(linear, 1 / 2.2) : 0;
            else signal = C.LinearToSignal(linear);
            return ToCode(signal);
        }

        /// <summary>Inverse of <see cref="EncodeLinear"/> for a signal fraction; PQ gives multiples of 100 cd/m2.</summary>
        public double DecodeLinear(double signal)
        {
            signal = Clamp01(signal);
            if (C.PqCoded) return TransferFunctions.PqDecode(signal) / 100;
            if (C.Mode == SignalMode.DolbyVision) return Math.Pow(signal, 2.2) / DvRelativeScale;
            return C.SignalToLinear(signal);
        }

        public Draft Step(string name, double r, double g, double b, SeriesStepKind kind, Chromaticity target,
            double relativeLuminance, double? saturation = null) => new()
        {
            Name = name,
            R = r,
            G = g,
            B = b,
            InputMax = Range.InputMax,
            Range = Range.Range,
            Kind = kind,
            Saturation = saturation,
            Target = target,
            RelativeLuminance = relativeLuminance,
        };
    }

    private readonly record struct SolvedColor(double R, double G, double B, Chromaticity Target, double RelativeLuminance,
        double NominalLuminance);

    private static List<Draft> BuildColors(BuildContext c)
    {
        var w = new ColorWork(c);
        var white = w.Gamuts.TargetWhite;
        var steps = new List<Draft>();
        const SeriesStepKind kind = SeriesStepKind.ColorChecker;

        if (c.Options.Colors is ColorSet.MbHueCircle or ColorSet.MbFocal or ColorSet.MbOsaUcs)
        {
            BuildMacLeodBoynton(w, steps, c.Options.Colors);
            return steps;
        }

        if (c.Options.Colors is ColorSet.ColorCheckerSg or ColorSet.ColorCheckerSgSkin)
        {
            BuildSg(w, steps, c.Options.Colors == ColorSet.ColorCheckerSgSkin);
            return steps;
        }

        if (c.Options.Colors is ColorSet.HdrContent or ColorSet.HdrContentExtended)
        {
            BuildHdrContent(w, steps, c.Options.Colors == ColorSet.HdrContentExtended);
            return steps;
        }

        if (w.Hcfr)
        {
            var top = SolveFixedRgb(w, 100, 100, 100);
            var bottom = SolveFixedRgb(w, 0, 0, 0);
            var whiteStep = w.Step("White", top.R, top.G, top.B, kind, top.Target, top.RelativeLuminance);
            whiteStep.IsWhite = true;
            var blackStep = w.Step("Black", bottom.R, bottom.G, bottom.B, kind, bottom.Target, bottom.RelativeLuminance);
            blackStep.IsBlack = true;
            steps.Add(whiteStep);
            steps.Add(blackStep);
            foreach (var patch in ColorCheckerPatches.HcfrGcdClassic)
            {
                var s = SolveFixedRgb(w, patch.R, patch.G, patch.B);
                steps.Add(w.Step(patch.Name, s.R, s.G, s.B, kind, s.Target, s.RelativeLuminance));
            }
        }
        else
        {
            var whiteStep = w.Step("White", w.Range.Max, w.Range.Max, w.Range.Max, kind, white, 1);
            whiteStep.IsWhite = true;
            var blackStep = w.Step("Black", w.Range.Min, w.Range.Min, w.Range.Min, kind, white, 0);
            blackStep.IsBlack = true;
            steps.Add(whiteStep);
            steps.Add(blackStep);
            foreach (var patch in ColorCheckerPatches.ClassicNeutrals)
            {
                // Neutrals are relative to display white in every mode.
                double code = w.EncodeLinear(patch.Level);
                double target = patch.Level;
                if (c.DvRelative && w.Range.Span > 0) target = Math.Max(0, w.DecodeLinear(w.CodeToSignal(code)));
                steps.Add(w.Step(patch.Name, code, code, code, kind, white, target));
            }
            foreach (var patch in ColorCheckerPatches.ClassicColors)
            {
                var s = SolveReferenceColor(w, patch.Chromaticity, patch.Luminance);
                steps.Add(w.Step(patch.Name, s.R, s.G, s.B, kind, s.Target, s.RelativeLuminance));
            }
        }

        if (c.Options.ColorPrimaries) AddGamutCorners(w, steps);
        return steps;
    }

    // The ColorChecker SG sets: full-code white and black anchors, then each reference that lies
    // inside the target gamut (tested in linear light after adapting to the target white), solved
    // like the Classic references.
    private static void BuildSg(ColorWork w, List<Draft> steps, bool skinOnly)
    {
        const SeriesStepKind kind = SeriesStepKind.ColorChecker;
        var white = w.Gamuts.TargetWhite;
        var wanted = skinOnly ? new HashSet<string>(ColorCheckerPatches.SgSkinNames) : null;
        foreach (var patch in ColorCheckerPatches.Sg)
        {
            if (wanted is not null && !wanted.Contains(patch.Name)) continue;
            if (patch.Name is "White" or "Black")
            {
                bool top = patch.Name == "White";
                double code = top ? w.Range.Max : w.Range.Min;
                var anchor = w.Step(patch.Name, code, code, code, kind, white, top ? 1 : 0);
                if (top) anchor.IsWhite = true;
                else anchor.IsBlack = true;
                steps.Add(anchor);
                continue;
            }
            var xyz = patch.ToD65Xyz();
            if (!SgFitsTargetGamut(w, xyz)) continue;
            double sum = xyz.X + xyz.Y + xyz.Z;
            if (!(sum > 0)) continue;
            var s = SolveReferenceColor(w, new Chromaticity(xyz.X / sum, xyz.Y / sum), xyz.Y);
            steps.Add(w.Step(patch.Name, s.R, s.G, s.B, kind, s.Target, s.RelativeLuminance));
        }
    }

    // White and black, the greys of the extended set, then each colour that lies inside the target
    // gamut, sent at its own luminance.
    private static void BuildHdrContent(ColorWork w, List<Draft> steps, bool extended)
    {
        const SeriesStepKind kind = SeriesStepKind.ColorChecker;
        const double reference = HdrContentPatches.ReferenceNits;
        var white = w.Gamuts.TargetWhite;
        var whiteStep = w.Step("White", w.Range.Max, w.Range.Max, w.Range.Max, kind, white, 1);
        whiteStep.IsWhite = true;
        var blackStep = w.Step("Black", w.Range.Min, w.Range.Min, w.Range.Min, kind, white, 0);
        blackStep.IsBlack = true;
        steps.Add(whiteStep);
        steps.Add(blackStep);
        if (extended)
            foreach (double nits in HdrContentPatches.Greys)
            {
                double code = w.EncodeLinear(nits / reference, reference);
                double relative = w.C.PqCoded && w.C.PqWhiteReference > 0 ? nits / w.C.PqWhiteReference : nits / reference;
                steps.Add(w.Step(FormattableString.Invariant($"Grey {nits} nits"), code, code, code, kind, white, relative));
            }
        foreach (var patch in extended ? HdrContentPatches.Colors.Concat(HdrContentPatches.Extra) : HdrContentPatches.Colors)
        {
            double y = patch.Luminance / reference;
            var xy = patch.Chromaticity;
            if (!SgFitsTargetGamut(w, new CieXyz(xy.X / xy.Y * y, y, (1 - xy.X - xy.Y) / xy.Y * y))) continue;
            var s = SolveReferenceColor(w, xy, y, reference);
            steps.Add(w.Step(patch.Name, s.R, s.G, s.B, kind, s.Target, s.RelativeLuminance));
        }
    }

    private static bool SgFitsTargetGamut(ColorWork w, CieXyz d65)
    {
        var adapted = ChromaticAdaptation.Adapt(d65, ColorCheckerPatches.ReferenceWhite, w.Gamuts.TargetWhite);
        var rgb = w.Gamuts.Target.XyzToRgb.Transform(adapted.X, adapted.Y, adapted.Z);
        const double epsilon = 1e-6;
        return new[] { rgb.A, rgb.B, rgb.C }.All(v => double.IsFinite(v) && v >= -epsilon && v <= 1 + epsilon);
    }

    // Turns a D65 reference colour into codes for the signal in use. The reference is adapted to
    // the target white, expressed in the gamut the signal is sent in, and scaled down when it would
    // exceed the range. The adapted chromaticity is the target the patch is scored against.
    private static SolvedColor SolveReferenceColor(ColorWork w, Chromaticity xy, double luminance,
        double referenceNits = ColorCheckerReferenceNits)
    {
        var c = w.C;
        double x = xy.X, y = xy.Y;
        double yn = Math.Max(0, luminance);
        var white = w.Gamuts.TargetWhite;
        if (y > 0)
        {
            var adapted = ChromaticAdaptation.Adapt(new CieXyz(x / y * yn, yn, (1 - x - y) / y * yn),
                ColorCheckerPatches.ReferenceWhite, white);
            double sum = adapted.X + adapted.Y + adapted.Z;
            x = sum > 0 ? adapted.X / sum : white.X;
            y = sum > 0 ? adapted.Y / sum : white.Y;
            yn = adapted.Y > 0 ? adapted.Y : 0;
        }
        return SolveEmitted(w, x, y, yn, referenceNits);
    }

    // Codes for a colour already expressed against the target white: chromaticity x, y and
    // relative luminance yn. It is expressed in the gamut the signal is sent in and scaled down
    // when it would exceed the range.
    private static SolvedColor SolveEmitted(ColorWork w, double x, double y, double yn,
        double referenceNits = ColorCheckerReferenceNits)
    {
        var c = w.C;
        var emit = CompressForDvRelative(w, new Chromaticity(x, y));
        double bigX = emit.Y > 0 ? emit.X / emit.Y * yn : 0;
        double bigZ = emit.Y > 0 ? (1 - emit.X - emit.Y) / emit.Y * yn : 0;
        var rgb = w.Gamuts.Solve.XyzToRgb.Transform(bigX, yn, bigZ);
        double rl = rgb.A, gl = rgb.B, bl = rgb.C;
        double peak = Math.Max(rl, Math.Max(gl, bl));
        double scale = 1;
        if (peak > 1 + 1e-6)
        {
            rl /= peak;
            gl /= peak;
            bl /= peak;
            scale = 1 / peak;
        }
        bool outside = Math.Min(rl, Math.Min(gl, bl)) < -1e-9;
        rl = Math.Max(0, rl);
        gl = Math.Max(0, gl);
        bl = Math.Max(0, bl);
        double scaled = yn * scale;
        if (outside && c.Mode == SignalMode.Sdr)
        {
            // An SDR reference outside the target gamut (ColorChecker Cyan in BT.709) is sent as the
            // nearest colour the gamut has, so that is its target.
            var shown = w.Gamuts.Solve.ToXyz(new LinearRgb(rl, gl, bl));
            if (shown.Y > 0)
            {
                var xy = shown.ToChromaticity();
                (x, y, scaled) = (xy.X, xy.Y, shown.Y);
            }
        }
        double target = scaled;
        double r, g, b;
        if (c.PqCoded)
        {
            // Chromatic patches are authored at a fixed diffuse white; the target is that
            // luminance as a fraction of display white.
            r = w.EncodeLinear(rl, referenceNits);
            g = w.EncodeLinear(gl, referenceNits);
            b = w.EncodeLinear(bl, referenceNits);
            double displayWhite = c.PqWhiteReference;
            target = displayWhite > 0 ? scaled * referenceNits / displayWhite : 0;
        }
        else
        {
            r = w.EncodeLinear(rl);
            g = w.EncodeLinear(gl);
            b = w.EncodeLinear(bl);
            if (c.Mode == SignalMode.DolbyVision && w.Range.Span > 0)
            {
                // The target is the luminance of the quantised codes in the target gamut.
                var m = w.Gamuts.Target.RgbToXyz;
                target = Math.Max(0, m.M10 * w.DecodeLinear(w.CodeToSignal(r)) + m.M11 * w.DecodeLinear(w.CodeToSignal(g))
                    + m.M12 * w.DecodeLinear(w.CodeToSignal(b)));
            }
        }
        return new SolvedColor(r, g, b, new Chromaticity(x, y), target, yn);
    }

    // Dolby Vision with relative mapping: pulls a chromaticity towards white along its hue line.
    // With f the distance from white as a fraction of the distance to the gamut edge, the new
    // fraction is f - 0.8 f^2 (1 - f). Other modes return the chromaticity unchanged.
    private static Chromaticity CompressForDvRelative(ColorWork w, Chromaticity source)
    {
        if (!w.C.DvRelative) return source;
        var white = w.Gamuts.SolveWhite;
        double dx = source.X - white.X, dy = source.Y - white.Y;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9) return source;
        var m = w.Gamuts.Solve.RgbToXyz;
        Chromaticity Corner(double mx, double my, double mz)
        {
            double sum = mx + my + mz;
            return sum > 0 ? new Chromaticity(mx / sum, my / sum) : white;
        }
        Chromaticity[] corners = [Corner(m.M00, m.M10, m.M20), Corner(m.M01, m.M11, m.M21), Corner(m.M02, m.M12, m.M22)];
        double? best = null;
        for (int i = 0; i < 3; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % 3];
            double ex = b.X - a.X, ey = b.Y - a.Y;
            double qx = a.X - white.X, qy = a.Y - white.Y;
            double den = dx * ey - dy * ex;
            if (Math.Abs(den) < 1e-9) continue;
            double t = (qx * ey - qy * ex) / den;
            double u = (qx * dy - qy * dx) / den;
            if (!(t > 0 && u >= -1e-9 && u <= 1 + 1e-9)) continue;
            if (best is null || t < best) best = t;
        }
        if (best is not { } edge || !(edge > 0)) return source;
        double f = Clamp01(1 / edge);
        if (!(f > 1e-9)) return white;
        double ratio = (f - 0.8 * f * f * (1 - f)) / f;
        return new Chromaticity(white.X + dx * ratio, white.Y + dy * ratio);
    }

    // A patch given as fixed legal-range video levels (percent). SDR sends the levels as they are
    // and takes the target from the BT.709 colour they stand for. HDR10 and HLG convert that colour
    // (decoded with a 2.22 power) into the BT.2020 container and quantise it to 219 steps.
    private static SolvedColor SolveFixedRgb(ColorWork w, double rPercent, double gPercent, double bPercent)
    {
        var c = w.C;
        var white = w.Gamuts.TargetWhite;
        double[] source = [Clamp01(rPercent / 100), Clamp01(gPercent / 100), Clamp01(bPercent / 100)];
        if (c.Mode is SignalMode.Hdr10 or SignalMode.Hlg)
        {
            bool pq = c.Mode == SignalMode.Hdr10;
            var xyz = RgbColorSpace.Bt709.RgbToXyz.Transform(Math.Pow(source[0], 2.22), Math.Pow(source[1], 2.22),
                Math.Pow(source[2], 2.22));
            double scale = pq ? HcfrPqReferenceNits / 10000 : 1;
            var container = w.Gamuts.Solve.XyzToRgb.Transform(xyz.A, xyz.B, xyz.C);
            double[] linear = [Clamp01(container.A * scale), Clamp01(container.B * scale), Clamp01(container.C * scale)];
            var codes = new double[3];
            var decoded = new double[3];
            for (int i = 0; i < 3; i++)
            {
                double encoded = pq ? TransferFunctions.PqEncode(linear[i] * 10000) : TransferFunctions.HlgOetf(linear[i]);
                double quantised = Round(encoded * 219) / 219;
                codes[i] = w.ToCode(quantised);
                decoded[i] = pq ? TransferFunctions.PqDecodeNormalized(quantised) : TransferFunctions.HlgInverseOetf(quantised);
            }
            var t = w.Gamuts.Solve.RgbToXyz.Transform(decoded[0], decoded[1], decoded[2]);
            double sum = t.A + t.B + t.C;
            var target = sum > 0 ? new Chromaticity(t.A / sum, t.B / sum) : white;
            double relative = t.B;
            if (pq) relative = c.PqWhiteReference > 0 ? t.B * 10000 / c.PqWhiteReference : 0;
            return new SolvedColor(codes[0], codes[1], codes[2], target, relative, xyz.B);
        }

        double[] fixedCodes = [w.ToCode(source[0]), w.ToCode(source[1]), w.ToCode(source[2])];
        var lin = new double[3];
        for (int i = 0; i < 3; i++)
        {
            lin[i] = c.Mode == SignalMode.Sdr
                ? c.SignalToLinear(source[i])
                : w.DecodeLinear(w.Range.Span > 0 ? (fixedCodes[i] - w.Range.Min) / w.Range.Span : 0);
        }
        var v = RgbColorSpace.Bt709.RgbToXyz.Transform(lin[0], lin[1], lin[2]);
        double total = v.A + v.B + v.C;
        bool neutral = Math.Abs(source[0] - source[1]) < 1e-9 && Math.Abs(source[1] - source[2]) < 1e-9;
        if (neutral && (source[0] <= 1e-9 || source[0] >= 1 - 1e-9))
        {
            double level = source[0] >= 1 - 1e-9 ? 1 : 0;
            double code = level == 1 ? w.Range.Max : w.Range.Min;
            return new SolvedColor(code, code, code, white, level, level);
        }
        if (c.Mode == SignalMode.DolbyVision)
        {
            var target = total > 0 ? new Chromaticity(v.A / total, v.B / total) : white;
            return new SolvedColor(fixedCodes[0], fixedCodes[1], fixedCodes[2], target, v.B, v.B);
        }
        if (neutral) return new SolvedColor(fixedCodes[0], fixedCodes[1], fixedCodes[2], white, v.B, v.B);
        return SolveReferenceColor(w, new Chromaticity(v.A / total, v.B / total), v.B);
    }

    /// <summary>
    /// The target luminance of a stored HDR10 "100% Red" to "100% Yellow" reading whose record still holds that
    /// of the gamut corner. The patch is sent with its strongest container channel at the reference white,
    /// so it asks for more light than that. Null when the record needs no correction.
    /// </summary>
    public static double? SentCornerLuminance(SignalMode signal, Sessions.SessionReading r)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (signal != SignalMode.Hdr10 || r.HasAuthoredLuminance || r.Kind is not (SeriesStepKind.Primary or SeriesStepKind.Secondary)
            || !r.Name.StartsWith("100% ", StringComparison.Ordinal)
            || r.TargetLuminance is not > 0 || r.TargetX is not { } x || r.TargetY is not (> 0 and { } y)) return null;
        double unit = (r.InputMax + 1) / 256.0;
        double min = r.Range == SignalRange.Limited ? 16 * unit : 0, max = r.Range == SignalRange.Limited ? 235 * unit : r.InputMax;
        double sent = TransferFunctions.PqDecode(Clamp01((Math.Max(r.R, Math.Max(r.G, r.B)) - min) / (max - min)));
        double luminance = r.TargetLuminance.Value;
        var rgb = RgbColorSpace.Bt2020.FromXyz(new Chromaticity(x, y).ToXyz(luminance));
        double factor = sent / Math.Max(rgb.R, Math.Max(rgb.G, rgb.B));
        return double.IsFinite(factor) && factor > 1.03 ? luminance * factor : null;
    }

    // The six full primaries and secondaries of the target gamut, at the level of the series.
    private static void AddGamutCorners(ColorWork w, List<Draft> steps)
    {
        var c = w.C;
        var target = w.Gamuts.Target.RgbToXyz;
        var solve = w.Gamuts.Solve.XyzToRgb;
        bool pqClassic = c.PqCoded && !w.Hcfr;

        // Drive level of the corners: the code nearest the nominal level, read back as light.
        double percent = c.Mode == SignalMode.Hdr10 ? 100 : c.Mode == SignalMode.DolbyVision ? 50 : 75;
        double request = percent / 100;
        double levelCode = w.ToCode(c.DvRelative ? c.LinearToSignal(request) : request);
        double levelSignal = w.Range.Span > 0 ? (levelCode - w.Range.Min) / w.Range.Span : 0;
        double level = c.PqCoded ? TransferFunctions.PqDecodeNormalized(levelSignal) : c.SignalToLinear(levelSignal);
        if (w.Hcfr)
        {
            level = c.Mode switch
            {
                SignalMode.Hdr10 => HcfrPqReferenceNits / 10000,
                SignalMode.DolbyVision => 0.5,
                _ => 1,
            };
        }
        // In PQ modes the classic corners are sent at the same diffuse white as the other patches.
        double stimulusLevel = pqClassic ? ColorCheckerReferenceNits / 10000 : level;

        double Encode(double linear)
        {
            linear = Clamp01(linear);
            double signal;
            if (c.PqCoded) signal = TransferFunctions.PqEncode(linear * 10000);
            else if (c.Mode == SignalMode.DolbyVision) return w.ToCode(Math.Pow(linear, 1 / 2.2));
            else signal = c.LinearToSignal(linear);
            if (w.Hcfr) signal = Round(signal * 219) / 219;
            return w.ToCode(signal);
        }

        foreach (var corner in ColorCheckerPatches.GamutCorners)
        {
            var mix = target.Transform(corner.R, corner.G, corner.B);
            double sum = mix.A + mix.B + mix.C;
            double px = sum > 0 ? mix.A / sum : w.Gamuts.SolveWhite.X;
            double py = sum > 0 ? mix.B / sum : w.Gamuts.SolveWhite.Y;
            double r = w.Range.Min, g = w.Range.Min, b = w.Range.Min;
            if (py > 0)
            {
                var rgb = solve.Transform(px / py, 1, (1 - px - py) / py);
                double rl = rgb.A, gl = rgb.B, bl = rgb.C;
                double peak = Math.Max(rl, Math.Max(gl, bl));
                if (peak > 0)
                {
                    rl /= peak;
                    gl /= peak;
                    bl /= peak;
                }
                r = Encode(Math.Max(0, rl) * stimulusLevel);
                g = Encode(Math.Max(0, gl) * stimulusLevel);
                b = Encode(Math.Max(0, bl) * stimulusLevel);
            }
            var xy = sum > 0 ? new Chromaticity(mix.A / sum, mix.B / sum) : w.Gamuts.TargetWhite;
            double relative = level * mix.B;
            if (pqClassic)
                relative = c.PqWhiteReference > 0 ? ColorCheckerReferenceNits / c.PqWhiteReference * mix.B : 0;
            if (w.Hcfr && c.Mode == SignalMode.Hdr10)
                relative = c.PqWhiteReference > 0 ? HcfrPqReferenceNits / c.PqWhiteReference * mix.B : 0;
            steps.Add(w.Step("100% " + corner.Name, r, g, b,
                corner.IsPrimary ? SeriesStepKind.Primary : SeriesStepKind.Secondary, xy, Math.Max(0, relative), 100));
        }
    }
}
