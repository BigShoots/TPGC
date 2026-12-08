using System.Globalization;
using Tpgc.Core.Patterns;

namespace Tpgc.Generators.Manual;

/// <summary>
/// What the operator is asked to put on screen: a name for the patch, its code values as sent,
/// the same patch as 8-bit video levels (as test discs number them), the layout and the signal.
/// </summary>
public sealed record ManualPatch(
    PatchRequest Request,
    string Title,
    string Codes,
    string VideoLevels,
    string Layout,
    string Signal)
{
    /// <summary>The patch colour as 0..1 fractions of the signal range (black to white), for a swatch.</summary>
    public (double R, double G, double B) Fractions => ManualPatchText.Fractions(Request);
}

/// <summary>Asks the operator to show a patch from their own source and waits for them.</summary>
public interface IManualPatchPrompt
{
    /// <summary>
    /// Shows the request and completes with true once the operator says the patch is on screen,
    /// or false when they stop.
    /// </summary>
    Task<bool> AskAsync(ManualPatch patch, CancellationToken cancellationToken);
}

/// <summary>
/// The operator's own pattern source: a disc, a media player, a USB stick in the TV or a hardware
/// generator. TPGC cannot drive it, so each patch is described to the operator, who shows it and
/// confirms. A patch that is already on screen is not asked for again.
/// </summary>
public sealed class ManualPatternGenerator : IPatternGenerator
{
    public const string Id = "manual";

    /// <summary>The operator's source decides what it can show; nothing is hidden.</summary>
    public const GeneratorCapabilities AllCapabilities =
        GeneratorCapabilities.WindowSize | GeneratorCapabilities.ConstantApl | GeneratorCapabilities.Hdr10
        | GeneratorCapabilities.Hlg | GeneratorCapabilities.DolbyVision | GeneratorCapabilities.TenBit
        | GeneratorCapabilities.TwelveBit;

    private readonly IManualPatchPrompt _prompt;
    private PatchRequest? _onScreen;

    public ManualPatternGenerator(IManualPatchPrompt prompt)
    {
        _prompt = prompt ?? throw new ArgumentNullException(nameof(prompt));
    }

    public GeneratorInfo Info { get; } = new(Id, "Your own source", AllCapabilities);

    public bool IsConnected { get; private set; }

    public Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        IsConnected = false;
        _onScreen = null;
        return Task.CompletedTask;
    }

    public async Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (!IsConnected) throw new PatternGeneratorException("Start your own source in the Pattern Generator window first.");
        cancellationToken.ThrowIfCancellationRequested();
        if (_onScreen is { } shown && ManualPatchText.SameScreen(shown, patch)) return;
        _onScreen = null;
        if (!await _prompt.AskAsync(ManualPatchText.Describe(patch), cancellationToken))
            throw new OperationCanceledException("Stopped at the patch request.");
        _onScreen = patch;
    }

    /// <summary>Nothing to send; the next patch is asked for even if it matches the last one.</summary>
    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        _onScreen = null;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        IsConnected = false;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Turns a <see cref="PatchRequest"/> into the words and numbers the operator needs.</summary>
public static class ManualPatchText
{
    public static ManualPatch Describe(PatchRequest patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var (lo, hi) = Levels(patch);
        var bits = BitsOf(patch.InputMax);
        var range = patch.Range == SignalRange.Limited
            ? $"video range {Code(lo)}–{Code(hi)}"
            : $"full range 0–{Code(patch.InputMax)}";
        var codes = $"R {Code(patch.R)}  G {Code(patch.G)}  B {Code(patch.B)}  ({bits}, {range})";
        var (fr, fg, fb) = Fractions(patch);
        var video = bits == "8-bit" && patch.Range == SignalRange.Limited
            ? ""
            : $"8-bit video levels: {VideoLevel(fr)}, {VideoLevel(fg)}, {VideoLevel(fb)}";
        return new ManualPatch(patch, Title(patch, fr, fg, fb), codes, video, Layout(patch), SignalText(patch));
    }

