using Tpgc.Core.Color;

namespace Tpgc.Core.Patterns;

/// <summary>The built-in diagnostic test images, as on the Patterns page of PGenerator+.</summary>
public enum DiagnosticPattern
{
    BlackClipping,
    WhiteClipping,
    ColorBars,
    GrayRamp,
    Overscan,
}

/// <summary>An 8-bit RGB raster, row by row from the top left.</summary>
public sealed class PatternImage
{
    public PatternImage(int width, int height)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width), "The image needs at least one pixel.");
        Width = width;
        Height = height;
        Rgb = new byte[width * height * 3];
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Rgb { get; }

    public (byte R, byte G, byte B) this[int x, int y]
    {
        get
        {
            var i = (y * Width + x) * 3;
            return (Rgb[i], Rgb[i + 1], Rgb[i + 2]);
        }
    }

    /// <summary>Fills the rectangle from (x1, y1) to (x2, y2), both corners included.</summary>
    public void Rect(int x1, int y1, int x2, int y2, int r, int g, int b)
    {
        x1 = Math.Clamp(x1, 0, Width - 1); x2 = Math.Clamp(x2, 0, Width - 1);
        y1 = Math.Clamp(y1, 0, Height - 1); y2 = Math.Clamp(y2, 0, Height - 1);
        if (x2 < x1 || y2 < y1) return;
        byte br = (byte)Math.Clamp(r, 0, 255), bg = (byte)Math.Clamp(g, 0, 255), bb = (byte)Math.Clamp(b, 0, 255);
        for (var y = y1; y <= y2; y++)
        {
            var i = (y * Width + x1) * 3;
            for (var x = x1; x <= x2; x++, i += 3)
            {
                Rgb[i] = br; Rgb[i + 1] = bg; Rgb[i + 2] = bb;
            }
        }
    }

    /// <summary>Draws the outline of a rectangle <paramref name="thickness"/> pixels wide.</summary>
    public void Box(int x1, int y1, int x2, int y2, int thickness, int r, int g, int b)
    {
        var t = Math.Max(1, thickness);
        Rect(x1, y1, x2, y1 + t - 1, r, g, b);
        Rect(x1, y2 - t + 1, x2, y2, r, g, b);
        Rect(x1, y1, x1 + t - 1, y2, r, g, b);
        Rect(x2 - t + 1, y1, x2, y2, r, g, b);
    }

    // 3 by 5 pixel digits; each row is three bits, left to right.
    private static readonly int[][] Digits =
    [
        [7, 5, 5, 5, 7], [2, 6, 2, 2, 7], [7, 1, 7, 4, 7], [7, 1, 7, 1, 7], [5, 5, 7, 1, 1],
        [7, 4, 7, 1, 7], [7, 4, 7, 5, 7], [7, 1, 1, 1, 1], [7, 5, 7, 5, 7], [7, 5, 7, 1, 7],
    ];

    /// <summary>Width of a label in pixels: three columns per digit and one between digits, times the scale.</summary>
    public static int TextWidth(string text, int scale) =>
        text.Length == 0 ? 0 : text.Length * 3 * Math.Max(1, scale) + (text.Length - 1) * Math.Max(1, scale);

    /// <summary>Writes digits centred between x1 and x2 with the top at y. Other characters leave a gap.</summary>
    public void TextCentered(string text, int x1, int x2, int y, int scale, int r, int g, int b)
    {
        scale = Math.Max(1, scale);
        var x = Math.Max(x1, x1 + (x2 - x1 + 1 - TextWidth(text, scale)) / 2);
        foreach (var c in text)
        {
            if (c is >= '0' and <= '9')
            {
                var glyph = Digits[c - '0'];
                for (var row = 0; row < 5; row++)
                {
                    for (var col = 0; col < 3; col++)
                    {
                        if ((glyph[row] & (4 >> col)) != 0)
                            Rect(x + col * scale, y + row * scale, x + (col + 1) * scale - 1, y + (row + 1) * scale - 1, r, g, b);
                    }
                }
            }
            x += 4 * scale;
        }
    }
}

/// <summary>One flat box of a pattern in fractions of the screen, with full-range 8-bit codes.</summary>
public readonly record struct PatternBox(double X, double Y, double Width, double Height, int R, int G, int B);

