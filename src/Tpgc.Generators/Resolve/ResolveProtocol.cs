using System.Globalization;
using System.Xml.Linq;
using Tpgc.Core.Patterns;

namespace Tpgc.Generators.Resolve;

/// <summary>A patch as the calibration software described it: colours in its code range, geometry as screen fractions.</summary>
public sealed record ResolvePattern(
    int Red, int Green, int Blue,
    int BackgroundRed, int BackgroundGreen, int BackgroundBlue,
    int Bits,
    double X, double Y, double Width, double Height)
{
    public int InputMax => (1 << Math.Clamp(Bits, 1, 16)) - 1;

    /// <summary>Patch area as a percentage of the screen, 1 to 100.</summary>
    public int AreaPercent => (int)Math.Clamp(Math.Round(Math.Clamp(Width, 0, 1) * Math.Clamp(Height, 0, 1) * 100), 1, 100);

    public bool IsFullField => Width >= 0.99 && Height >= 0.99;
}

/// <summary>
/// The Resolve calibration XML protocol, as spoken by HCFR, DisplayCAL and other software that listens for a
/// pattern generator on TCP port 20002: each message is a 4-byte big-endian length and an XML document.
/// </summary>
public static class ResolveProtocol
{
    public const int DefaultPort = 20002;
    public const int MaxMessageLength = 65536;

    /// <summary>The patch sizes offered as an override, in percent of the screen area.</summary>
    public static readonly int[] PatchSizes = [2, 5, 10, 18, 25, 50, 75, 100];

    /// <summary>
    /// Reads a calibration message. Understands the standard <c>&lt;color/&gt;&lt;background/&gt;&lt;geometry/&gt;</c>
    /// form and the <c>&lt;shapes&gt;&lt;rectangle&gt;</c> form (first rectangle background, second the patch).
    /// Returns null when the document holds no colour.
    /// </summary>
    public static ResolvePattern? Parse(string xml)
    {
        XElement root;
        try
        {
            root = XElement.Parse(xml);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
        var color = root.Element("color");
        var background = root.Element("background");
        var geometry = root.Element("geometry");
        if (color is null && root.Element("shapes") is { } shapes)
        {
            var rects = shapes.Elements("rectangle").ToList();
            if (rects.Count == 0) return null;
            var fg = rects.Count >= 2 ? rects[1] : rects[0];
            color = fg.Element("colex") ?? fg.Element("color");
            geometry = fg.Element("geometry");
            background = rects.Count >= 2 ? rects[0].Element("color") ?? rects[0].Element("colex") : null;
        }
        if (color is null) return null;
        int bits = Int(color, "bits", 8);
        if (bits <= 0) bits = 8;
        return new ResolvePattern(
            Int(color, "red"), Int(color, "green"), Int(color, "blue"),
            Int(background, "red"), Int(background, "green"), Int(background, "blue"),
            bits,
            Num(geometry, "x", 0), Num(geometry, "y", 0), Num(geometry, "cx", 1), Num(geometry, "cy", 1));
    }

    /// <summary>
    /// The patch to show. <paramref name="patchSizeOverride"/> (percent of the screen area) replaces the size the
    /// software asked for; null follows the software. Codes are sent unchanged (full range of the stated bit depth),
    /// so the software's own video-level setting decides black and white. The sent background goes with the patch
    /// (an all-zero background is black, the generator's default surround); each generator draws it as closely as it can.
    /// </summary>
    public static PatchRequest ToPatch(ResolvePattern pattern, int? patchSizeOverride, SignalMode signal = SignalMode.Sdr)
    {
        int max = pattern.InputMax;
        int window = patchSizeOverride is { } size ? Math.Clamp(size, 1, 100) : pattern.IsFullField ? 100 : pattern.AreaPercent;
        var (bgR, bgG, bgB) = (Math.Clamp(pattern.BackgroundRed, 0, max), Math.Clamp(pattern.BackgroundGreen, 0, max), Math.Clamp(pattern.BackgroundBlue, 0, max));
        return new PatchRequest
        {
            Background = bgR == 0 && bgG == 0 && bgB == 0 ? null : new PatchColor(bgR, bgG, bgB),
            R = Math.Clamp(pattern.Red, 0, max),
            G = Math.Clamp(pattern.Green, 0, max),
            B = Math.Clamp(pattern.Blue, 0, max),
            InputMax = max,
            WindowPercent = window,
            Signal = signal,
            Range = SignalRange.Full,
            Name = $"Resolve {pattern.Red},{pattern.Green},{pattern.Blue}",
        };
    }

    /// <summary>
    /// The signal mode a patch is drawn in: a PGenerator's current output mode when one is known, since
    /// Resolve (like the device's own Resolve service) never switches the output; otherwise HDR10 when
    /// <paramref name="hdrRequested"/>, else SDR, for generators whose HDR is set elsewhere.
    /// </summary>
    public static SignalMode PatchSignal(PGenerator.PGeneratorConfig? output, bool hdrRequested) =>
        output?.Signal ?? (hdrRequested ? SignalMode.Hdr10 : SignalMode.Sdr);

    /// <summary>
    /// The output bit depth a PGenerator should switch to so it carries the software's codes at the depth they
    /// were authored in, or null to leave the output alone: the depth already matches, the software states an
    /// unusual depth, or the output cannot change depth (YCbCr 4:2:2 and Dolby Vision fix it).
    /// </summary>
    public static int? OutputBitDepth(ResolvePattern pattern, PGenerator.PGeneratorConfig? output)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        if (output is null || output.BitDepth <= 0 || pattern.Bits is not (8 or 10 or 12)) return null;
        if (output.ColorFormat == PGenerator.PGeneratorColorFormat.YCbCr422 || output.Signal == SignalMode.DolbyVision) return null;
        return pattern.Bits == output.BitDepth ? null : pattern.Bits;
    }

    /// <summary>Frames an XML document for the wire (used by tests and tools that play the software's side).</summary>
    public static byte[] Frame(string xml)
    {
        var body = System.Text.Encoding.UTF8.GetBytes(xml);
        var frame = new byte[4 + body.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    /// <summary>A standard calibration message.</summary>
    public static string Message(int r, int g, int b, int bits = 8, double x = 0, double y = 0, double cx = 1, double cy = 1, int bgR = 0, int bgG = 0, int bgB = 0) =>
        string.Create(CultureInfo.InvariantCulture,
            $"<?xml version=\"1.0\" encoding=\"utf-8\"?><calibration><color red=\"{r}\" green=\"{g}\" blue=\"{b}\" bits=\"{bits}\"/><background red=\"{bgR}\" green=\"{bgG}\" blue=\"{bgB}\" bits=\"{bits}\"/><geometry x=\"{x}\" y=\"{y}\" cx=\"{cx}\" cy=\"{cy}\"/></calibration>");

    private static int Int(XElement? element, string name, int fallback = 0)
    {
        var text = element?.Attribute(name)?.Value;
        if (text is null) return fallback;
        return double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? (int)value
            : fallback;
    }

    private static double Num(XElement? element, string name, double fallback)
    {
        var text = element?.Attribute(name)?.Value;
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        return double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }
}
