namespace Tpgc.Lg.Calibration;

/// <summary>What the pattern generator is sending, for the checks a reupload makes before it starts.</summary>
/// <param name="Signal">"sdr", "hdr10", "hlg" or "dv"; empty when unknown.</param>
/// <param name="DvMapMode">The Dolby Vision map mode (1 Absolute, 2 Relative), or null when the generator does not report one.</param>
public sealed record LgRestoreGeneratorState(string Signal, int? DvMapMode);

/// <summary>
/// Writes a saved calibration back to the TV. Everything that can be checked is checked before any
/// calibration command is sent; the restore then owns its own calibration-mode bookends: it enters
/// calibration mode, uploads, and always tries to leave calibration mode again, also after a failed
/// entry or upload, so a failure never strands the TV in calibration mode.
/// </summary>
public static class LgCalibrationRestore
{
    /// <summary>The Dolby Vision picture mode a configuration without a saved mode is written to.</summary>
    public const string DefaultDolbyVisionPictureMode = "dolbyVisionFilmMaker";

    /// <summary>
    /// Checks a saved record and the generator before anything is sent. Returns the refusal, or null
    /// when the restore may go ahead. A generator state of null (no generator that reports its
    /// output) skips the generator checks.
    /// </summary>
    public static LgCalibrationResult? Validate(LgCalibrationRecord record, LgRestoreGeneratorState? generator)
    {
        ArgumentNullException.ThrowIfNull(record);
        var group = LgCalibrationArchive.Group(record);
        if (group.Length == 0)
        {
            return Refuse("restore-record-empty", "This saved calibration holds no 3D LUT, 1D curve or Dolby Vision configuration, so there is nothing to reupload. Nothing was sent to the TV.");
        }

        if (group == "dv")
        {
            // As the reference: the map mode must be known to be Relative, since CAL_START in another map
            // mode makes the TV answer with a driver error.
            if (generator?.DvMapMode is not 2)
            {
                var map = generator?.DvMapMode;
                var seen = map is null ? "not known (connect a PGenerator sending Dolby Vision)" : map == 1 ? "Absolute (1)" : $"'{map}'";
                return Refuse("dv-map-mode-not-relative", $"Dolby Vision reupload requires the DV map mode Relative (2); the generator is set to {seen}. Set the DV map mode to Relative in the generator's output settings, then reupload. Nothing was sent to the TV.");
            }

            return null;
        }

        if (group == "1d")
        {
            var signal = record.Signal;
            if (record.PictureMode.Length == 0 || signal is not ("sdr" or "hdr10" or "dv"))
            {
                return Refuse("restore-context-missing", "Restore requires the original saved signal and picture mode; cross-mode 1D restoration is not allowed. Nothing was sent to the TV.");
            }

            if (generator is { Signal.Length: > 0 } output && !string.Equals(output.Signal, signal, StringComparison.OrdinalIgnoreCase))
            {
                return Refuse("generator-signal-mismatch", $"Select {SignalLabel(signal)} output on the generator before restoring this 1D LUT (the generator is sending {SignalLabel(output.Signal)}). Nothing was sent to the TV.");
            }
        }

        return null;
    }