/// <summary>
/// Draws the diagnostic test images: black clipping, white clipping, colour bars, grey ramp
/// and overscan. The layouts and levels follow the PGenerator+ device, so a pattern looks
/// the same whichever generator shows it.
/// </summary>
public static class DiagnosticPatterns
{
    public static IReadOnlyList<DiagnosticPattern> All { get; } = Enum.GetValues<DiagnosticPattern>();

    /// <summary>Name of the pattern on a PGenerator.</summary>
    public static string Name(DiagnosticPattern pattern) => pattern switch
    {
        DiagnosticPattern.BlackClipping => "black_clipping",
        DiagnosticPattern.WhiteClipping => "white_clipping",
        DiagnosticPattern.ColorBars => "color_bars",
        DiagnosticPattern.GrayRamp => "gray_ramp",
        _ => "overscan",
    };

    public static string Title(DiagnosticPattern pattern) => pattern switch
    {
        DiagnosticPattern.BlackClipping => "Black Clipping",
        DiagnosticPattern.WhiteClipping => "White Clipping",
        DiagnosticPattern.ColorBars => "Color Bars",
        DiagnosticPattern.GrayRamp => "Gray Ramp",
        _ => "Overscan",
    };

    /// <summary>The picture control the pattern sets.</summary>
    public static string Group(DiagnosticPattern pattern) => pattern switch
    {
        DiagnosticPattern.BlackClipping => "Brightness",
        DiagnosticPattern.WhiteClipping => "Contrast",
        DiagnosticPattern.ColorBars => "Color",
        DiagnosticPattern.GrayRamp => "Gradation",
        _ => "Picture size",
    };

    /// <summary>What to look for.</summary>
    public static string Description(DiagnosticPattern pattern, SignalMode mode = SignalMode.Sdr, SignalRange range = SignalRange.Full) => pattern switch
    {
        DiagnosticPattern.BlackClipping when mode == SignalMode.Hdr10 =>
            "Bars just above black, labelled with their 10-bit code. Every bar should be visible, the lowest only just. Raise Brightness until they all show, then lower it until the first bar is barely visible.",
        DiagnosticPattern.BlackClipping when range == SignalRange.Limited =>
            "Reference black is code 16. Adjust Brightness until the first bars above 16 are barely visible and the field stays black.",
        DiagnosticPattern.BlackClipping =>
            "The field is code 0. Adjust Brightness until the darkest bars are barely visible and the field stays black.",
        DiagnosticPattern.WhiteClipping when mode == SignalMode.Hdr10 =>
            "Bars on a peak-white field, labelled in cd/m². The brightest bar that can still be told from the field is where the display stops resolving highlights.",
        DiagnosticPattern.WhiteClipping when range == SignalRange.Limited =>
            "Reference white is code 235. Lower Contrast if the bars just below reference white blend into the field.",
        DiagnosticPattern.WhiteClipping =>
            "The field is code 255. Lower Contrast if the bars just below white blend into the field or change colour.",
        DiagnosticPattern.ColorBars =>
            "75% colour bars with a PLUGE strip below. Through a blue filter, or with the display's blue-only mode, the outer bars and the matching bands below them should look the same. Set Color and Tint until they match.",
        DiagnosticPattern.GrayRamp =>
            "A smooth ramp from black to white above eleven steps. The ramp should have no bands, colour tints or steps; the steps should all be neutral grey.",
        _ =>
            "Frames at the edge, at 2.5% and at 5% in from it, with corner marks and a centre cross. The outer white frame should be fully visible on every side when overscan is off and the picture is not scaled.",
    };

    /// <summary>Label size for a screen height, as the device scales its labels.</summary>
    public static int LabelScale(int height) => Math.Clamp(height / 270, 2, 7);

    /// <summary>8-bit code of an SDR level in the signal mode: kept for SDR, scaled to the PQ peak for HDR10.</summary>
    public static int LegacyByte(int value, SignalMode mode, double maxLuma)
    {
        value = Math.Clamp(value, 0, 255);
        if (mode != SignalMode.Hdr10) return value;
        return (int)(value * PeakByte(mode, maxLuma) / 255.0 + 0.5);
    }

    /// <summary>8-bit code of the peak: 255, or the PQ code of the mastering peak for HDR10.</summary>
    public static int PeakByte(SignalMode mode, double maxLuma) =>
        mode == SignalMode.Hdr10 ? (int)(TransferFunctions.PqEncode(maxLuma > 0 ? maxLuma : 1000) * 255 + 0.5) : 255;

