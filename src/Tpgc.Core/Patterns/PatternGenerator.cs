namespace Tpgc.Core.Patterns;

/// <summary>The signal the display is expected to be in while a patch is shown.</summary>
public enum SignalMode
{
    Sdr,
    Hdr10,
    Hlg,
    DolbyVision,
}

/// <summary>Quantisation range of the code values in a <see cref="PatchRequest"/>.</summary>
public enum SignalRange
{
    Full,
    Limited,
}

/// <summary>
/// One patch to put on screen. Code values are in the range 0..<see cref="InputMax"/>
/// (255 for 8-bit, 1023 for 10-bit, 4095 for 12-bit) and are what the generator should
/// send, already encoded for the signal mode (gamma or PQ). Generators do not convert
/// between transfer functions.
/// </summary>
public sealed record PatchRequest
{
    public required double R { get; init; }
    public required double G { get; init; }
    public required double B { get; init; }
    public int InputMax { get; init; } = 255;

    /// <summary>Window area as a percentage of the screen, 1 to 100. 100 is full field.</summary>
    public int WindowPercent { get; init; } = 10;

    /// <summary>
    /// When set, the patch is a 10% window on a grey background chosen so the average
    /// picture level of the frame is this percentage (constant-APL pattern).
    /// </summary>
    public int? AplPercent { get; init; }

    public SignalMode Signal { get; init; } = SignalMode.Sdr;
    public SignalRange Range { get; init; } = SignalRange.Full;

    /// <summary>Keep the existing HDR presentation path for this patch when the generator supports it.</summary>
    public bool PreserveHdrCalibration { get; init; }

    /// <summary>HDR static metadata, in cd/m². Ignored in SDR.</summary>
    public double MaxLuminance { get; init; } = 1000;
    public double MinLuminance { get; init; } = 0.005;
    public int MaxCll { get; init; } = 1000;
    public int MaxFall { get; init; } = 400;

    /// <summary>A short label for logs and for generators that can show one.</summary>
    public string? Name { get; init; }
}

/// <summary>What a generator can do. The interface hides what the selected generator cannot.</summary>
[Flags]
public enum GeneratorCapabilities
{
    None = 0,
    WindowSize = 1 << 0,
    ConstantApl = 1 << 1,
    Hdr10 = 1 << 2,
    Hlg = 1 << 3,
    DolbyVision = 1 << 4,
    /// <summary>The generator can switch the display's signal mode itself.</summary>
    SignalSwitching = 1 << 5,
    TenBit = 1 << 6,
    TwelveBit = 1 << 7,
    Images = 1 << 8,
    Video = 1 << 9,
    HdrMetadata = 1 << 10,
    /// <summary>Output format controls: colour format, bit depth, range, colorimetry.</summary>
    OutputFormat = 1 << 11,
    Lut3D = 1 << 12,
}

public sealed record GeneratorInfo(string Id, string DisplayName, GeneratorCapabilities Capabilities);

/// <summary>
/// A source of test patches: the built-in patch generator, a PGenerator on the network,
/// madTPG, or a TV's internal generator. Every part of the application that needs a patch
/// on screen goes through this interface.
/// </summary>
public interface IPatternGenerator : IAsyncDisposable
{
    GeneratorInfo Info { get; }
    bool IsConnected { get; }

    Task ConnectAsync(CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Shows a patch. The task completes when the generator has confirmed the patch is on
    /// screen, so settle time can be counted from then.
    /// </summary>
    Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default);

    /// <summary>Removes the patch (black, or the generator's idle state).</summary>
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public class PatternGeneratorException : Exception
{
    public PatternGeneratorException(string message, Exception? inner = null) : base(message, inner) { }
}
