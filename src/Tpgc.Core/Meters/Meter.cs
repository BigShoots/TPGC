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

    /// <summary>
    /// Low-light integration the session runs with (the spotread -Y a, aa or aaa flag), or
    /// <see cref="IntegrationMode.Off"/> for normal integration. Spectrometers ignore it.
    /// </summary>
    public IntegrationMode Integration { get; init; }
}

/// <summary>Integration mode used for dim patches (the spotread -Y low-light flag).</summary>
public enum IntegrationMode
{
    /// <summary>Normal integration.</summary>
    Off,

    /// <summary>The -Y a mode.</summary>
    A,

    /// <summary>The -Y aa mode.</summary>
    Aa,

    /// <summary>The -Y aaa mode.</summary>
    Aaa,
}

/// <summary>Conversions for <see cref="IntegrationMode"/>.</summary>
public static class IntegrationModes
{
    /// <summary>
    /// The integration of a low-light choice saved as the reads it was once labelled with:
    /// 2 is mode a, 3 is aa and 5 is aaa. Each low-light patch is read once in that mode.
    /// </summary>
    public static IntegrationMode FromReadCount(int reads) => reads switch
    {
        <= 2 => IntegrationMode.A,
        >= 5 => IntegrationMode.Aaa,
        _ => IntegrationMode.Aa,
    };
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

/// <summary>
/// A meter a measurement series can steer: a time limit for each reading, and a new session
/// when a reading stalls or the low-light integration of a patch differs from the last one.
/// The series restarts it by closing it and opening it again with changed settings.
/// </summary>
public interface ISeriesMeter : IMeter
{
    /// <summary>The settings the current or last session was opened with, or null before the first.</summary>
    MeterSettings? Settings { get; }

    /// <summary>
    /// True when a new session can be started in the middle of a run with nobody at the
    /// instrument. A spectrometer asks for its white tile again, so it cannot.
    /// </summary>
    bool CanRestartUnattended { get; }

    /// <summary>Takes one reading, giving up after <paramref name="timeout"/>.</summary>
    Task<Measurement> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken = default);
}

public class MeterException : Exception
{
    public MeterException(string message, Exception? inner = null) : base(message, inner) { }
}