    private static int PqByte(double nits) => (int)(TransferFunctions.PqEncode(nits) * 255 + 0.5);

    /// <summary>Draws a pattern at a resolution, in full-range 8-bit codes.</summary>
    /// <param name="maxLuma">HDR10 only: mastering peak in cd/m², which SDR levels are scaled to.</param>
    public static PatternImage Render(DiagnosticPattern pattern, int width, int height, SignalMode mode = SignalMode.Sdr, double maxLuma = 1000)
    {
        var image = new PatternImage(width, height);
        switch (pattern)
        {
            case DiagnosticPattern.BlackClipping when mode == SignalMode.Hdr10:
                BlackClippingPq(image);
                break;
            case DiagnosticPattern.BlackClipping:
                BlackClipping(image, mode, maxLuma);
                break;
            case DiagnosticPattern.WhiteClipping when mode == SignalMode.Hdr10:
                WhiteClippingPq(image);
                break;
            case DiagnosticPattern.WhiteClipping:
                WhiteClipping(image, mode, maxLuma);
                break;
            case DiagnosticPattern.ColorBars:
                ColorBars(image, mode, maxLuma);
                break;
            case DiagnosticPattern.GrayRamp:
                GrayRamp(image, mode, maxLuma);
                break;
            default:
                Overscan(image);
                break;
        }
        return image;
    }

    private static void Bars(PatternImage image, IReadOnlyList<int> levels, IReadOnlyList<string> labels, double panelTop, double panelHeight,
        double footerGap, double barInset, int labelGrey, int? panelGrey, int frameGrey, int? panelFrameGrey)
    {
        int w = image.Width, h = image.Height;
        var panelX = (int)(w * 0.06);
        var panelY = (int)(h * panelTop);
        var panelW = w - panelX * 2;
        var panelH = (int)(h * panelHeight);
        var footerY = panelY + panelH + (int)(h * footerGap);
        var footerH = (int)(h * 0.11);
        var frame = Math.Max(2, h / 360);
        var gap = Math.Max(2, panelW / (levels.Count * 10));
        var scale = LabelScale(h);
        var barY1 = panelY + (int)(panelH * barInset);
        var barY2 = panelY + panelH - (int)(panelH * barInset) - 1;
        if (panelGrey is { } bg) image.Rect(panelX, panelY, panelX + panelW - 1, panelY + panelH - 1, bg, bg, bg);
        if (panelFrameGrey is { } pf) image.Box(panelX, panelY, panelX + panelW - 1, panelY + panelH - 1, frame, pf, pf, pf);
        if (frameGrey >= 0)
        {
            image.Rect(panelX, footerY, panelX + panelW - 1, footerY + footerH - 1, 0, 0, 0);
            image.Box(panelX, footerY, panelX + panelW - 1, footerY + footerH - 1, frame, frameGrey, frameGrey, frameGrey);
        }
        for (var i = 0; i < levels.Count; i++)
        {
            var slotX1 = panelX + i * panelW / levels.Count;
            var slotX2 = i == levels.Count - 1 ? panelX + panelW - 1 : panelX + (i + 1) * panelW / levels.Count - 1;
            var x1 = slotX1 + gap;
            var x2 = slotX2 - gap;
            if (x1 > x2) { x1 = slotX1; x2 = slotX2; }
            var v = levels[i];
            image.Rect(x1, barY1, x2, barY2, v, v, v);
            image.TextCentered(labels[i], slotX1, slotX2, footerY + (footerH - 5 * scale) / 2, scale, labelGrey, labelGrey, labelGrey);
        }
    }

    private static readonly int[] BlackLevels = [2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 25];
    private static readonly int[] WhiteLevels = [232, 234, 236, 238, 240, 242, 244, 246, 248, 250, 252, 254, 255];

    private static void BlackClipping(PatternImage image, SignalMode mode, double maxLuma) =>
        Bars(image, BlackLevels.Select(v => LegacyByte(v, mode, maxLuma)).ToList(), BlackLevels.Select(v => v.ToString()).ToList(),
            0.18, 0.48, 0.05, 0.08, 220, null, 48, 56);