    /// <summary>
    /// Restores a saved record: checks it (see <see cref="Validate"/>), enters calibration mode for
    /// the saved picture mode, uploads, and leaves calibration mode.
    /// </summary>
    /// <param name="session">An open, registered session.</param>
    /// <param name="record">The saved calibration.</param>
    /// <param name="generator">What the generator is sending, or null when unknown.</param>
    /// <param name="cancellationToken">Cancels the operation; calibration mode is still left.</param>
    public static async Task<LgCalibrationResult> RestoreAsync(LgSession session, LgCalibrationRecord record, LgRestoreGeneratorState? generator, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var refusal = Validate(record, generator);
        if (refusal is not null)
        {
            return refusal;
        }

        var group = LgCalibrationArchive.Group(record);
        var signal = group == "dv" ? "dv" : record.Signal;
        var mode = record.PictureMode.Length != 0 ? record.PictureMode : group == "dv" ? DefaultDolbyVisionPictureMode : null;
        LgCalibrationSession calibration;
        try
        {
            calibration = await LgCalibrationSession.ForPictureModeAsync(session, mode, signal.Length != 0 ? signal : null, cancellationToken).ConfigureAwait(false);
        }
        catch (LgException error)
        {
            return Refuse(error.ErrorCode.Length != 0 ? error.ErrorCode : "lg-calibration-mode-unmapped", error.Message + " Nothing was sent to the TV.");
        }

        var start = await calibration.StartAsync(cancellationToken).ConfigureAwait(false);
        var entered = start.Ok;
        LgCalibrationResult result;
        if (!entered)
        {
            result = start with { Ok = false, Message = "Archive restore failed: " + (start.Message.Length != 0 ? start.Message : "the TV did not acknowledge calibration entry.") };
        }
        else
        {
            try
            {
                result = await UploadAsync(calibration, record, group, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                result = new LgCalibrationResult { CalibrationMode = calibration.CalibrationMode, ErrorCode = "archive-upload-failed", Message = "Archive restore failed: " + error.Message };
            }
            catch (OperationCanceledException)
            {
                await LeaveAsync(calibration, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        // An upload step that confirmed its own CAL_END has already left; anything else
        // (including a failed entry, whose outcome on the TV is unknown) is ended here.
        if (!entered || calibration.IsActive)
        {
            var end = await LeaveAsync(calibration, CancellationToken.None).ConfigureAwait(false);
            if (!end.Ok)
            {
                result = entered
                    ? result with
                    {
                        Ok = false,
                        ErrorCode = "calibration-exit-unconfirmed",
                        CalibrationModeHeld = true,
                        RecoveryRequired = true,
                        EndResponse = end.EndResponse,
                        Message = (result.Message.Length != 0 ? result.Message : "Archive upload finished") + "; calibration exit is unconfirmed. Turn calibration mode off before testing the TV.",
                    }
                    : result with
                    {
                        Ok = false,
                        ErrorCode = "calibration-entry-unconfirmed",
                        EndResponse = end.EndResponse,
                        Message = result.Message + "; the TV also did not confirm normal viewing. Check the picture mode before testing the TV.",
                    };
            }
            else
            {
                result = result with { EndResponse = end.EndResponse, CalibrationModeHeld = false };
            }
        }

        return result;
    }

    private static async Task<LgCalibrationResult> UploadAsync(LgCalibrationSession calibration, LgCalibrationRecord record, string group, CancellationToken cancellationToken)
    {
        var held = new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true };
        if (group == "dv")
        {
            return await calibration.UploadDolbyVisionConfigAsync(record.DvConfig!, held, cancellationToken).ConfigureAwait(false);
        }

        if (record.Lut3d is { Length: > 0 } lut)
        {
            // An HDR10 3D LUT lives in the BT.2020 slot (with its identity matrix), as the AutoCal uploads it.
            var up = record.Signal is "hdr10" or "hlg"
                ? await calibration.Upload3dLutAsync(lut, LgCalibrationCommands.Bt2020Lut3d, LgCalibrationCommands.GetLut3d, held, cancellationToken).ConfigureAwait(false)
                : await calibration.Upload3dLutAsync(lut, options: held, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!up.Ok || group == "3d")
            {
                return up;
            }
        }

        var dpg = record.Dpg!.Select(v => (double)v).ToArray();
        return record.Signal == "hdr10" && record.Peak > 0
            ? await calibration.UploadToneMapAsync(record.Peak, dpg, held, cancellationToken).ConfigureAwait(false)
            : await calibration.Upload1dLutAsync(dpg, held, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<LgCalibrationResult> LeaveAsync(LgCalibrationSession calibration, CancellationToken cancellationToken)
    {
        try
        {
            return await calibration.EndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new LgCalibrationResult { Command = LgCalibrationCommands.End, Message = error.Message };
        }
    }

    private static LgCalibrationResult Refuse(string code, string message) => new() { ErrorCode = code, Message = message };

    private static string SignalLabel(string signal) => signal.ToLowerInvariant() switch
    {
        "hdr10" => "HDR10",
        "hlg" => "HLG",
        "dv" => "Dolby Vision",
        "sdr" => "SDR",
        var other => other.ToUpperInvariant(),
    };
}