    /// <summary>True when showing <paramref name="next"/> needs nothing changed on screen.</summary>
    public static bool SameScreen(PatchRequest shown, PatchRequest next) =>
        shown.R == next.R && shown.G == next.G && shown.B == next.B
        && shown.InputMax == next.InputMax && shown.Range == next.Range && shown.Signal == next.Signal
        && Layout(shown) == Layout(next);

    public static (double R, double G, double B) Fractions(PatchRequest patch)
    {
        var (lo, hi) = Levels(patch);
        double F(double code) => double.IsNaN(code) ? 0 : Math.Clamp((code - lo) / (hi - lo), 0, 1);
        return (F(patch.R), F(patch.G), F(patch.B));
    }

    private static string Title(PatchRequest patch, double r, double g, double b)
    {
        string name;
        if (Near(r, g) && Near(g, b))
        {
            name = r <= 0.0005 ? "Black" : r >= 0.9995 ? "White" : $"Grey {Percent(r)}";
        }
        else
        {
            // A primary or secondary: every lit channel at one level, the others at black.
            var lit = new[] { r, g, b }.Where(v => v > 0.0005).ToArray();
            var mask = (r > 0.0005 ? 1 : 0) | (g > 0.0005 ? 2 : 0) | (b > 0.0005 ? 4 : 0);
            var hue = mask switch
            {
                1 => "Red", 2 => "Green", 4 => "Blue", 3 => "Yellow", 5 => "Magenta", 6 => "Cyan", _ => null,
            };
            name = hue is not null && lit.All(v => Near(v, lit[0]))
                ? $"{hue} {Percent(lit[0])}"
                : $"Colour R {Percent(r)} G {Percent(g)} B {Percent(b)}";
        }
        return string.IsNullOrWhiteSpace(patch.Name) || patch.Name.Trim() == name ? name : $"{name} ({patch.Name.Trim()})";
    }

    private static string Layout(PatchRequest patch)
    {
        if (PatchBackground.Visible(patch) is { } bg)
        {
            var (br, bgr, bb) = Fractions(patch with { R = bg.R, G = bg.G, B = bg.B });
            var surround = Near(br, bgr) && Near(bgr, bb) ? $"a {Percent(br)} grey background" : $"a background of R {Code(bg.R)} G {Code(bg.G)} B {Code(bg.B)}";
            return $"{PatchBackground.SurroundWindowPercent}% window on {surround}";
        }
        if (patch.AplPercent is { } apl) return $"{PatchBackground.SurroundWindowPercent}% window at {apl}% average picture level";
        var window = Math.Clamp(patch.WindowPercent, 1, 100);
        return window >= 100 ? "Full field" : $"{window}% window on black";
    }

    private static string SignalText(PatchRequest patch) => patch.Signal switch
    {
        SignalMode.Hdr10 => "HDR10 (PQ)",
        SignalMode.Hlg => "HLG",
        SignalMode.DolbyVision => "Dolby Vision",
        _ => "SDR",
    };

    private static (double Lo, double Hi) Levels(PatchRequest patch)
    {
        double max = patch.InputMax > 0 ? patch.InputMax : 255;
        return patch.Range == SignalRange.Limited
            ? (16 * (max + 1) / 256.0, 235 * (max + 1) / 256.0)
            : (0, max);
    }

    private static string BitsOf(int inputMax) => inputMax switch
    {
        1023 => "10-bit",
        4095 => "12-bit",
        255 => "8-bit",
        _ => $"0–{inputMax}",
    };

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.0005;

    private static string Percent(double fraction)
    {
        var p = fraction * 100;
        return (Math.Abs(p - Math.Round(p)) < 0.05 ? Math.Round(p).ToString(CultureInfo.InvariantCulture) : p.ToString("0.#", CultureInfo.InvariantCulture)) + "%";
    }

    private static string Code(double code) =>
        Math.Abs(code - Math.Round(code)) < 0.005
            ? Math.Round(code).ToString(CultureInfo.InvariantCulture)
            : code.ToString("0.##", CultureInfo.InvariantCulture);

    private static string VideoLevel(double fraction) => Math.Round(16 + fraction * 219).ToString(CultureInfo.InvariantCulture);
}