    private static void WhiteClipping(PatternImage image, SignalMode mode, double maxLuma) =>
        Bars(image, WhiteLevels.Select(v => LegacyByte(v, mode, maxLuma)).ToList(), WhiteLevels.Select(v => v.ToString()).ToList(),
            0.15, 0.52, 0.045, 0.10, 255, LegacyByte(255, mode, maxLuma), 48, 96);

    /// <summary>HDR10 black clipping levels: (8-bit full-range code, 10-bit limited wire code label).</summary>
    public static IReadOnlyList<(int Code, int WireCode)> BlackClippingPqLevels() =>
        new[] { 1, 2, 3, 4, 5, 6, 8, 10, 12, 14, 16, 20, 24 }
            .Select(step => (Code: (int)(step * 255 / 219.0 + 0.5), Step: step))
            .Select(l => (l.Code, (int)(64 + l.Code * 876 / 255.0 + 0.5)))
            .ToList();

    private static void BlackClippingPq(PatternImage image)
    {
        var levels = BlackClippingPqLevels();
        Bars(image, levels.Select(l => l.Code).ToList(), levels.Select(l => l.WireCode.ToString()).ToList(),
            0.18, 0.48, 0.05, 0.08, PqByte(20), null, -1, null);
    }

    /// <summary>HDR10 white clipping levels: (8-bit PQ code, cd/m² label); equal codes are merged.</summary>
    public static IReadOnlyList<(int Code, int Nits)> WhiteClippingPqLevels()
    {
        var nitsList = Enumerable.Range(2, 29).Select(i => i * 50)
            .Concat([1625, 1750, 1875, 2000, 2250, 2500, 2750, 3000, 3250, 3500, 3750, 4000, 4500, 5000, 5500, 6000, 7000, 8000, 9000]);
        var levels = new List<(int Code, int Nits)>();
        var last = -1;
        foreach (var nits in nitsList)
        {
            var code = PqByte(nits);
            if (code <= last)
            {
                // Two levels share a code: keep the rounder label.
                if (levels.Count > 0 && nits % 100 == 0 && levels[^1].Nits % 100 != 0) levels[^1] = (levels[^1].Code, nits);
                continue;
            }
            levels.Add((code, nits));
            last = code;
        }
        return levels;
    }

    private static void WhiteClippingPq(PatternImage image)
    {
        int w = image.Width, h = image.Height;
        var levels = WhiteClippingPqLevels();
        var peak = PqByte(10000);
        image.Rect(0, 0, w - 1, h - 1, peak, peak, peak);
        var scale = LabelScale(h);
        const int columns = 12;
        var rows = (levels.Count + columns - 1) / columns;
        var left = (int)(w * 0.05);
        var top = (int)(h * 0.06);
        var slotW = (w - 2 * left) / columns;
        var rowH = (h - 2 * top) / rows;
        var barW = (int)(slotW * 0.62);
        var barH = (int)(rowH * 0.62);
        for (var i = 0; i < levels.Count; i++)
        {
            var (v, nits) = levels[i];
            var slotX1 = left + i % columns * slotW;
            var x1 = slotX1 + (slotW - barW) / 2;
            var y1 = top + i / columns * rowH + (int)(rowH * 0.06);
            image.Rect(x1, y1, x1 + barW - 1, y1 + barH - 1, v, v, v);
            image.TextCentered(nits.ToString(), slotX1, slotX1 + slotW - 1, y1 + barH + (int)(rowH * 0.07), scale, 0, 0, 0);
        }
    }

