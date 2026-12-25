using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;
using Tpgc.Lg.Patterns;

namespace Tpgc.App.Services;

/// <summary>
/// The code range and depth measured series are built in, so that every page sends the same codes for
/// the same grey: what a PGenerator's output uses, 10-bit video levels for the TV's own generator and
/// for HDR, and 8-bit full range for a computer's SDR output.
/// </summary>
internal static class PatchFormat
{
    /// <summary>The PGenerator's applied output when it carries this signal (not Dolby Vision).</summary>
    public static PGeneratorConfig? Output(IPatternGenerator? generator, SignalMode signal) =>
        signal != SignalMode.DolbyVision && generator is PGeneratorRemoteGenerator { CurrentConfig: { } config } && config.Signal == signal ? config : null;

    public static (SignalRange Range, int BitDepth) For(IPatternGenerator? generator, SignalMode signal) =>
        For(Output(generator, signal) is { } output ? (output.Range, output.BitDepth) : null, generator is LgTvPatternGenerator, signal);

    /// <param name="output">Range and depth of a PGenerator's output, or null without one; 12 bits are sent as 10-bit codes.</param>
    /// <param name="drawnByTv">The TV's own generator draws the patches.</param>
    internal static (SignalRange Range, int BitDepth) For((SignalRange? Range, int? BitDepth)? output, bool drawnByTv, SignalMode signal)
    {
        bool video = signal != SignalMode.Sdr || drawnByTv;
        return (output?.Range ?? (video ? SignalRange.Limited : SignalRange.Full), output?.BitDepth switch
        {
            8 => 8,
            10 or 12 => 10,
            _ => video ? 10 : 8,
        });
    }
}
