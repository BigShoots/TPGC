namespace Tpgc.Lg.Calibration;

/// <summary>
/// UNVERIFIED design seam for the TV's built-in pattern generator.
/// </summary>
/// <remarks>
/// <para>
/// STATUS: UNVERIFIED. No implementation exists and no wire commands are
/// defined here on purpose. The reference product drives patterns from an
/// external generator over HDMI and never asks the TV to draw its own, so
/// there is no observed, working command sequence to port. Do not implement
/// this interface from guesswork: the command names, their payloads, the
/// value range of the patch colour and whether the patch survives a picture
/// mode change must first be captured from a TV that accepts them.
/// </para>
/// <para>
/// WHERE IT PLUGS IN: the TV only honours calibration-channel commands
/// between CAL_START and CAL_END on one connection, and an internal
/// pattern is expected to behave the same way. An implementation should
/// therefore be constructed over an <see cref="LgCalibrationSession"/> and
/// send its commands with <see cref="LgCalibrationSession.SendAsync"/>, and
/// the owner assigns it to
/// <see cref="LgCalibrationSession.InternalPatternGenerator"/>. A measurement
/// loop then does: <c>StartAsync</c>, <c>EnableAsync</c>, for each patch
/// <c>ShowPatchAsync</c> then measure, write LUT data, <c>DisableAsync</c>,
/// <c>EndAsync</c>. Callers must check <see cref="IsSupported"/> first and
/// fall back to an external generator when it is false.
/// </para>
/// <para>
/// OPEN QUESTIONS to settle with a capture before implementing: whether the
/// internal generator is available in every picture mode and signal type
/// (in particular whether a Dolby Vision or HDR10 picture mode can be
/// entered without a matching HDMI signal); the bit depth and range of the
/// patch values; whether window size and background level can be set;
/// whether the patch is drawn before or after the 1D and 3D LUT stages; and
/// which model years support it at all.
/// </para>
/// </remarks>
public interface ILgInternalPatternGenerator
{
    /// <summary>
    /// True when the connected TV is known to offer an internal pattern
    /// generator that this implementation can drive.
    /// </summary>
    bool IsSupported { get; }

    /// <summary>
    /// Turns the internal pattern generator on. The calibration session
    /// must already hold calibration mode.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True when the TV accepted the request.</returns>
    Task<bool> EnableAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Shows a full-field or windowed patch.
    /// </summary>
    /// <param name="patch">The patch to show.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True when the TV accepted the request.</returns>
    Task<bool> ShowPatchAsync(LgInternalPatch patch, CancellationToken cancellationToken = default);

    /// <summary>Turns the internal pattern generator off and returns the TV to its input.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>True when the TV accepted the request.</returns>
    Task<bool> DisableAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// A patch for the TV's internal pattern generator (UNVERIFIED; see
/// <see cref="ILgInternalPatternGenerator"/>). Colour components are
/// normalized so the implementation can scale them to whatever range the
/// TV turns out to need.
/// </summary>
/// <param name="Red">Red, 0.0 to 1.0 of full scale.</param>
/// <param name="Green">Green, 0.0 to 1.0 of full scale.</param>
/// <param name="Blue">Blue, 0.0 to 1.0 of full scale.</param>
/// <param name="WindowPercent">The patch area as a percentage of the screen; 100 is full field.</param>
/// <param name="BackgroundLevel">The level outside the window, 0.0 to 1.0 of full scale.</param>
public sealed record LgInternalPatch(double Red, double Green, double Blue, double WindowPercent = 100, double BackgroundLevel = 0);
