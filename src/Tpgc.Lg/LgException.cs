using Tpgc.Lg.Protocol;

namespace Tpgc.Lg;

/// <summary>
/// Raised when the TV cannot be reached, refuses the registration, or a
/// pairing does not complete. The message never contains a pairing key.
/// </summary>
public class LgException : Exception
{
    /// <summary>Creates the exception with a message for the operator.</summary>
    public LgException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the underlying cause.</summary>
    public LgException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>A short machine-readable code such as "lg-input-context-changed", or an empty string.</summary>
    public string ErrorCode { get; init; } = string.Empty;

    /// <summary>
    /// True when the TV offered only a simple on-screen prompt although it
    /// supports PIN pairing. A prompt pairing on such a TV yields a key that
    /// cannot reach the calibration settings, so the caller should pair with a PIN.
    /// </summary>
    public bool NeedsPinPairing { get; init; }

    /// <summary>True when the TV displayed a pairing prompt during this attempt.</summary>
    public bool PairPrompted { get; init; }

    /// <summary>"not-sent" when nothing reached the TV, otherwise an empty string.</summary>
    public string DeliveryState { get; init; } = string.Empty;

    /// <summary>The TV's own reply that caused the failure, when there is one.</summary>
    public LgMessage? Response { get; init; }
}
