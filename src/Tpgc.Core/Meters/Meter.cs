namespace Tpgc.Core.Meters;

/// <summary>One reading in CIE 1931 XYZ, with Y in cd/m².</summary>
public sealed record Measurement(double X, double Y, double Z)
{
    public DateTimeOffset Time { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>How long the instrument took, when known.</summary>
    public TimeSpan? Duration { get; init; }
}

public enum MeterKind
{
    Colorimeter,
    Spectrometer,
}

public sealed record MeterInfo(string Model, MeterKind Kind, string? Serial = null);

/// <summary>Settings that change what the instrument reports.</summary>
public sealed record MeterSettings
{
    /// <summary>ArgyllCMS display type selector (the -y value), for example "l" or "c".</summary>
    public string? DisplayType { get; init; }

    /// <summary>Path of a .ccss or .ccmx correction file, or null for none.</summary>
    public string? CorrectionFile { get; init; }

    /// <summary>ArgyllCMS observer (the -Q value), null for the 1931 2 degree observer.</summary>
    public string? Observer { get; init; }

    /// <summary>Display refresh rate override in Hz, or null to let the instrument measure it.</summary>
    public double? RefreshRate { get; init; }

    /// <summary>Longer integration for dim patches.</summary>
    public bool LowLightMode { get; init; }
}

/// <summary>A measuring instrument. One reading at a time.</summary>
public interface IMeter : IAsyncDisposable
{
    MeterInfo? Info { get; }
    bool IsOpen { get; }

    /// <summary>Starts a session with the instrument. Settings apply until it is closed.</summary>
    Task OpenAsync(MeterSettings settings, CancellationToken cancellationToken = default);
    Task CloseAsync(CancellationToken cancellationToken = default);

    /// <summary>Takes one reading of whatever is under the instrument.</summary>
    Task<Measurement> ReadAsync(CancellationToken cancellationToken = default);
}

public class MeterException : Exception
{
    public MeterException(string message, Exception? inner = null) : base(message, inner) { }
}