    private static void ColorBars(PatternImage image, SignalMode mode, double maxLuma)
    {
        int w = image.Width, h = image.Height;
        var l = LegacyByte((int)(255 * 0.75), mode, maxLuma);
        int[][] top = [[l, l, l], [l, l, 0], [0, l, l], [0, l, 0], [l, 0, l], [l, 0, 0], [0, 0, l]];
        int[][] mid = [[0, 0, l], [0, 0, 0], [l, 0, l], [0, 0, 0], [0, l, l], [0, 0, 0], [l, l, l]];
        var topH = (int)(h * 0.67);
        var midH = (int)(h * 0.08);
        var bottomY = topH + midH;
        for (var i = 0; i < 7; i++)
        {
            var x1 = i * w / 7;
            var x2 = i == 6 ? w - 1 : (i + 1) * w / 7 - 1;
            image.Rect(x1, 0, x2, topH - 1, top[i][0], top[i][1], top[i][2]);
            image.Rect(x1, topH, x2, topH + midH - 1, mid[i][0], mid[i][1], mid[i][2]);
        }
        var plugeY1 = bottomY + (int)((h - bottomY) * 0.18);
        var plugeY2 = h - (int)((h - bottomY) * 0.18) - 1;
        var plugeX = (int)(w * 0.08);
        var plugeGap = Math.Max(2, (int)(w * 0.01));
        var plugeW = Math.Max(20, (int)(w * 0.08));
        int[] pluge = [0, 8, 16, 25];
        for (var i = 0; i < pluge.Length; i++)
        {
            var x1 = plugeX + i * (plugeW + plugeGap);
            var v = LegacyByte(pluge[i], mode, maxLuma);
            image.Rect(x1, plugeY1, x1 + plugeW - 1, plugeY2, v, v, v);
        }
        var white = PeakByte(mode, maxLuma);
        image.Rect((int)(w * 0.39), bottomY, (int)(w * 0.61) - 1, h - 1, white, white, white);
    }

    private static readonly int[,] Bayer =
    {
        { 0, 32, 8, 40, 2, 34, 10, 42 }, { 48, 16, 56, 24, 50, 18, 58, 26 }, { 12, 44, 4, 36, 14, 46, 6, 38 }, { 60, 28, 52, 20, 62, 30, 54, 22 },
        { 3, 35, 11, 43, 1, 33, 9, 41 }, { 51, 19, 59, 27, 49, 17, 57, 25 }, { 15, 47, 7, 39, 13, 45, 5, 37 }, { 63, 31, 55, 23, 61, 29, 53, 21 },
    };

