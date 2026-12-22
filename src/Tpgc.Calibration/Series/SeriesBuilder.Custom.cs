using Tpgc.Core.Color;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Series;

public static partial class SeriesBuilder
{
    // Dolby Vision uses 12-bit source codes regardless of the carrier depth. Use an explicit
    // target as authored, with code-derived chromaticity and luminance for fields left blank.
    private static List<Draft> BuildCustom(BuildContext c, out string title, out string type)
    {
        var series = c.Options.Custom ?? throw new ArgumentException("No custom series is chosen.");
        if (series.Patches.Count == 0) throw new ArgumentException($"The custom series \"{series.Name}\" has no patches.");
        int scale = c.Mode == SignalMode.DolbyVision ? 16 : c.Options.BitDepth >= 10 ? 4 : 1;
        int inputMax = 256 * scale - 1;
        var tag = CustomSeriesKeys.Range(series.Range);
        bool limited = tag.Length > 0 ? tag == "limited" : c.Options.Range == SignalRange.Limited;
        var range = limited ? SignalRange.Limited : SignalRange.Full;
        double min = limited ? 16 * scale : 0;
        double span = limited ? 219 * scale : inputMax;
        bool grey = series.Category == CustomSeriesCategory.Greyscale;

        // Signal percentage of a code on the greyscale scale, to 0.1 %. Limited range keeps the
        // headroom above legal white (up to 110 %).
        double Percent(double code)
        {
            double fraction = Math.Max(0, Math.Min(limited ? 1.1 : 1, (code - min) / span));
            return Round(fraction * 1000) / 10;
        }

        var drafts = new List<Draft>(series.Patches.Count + 1);
        var gamuts = grey ? null : new GamutSetup(c);
        bool seenWhite = false, seenBlack = false;
        foreach (var patch in series.Patches)
        {
            (int r, int g, int b) = scale switch
            {
                16 => (patch.R12 ?? CustomSeriesCodes.To12(patch.R10), patch.G12 ?? CustomSeriesCodes.To12(patch.G10), patch.B12 ?? CustomSeriesCodes.To12(patch.B10)),
                4 => (patch.R10, patch.G10, patch.B10),
                _ => (patch.R8, patch.G8, patch.B8),
            };
            bool neutral = r == g && g == b;
            bool white = neutral && r >= min + span && !seenWhite;
            bool black = neutral && r <= min && !seenBlack;
            seenWhite |= white;
            seenBlack |= black;
            if (grey)
            {
                double level = Percent(g);
                drafts.Add(new Draft
                {
                    Name = patch.Name,
                    R = r,
                    G = g,
                    B = b,
                    InputMax = inputMax,
                    Range = range,
                    Kind = SeriesStepKind.Greyscale,
                    Stimulus = level,
                    Nominal = level,
                    IsWhite = white,
                    IsBlack = black,
                    Target = patch.TargetX is { } x && patch.TargetY is { } y ? new Chromaticity(x, y) : null,
                    AuthoredLuminance = patch.TargetNits,
                    HasAuthoredChromaticity = patch.TargetX.HasValue && patch.TargetY.HasValue,
                    RelativeLuminance = c.Mode == SignalMode.Sdr ? c.SignalToLinear(Clamp01(level / 100)) : null,
                });
                continue;
            }
            var (target, relative) = CustomColorTarget(c, gamuts!, patch, [r, g, b], min, span, neutral);
            drafts.Add(new Draft
            {
                Name = patch.Name,
                R = r,
                G = g,
                B = b,
                InputMax = inputMax,
                Range = range,
                Kind = SeriesStepKind.ColorChecker,
                Target = target,
                AuthoredLuminance = patch.TargetNits,
                HasAuthoredChromaticity = patch.TargetX.HasValue && patch.TargetY.HasValue,
                RelativeLuminance = relative,
                IsWhite = white,
                IsBlack = black,
            });
        }
        if (!grey && !seenWhite)
        {
            // Dolby Vision uses the tunnel's legal white for a generated reference,
            // even when the imported patch list spans the full code domain.
            double whiteCode = c.Mode == SignalMode.DolbyVision ? (c.DvRelative && c.Options.DvFullRange ? inputMax : 235 * scale) : min + span;
            drafts.Insert(0, new Draft
            {
                Name = "White Ref",
                R = whiteCode,
                G = whiteCode,
                B = whiteCode,
                InputMax = inputMax,
                Range = c.Mode == SignalMode.DolbyVision ? (c.DvRelative && c.Options.DvFullRange ? SignalRange.Full : SignalRange.Limited) : range,
                Kind = SeriesStepKind.Reference,
                Stimulus = 100,
                Target = gamuts!.TargetWhite,
                RelativeLuminance = 1,
                IsWhite = true,
            });
        }
        title = series.Name;
        type = grey ? "greyscale" : "colors";
        return drafts;
    }

