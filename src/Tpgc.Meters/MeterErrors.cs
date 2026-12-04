using Tpgc.Core.Meters;

namespace Tpgc.Meters;

/// <summary>No instrument was found, or the selected one is not connected.</summary>
public sealed class MeterNotFoundException : MeterException
{
    public MeterNotFoundException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Another program holds the instrument.</summary>
public sealed class MeterBusyException : MeterException
{
    public MeterBusyException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The instrument stopped answering.</summary>
public sealed class MeterCommunicationException : MeterException
{
    public MeterCommunicationException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The instrument does not accept the requested display type, correction or observer.</summary>
public sealed class MeterUnsupportedModeException : MeterException
{
    public MeterUnsupportedModeException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The instrument did not answer in time. The session is closed when this is thrown.</summary>
public sealed class MeterTimeoutException : MeterException
{
    public MeterTimeoutException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>A reading failed and trying again did not help. The session is closed when this is thrown.</summary>
public sealed class MeterReadFailedException : MeterException
{
    public MeterReadFailedException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The measurement tool ended while it was still needed.</summary>
public sealed class MeterProcessExitedException : MeterException
{
    public MeterProcessExitedException(string message, int? exitCode, Exception? inner = null) : base(message, inner)
    {
        ExitCode = exitCode;
    }

    /// <summary>Exit code of the tool, when known.</summary>
    public int? ExitCode { get; }
}

/// <summary>
/// The instrument asked for a calibration that needs the operator, and nobody was there to
/// do it, or the calibration did not complete.
/// </summary>
public sealed class MeterCalibrationException : MeterException
{
    public MeterCalibrationException(MeterPromptKind kind, string message, Exception? inner = null) : base(message, inner)
    {
        Kind = kind;
    }

    /// <summary>The step the instrument asked for.</summary>
    public MeterPromptKind Kind { get; }
}