    private static void GrayRamp(PatternImage image, SignalMode mode, double maxLuma)
    {
        int w = image.Width, h = image.Height;
        var peak = PeakByte(mode, maxLuma);
        var rampH = (int)(h * 0.68);
        // An 8 by 8 ordered dither mixes the two nearest codes, so the 8-bit ramp reads as a
        // continuous gradient; banding that remains is the display's own.
        for (var y = 0; y < rampH; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var v = Math.Min(peak, (int)(x * peak / (double)Math.Max(1, w - 1) + (Bayer[y % 8, x % 8] + 0.5) / 64));
                image.Rect(x, y, x, y, v, v, v);
            }
        }
        var stepY = rampH + (int)(h * 0.05);
        const int steps = 11;
        if (stepY >= h) return;
        for (var i = 0; i < steps; i++)
        {
            var x1 = i * w / steps;
            var x2 = i == steps - 1 ? w - 1 : (i + 1) * w / steps - 1;
            var v = (int)(i * peak / (double)(steps - 1) + 0.5);
            image.Rect(x1, stepY, x2, h - 1, v, v, v);
        }
    }

    private static void Overscan(PatternImage image)
    {
        int w = image.Width, h = image.Height;
        var bw = Math.Max(2, h / 360);
        int m25x = (int)(w * 0.025), m25y = (int)(h * 0.025), m5x = (int)(w * 0.05), m5y = (int)(h * 0.05);
        var minDim = Math.Min(w, h);
        var cross = (int)(minDim * 0.08);
        var bracket = Math.Max(20, (int)(minDim * 0.04));
        int cx = w / 2, cy = h / 2;
        image.Box(0, 0, w - 1, h - 1, bw, 255, 255, 255);
        image.Box(m25x, m25y, w - m25x - 1, h - m25y - 1, bw, 160, 160, 160);
        image.Box(m5x, m5y, w - m5x - 1, h - m5y - 1, bw, 96, 96, 96);
        image.Rect(cx - cross, cy - bw / 2, cx + cross - 1, cy + (bw - 1) / 2, 255, 255, 255);
        image.Rect(cx - bw / 2, cy - cross, cx + (bw - 1) / 2, cy + cross - 1, 255, 255, 255);
        foreach (var (x, y, dx, dy) in new[] { (m5x, m5y, 1, 1), (w - m5x - 1, m5y, -1, 1), (m5x, h - m5y - 1, 1, -1), (w - m5x - 1, h - m5y - 1, -1, -1) })
        {
            // Corner brackets at the 5% frame.
            image.Rect(Math.Min(x, x + dx * (bracket - 1)), Math.Min(y, y + dy * (bw - 1)), Math.Max(x, x + dx * (bracket - 1)), Math.Max(y, y + dy * (bw - 1)), 255, 255, 255);
            image.Rect(Math.Min(x, x + dx * (bw - 1)), Math.Min(y, y + dy * (bracket - 1)), Math.Max(x, x + dx * (bw - 1)), Math.Max(y, y + dy * (bracket - 1)), 255, 255, 255);
        }
    }

    /// <summary>
    /// A version of the pattern made of at most ten flat boxes, at least 100 by 56 pixels on a
    /// 3840 by 2160 panel, for generators that draw boxes only (the TV's own generator). The
    /// first box is the background. Null when the pattern needs finer detail than that (overscan).
    /// </summary>
    public static IReadOnlyList<PatternBox>? Boxes(DiagnosticPattern pattern, SignalMode mode = SignalMode.Sdr, double maxLuma = 1000)
    {
        var boxes = new List<PatternBox> { new(0, 0, 1, 1, 0, 0, 0) };
        void Row(IReadOnlyList<int> levels, double y, double height)
        {
            var slot = 0.88 / levels.Count;
            for (var i = 0; i < levels.Count; i++)
                boxes.Add(new PatternBox(0.06 + i * slot + slot * 0.1, y, slot * 0.8, height, levels[i], levels[i], levels[i]));
        }
        switch (pattern)
        {
            case DiagnosticPattern.BlackClipping when mode == SignalMode.Hdr10:
            {
                var levels = BlackClippingPqLevels();
                Row(new[] { 0, 1, 2, 3, 5, 7, 9, 11, 12 }.Select(i => levels[i].Code).ToList(), 0.25, 0.5);
                break;
            }
            case DiagnosticPattern.BlackClipping:
                Row(new[] { 4, 8, 12, 16, 17, 18, 20, 25, }.Select(v => LegacyByte(v, mode, maxLuma)).Prepend(LegacyByte(2, mode, maxLuma)).ToList(), 0.25, 0.5);
                break;
            case DiagnosticPattern.WhiteClipping when mode == SignalMode.Hdr10:
            {
                var peak = PqByte(10000);
                boxes[0] = new PatternBox(0, 0, 1, 1, peak, peak, peak);
                var levels = WhiteClippingPqLevels();
                Row(new[] { 500, 600, 700, 800, 1000, 1500, 2000, 4000, 10000 }
                    .Select(n => levels.Where(l => l.Nits <= n).Select(l => l.Code).DefaultIfEmpty(PqByte(n)).Max()).ToList(), 0.25, 0.5);
                break;
            }
            case DiagnosticPattern.WhiteClipping:
                boxes.Add(new PatternBox(0.06, 0.15, 0.88, 0.7, 255, 255, 255));
                Row(new[] { 232, 236, 240, 244, 248, 252, 254, 255 }.Select(v => LegacyByte(v, mode, maxLuma)).ToList(), 0.25, 0.5);
                break;
            case DiagnosticPattern.ColorBars:
            {
                var l = LegacyByte((int)(255 * 0.75), mode, maxLuma);
                int[][] top = [[l, l, l], [l, l, 0], [0, l, l], [0, l, 0], [l, 0, l], [l, 0, 0], [0, 0, l]];
                for (var i = 0; i < 7; i++) boxes.Add(new PatternBox(i / 7.0, 0, 1 / 7.0, 0.67, top[i][0], top[i][1], top[i][2]));
                var white = PeakByte(mode, maxLuma);
                boxes.Add(new PatternBox(0.39, 0.75, 0.22, 0.25, white, white, white));
                var pluge = LegacyByte(25, mode, maxLuma);
                boxes.Add(new PatternBox(0.08, 0.80, 0.08, 0.15, pluge, pluge, pluge));
                break;
            }
            case DiagnosticPattern.GrayRamp:
            {
                boxes.Clear();
                var peak = PeakByte(mode, maxLuma);
                for (var i = 0; i < 10; i++)
                {
                    var v = (int)(i * peak / 9.0 + 0.5);
                    boxes.Add(new PatternBox(i / 10.0, 0, 0.1, 1, v, v, v));
                }
                break;
            }
            default:
                return null;
        }
        return boxes;
    }
}