    // Target chromaticity and luminance (relative to display white) of a colour patch.
    private static (Chromaticity Target, double Relative) CustomColorTarget(BuildContext c, GamutSetup gamuts,
        CustomSeriesPatch patch, double[] codes, double min, double span, bool neutral)
    {
        double[] signal = [Signal(codes[0]), Signal(codes[1]), Signal(codes[2])];
        double Signal(double code) => span > 0 ? Clamp01((code - min) / span) : 0;

        // HDR signals travel in the BT.2020 container; SDR codes are read in the target gamut.
        var space = c.Mode == SignalMode.Sdr ? gamuts.Target : c.PqCoded || c.Mode == SignalMode.Hlg ? gamuts.Solve : RgbColorSpace.Bt2020;
        double referenceWhite = c.PqWhiteReference;
        CieXyz chroma, light;
        double relative;
        if (c.PqCoded)
        {
            // Chromaticity keeps the encoded ratios; luminance is bounded by the signal peak.
            double[] nits = [TransferFunctions.PqDecode(signal[0]), TransferFunctions.PqDecode(signal[1]), TransferFunctions.PqDecode(signal[2])];
            chroma = space.ToXyz(new LinearRgb(nits[0], nits[1], nits[2]));
            light = space.ToXyz(new LinearRgb(Math.Min(nits[0], c.MaxLuminance), Math.Min(nits[1], c.MaxLuminance), Math.Min(nits[2], c.MaxLuminance)));
            relative = referenceWhite > 0 ? light.Y / referenceWhite : 0;
        }
        else if (c.Mode == SignalMode.Hlg)
        {
            // HLG applies the system gamma to the luminance of the whole triplet.
            var display = TransferFunctions.HlgDisplayRgbRelative(new LinearRgb(signal[0], signal[1], signal[2]), c.MaxLuminance, 0);
            chroma = light = space.ToXyz(display);
            relative = light.Y;
        }
        else
        {
            double Linear(double s) => c.DvRelative ? (s > 0 ? Math.Pow(s, 2.2) : 0) : c.SignalToLinear(s);
            chroma = light = space.ToXyz(new LinearRgb(Linear(signal[0]), Linear(signal[1]), Linear(signal[2])));
            relative = light.Y;
        }
        if (c.Mode != SignalMode.Sdr && patch.TargetNits is { } targetNits && referenceWhite > 0)
            relative = targetNits / referenceWhite;

        Chromaticity target;
        if (patch.TargetX is { } x && patch.TargetY is { } y) target = new Chromaticity(x, y);
        else if (neutral) target = gamuts.TargetWhite;
        else
        {
            double sum = chroma.X + chroma.Y + chroma.Z;
            target = sum > 0 && double.IsFinite(sum)
                ? new Chromaticity(Round(chroma.X / sum * 10000) / 10000, Round(chroma.Y / sum * 10000) / 10000)
                : gamuts.TargetWhite;
        }
        return (target, Math.Max(0, relative));
    }
}
