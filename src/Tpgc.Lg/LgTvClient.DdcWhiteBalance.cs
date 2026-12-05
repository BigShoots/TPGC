using System.Text.Json.Nodes;
using Tpgc.Lg.Calibration;
using Tpgc.Lg.Calibration.Greyscale;

namespace Tpgc.Lg;

/// <summary>The outcome of a white-balance write sent as a 1D LUT upload in calibration mode.</summary>
public sealed record LgDdcWhiteBalanceResult
{
    /// <summary>True when the TV accepted the upload and the calibration mode ended (or is held) as asked.</summary>
    public bool Accepted { get; init; }

    /// <summary>A short code when the write was refused, or empty.</summary>
    public string ErrorCode { get; init; } = string.Empty;

    /// <summary>A message for the operator.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>The picture mode the write addressed.</summary>
    public string PictureMode { get; init; } = string.Empty;

    /// <summary>The slot layout written.</summary>
    public LgDdcLayout Layout { get; init; }

    /// <summary>The white-balance tables as they now stand (the old ones when nothing was written).</summary>
    public JsonObject Picture { get; init; } = new();

    /// <summary>The calibration session used; still active when calibration mode was kept.</summary>
    public LgCalibrationSession? Calibration { get; init; }

    /// <summary>The 1D LUT upload, when one was sent.</summary>
    public LgCalibrationResult? Upload { get; init; }

    /// <summary>True when the TV holds calibration mode after the write.</summary>
    public bool CalibrationModeHeld => Calibration?.IsActive == true;

    /// <summary>The same outcome as a picture-settings write result.</summary>
    public LgPictureWriteResult ToPictureWriteResult(string category) => new()
    {
        Accepted = Accepted,
        Route = Accepted ? "calibration.1d_lut" : string.Empty,
        ErrorCode = ErrorCode,
        Message = Message,
        Payload = new JsonObject { ["category"] = category, ["settings"] = Picture.DeepClone() },
        Readback = (JsonObject)Picture.DeepClone(),
    };
}

/// <summary>White balance as a 1D LUT upload in calibration mode.</summary>
public sealed partial class LgTvClient
{
    private sealed record DdcState(string PictureMode, string Signal, LgDdcLayout Layout, int[] Baseline, LgDdcOffsets Offsets, int Lut1dUploads, long Sequence);

    private readonly Dictionary<string, DdcState> _ddc = new(StringComparer.Ordinal);
    private readonly object _ddcLock = new();
    private long _ddcSequence;

    /// <summary>
    /// The picture mode a 1D LUT white-balance write or reset addresses when the caller names none:
    /// the mode this client last asked the TV for (when it suits the signal), then the mode of the
    /// latest 1D LUT white-balance write for the signal, then the signal's default mode (Cinema,
    /// HDR Cinema or Dolby Vision Cinema).
    /// </summary>
    public string ResolveDdcPictureMode(string? requested, string? signalMode) => ResolvePictureModeFallback(requested, signalMode).Mode;

    /// <summary>
    /// <see cref="ResolveDdcPictureMode"/> with where the mode came from: "requested",
    /// "last-requested", "ddc-calibration" or "signal-default".
    /// </summary>
    public (string Mode, string Source) ResolvePictureModeFallback(string? requested, string? signalMode)
    {
        if (!string.IsNullOrEmpty(requested))
        {
            return (requested, "requested");
        }

        var signal = (signalMode ?? string.Empty).ToLowerInvariant();
        if (LastRequestedPictureMode.Length != 0 && LgPictureModes.SignalCompatible(LastRequestedPictureMode, signal))
        {
            return (LastRequestedPictureMode, "last-requested");
        }

        var latest = LatestDdcPictureMode(signal);
        if (latest.Length != 0)
        {
            return (latest, "ddc-calibration");
        }

        return (signal switch
        {
            "hdr10" or "hlg" => "hdrCinema",
            "dv" => "dolbyVisionCinema",
            _ => "cinema",
        }, "signal-default");
    }

    /// <summary>The picture mode of the latest 1D LUT white-balance write for a signal on this connection, or empty.</summary>
    public string LatestDdcPictureMode(string? signalMode)
    {
        var layout = LgDdcWhiteBalance.LayoutFor(signalMode);
        var signal = (signalMode ?? string.Empty).ToLowerInvariant();
        lock (_ddcLock)
        {
            return _ddc.Values
                .Where(s => s.Layout == layout && (signal.Length == 0 || s.Signal.Length == 0 || LgPictureModes.SignalCompatible(s.PictureMode, signal)))
                .OrderByDescending(s => s.Sequence)
                .Select(s => s.PictureMode)
                .FirstOrDefault() ?? string.Empty;
        }
    }

    /// <summary>
    /// The 1D LUT white-balance tables of a picture mode as last written on this connection, shaped
    /// like the TV's white-balance settings (all zero when nothing was written, or when another 1D
    /// LUT upload has replaced the LUT since). Nothing is sent to the TV.
    /// </summary>
    public JsonObject GetDdcWhiteBalance(string? pictureMode, string? signalMode)
    {
        var mode = ResolveDdcPictureMode(pictureMode, signalMode);
        var signal = DdcSignal(mode, signalMode);
        var layout = LgDdcWhiteBalance.LayoutFor(signal);
        var state = CurrentDdcState(DdcKey(mode, signal, layout));
        return LgDdcWhiteBalance.ToPicture(layout, state?.Offsets ?? LgDdcOffsets.Zero(layout), mode);
    }

    /// <summary>
    /// Writes white balance as a 1D LUT upload in calibration mode, as the reference does for its
    /// LG 26-point and HDR ladders and for sets that take white balance only that way. The settings
    /// carry the method "22" and the red, green and blue tables (and Brightness) of the 1D LUT
    /// slots. The upload is the LUT the TV had when this connection first wrote here (read inside
    /// calibration mode; the identity when the TV cannot read it back) plus the offsets.
    /// </summary>
    /// <param name="settings">The white-balance tables to write.</param>
    /// <param name="scope">The picture mode and signal; an empty mode is resolved with <see cref="ResolveDdcPictureMode"/>.</param>
    /// <param name="held">A calibration session the caller holds, or null.</param>
    /// <param name="keepCalibrationMode">True to stay in calibration mode afterwards.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public async Task<LgDdcWhiteBalanceResult> SetDdcWhiteBalanceAsync(JsonObject settings, LgPictureScope? scope, LgCalibrationSession? held, bool keepCalibrationMode, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        scope ??= new LgPictureScope();
        var mode = ResolveDdcPictureMode(scope.PictureMode, scope.SignalMode);
        var signal = DdcSignal(mode, scope.SignalMode);
        var layout = LgDdcWhiteBalance.LayoutFor(signal);
        var key = DdcKey(mode, signal, layout);
        var state = CurrentDdcState(key);
        var before = LgDdcWhiteBalance.ToPicture(layout, state?.Offsets ?? LgDdcOffsets.Zero(layout), mode);
        var result = new LgDdcWhiteBalanceResult { PictureMode = mode, Layout = layout, Picture = before };
        if (!LgDdcWhiteBalance.HasRgbTables(settings))
        {
            return result with
            {
                ErrorCode = "ddc-white-balance-incomplete",
                Message = "A 1D LUT white-balance write needs the white-balance method and the red, green and blue tables. Nothing was sent.",
            };
        }

        var calibrationMode = LgPictureModes.CalibrationMode(mode, _session.Capabilities, signal);
        var callerHeld = held is { IsActive: true };
        if (callerHeld && held!.CalibrationMode != calibrationMode)
        {
            return result with
            {
                ErrorCode = "calibration-mode-other-picture-mode",
                Message = $"Calibration mode is on for another picture mode ({held.ActivePictureMode}). Turn calibration mode off before changing white balance on '{mode}'. Nothing was sent.",
            };
        }

        LgCalibrationSession calibration;
        if (callerHeld)
        {
            calibration = held!;
        }
        else
        {
            try
            {
                calibration = await LgCalibrationSession.ForPictureModeAsync(_session, mode, signal, cancellationToken).ConfigureAwait(false);
            }
            catch (LgException error)
            {
                return result with
                {
                    ErrorCode = error.ErrorCode.Length != 0 ? error.ErrorCode : "lg-calibration-mode-unmapped",
                    Message = $"LG 1D LUT white-balance writes are not mapped for picture mode '{mode}'. Switch to Cinema, Expert, Filmmaker, or Game. Nothing was sent.",
                };
            }

            if (!_session.Capabilities.Allows("one_d_lut"))
            {
                return result with
                {
                    ErrorCode = "calibration-capability-unavailable",
                    Message = "No reviewed LG platform contract permits 'one_d_lut' on this TV. No calibration data was changed.",
                    Calibration = calibration,
                };
            }

            var start = await calibration.StartAsync(calibration.UploadSessionBlock, cancellationToken).ConfigureAwait(false);
            if (!start.Ok)
            {
                return result with
                {
                    ErrorCode = start.ErrorCode.Length != 0 ? start.ErrorCode : "lg-calibration-start-rejected",
                    Message = start.Message.Length != 0 ? start.Message : "LG TV rejected calibration mode start.",
                    Calibration = calibration,
                };
            }

            await calibration.DisableGammaStagesAsync(cancellationToken).ConfigureAwait(false);
        }

        result = result with { Calibration = calibration };
        var inSession = new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = true };
        int[] baseline;
        if (state is not null)
        {
            baseline = state.Baseline;
        }
        else
        {
            var read = await calibration.Read1dLutAsync(inSession, cancellationToken).ConfigureAwait(false);
            baseline = read.Lut is { Length: LgLuts.Lut1dValueCount } lut ? lut.Select(v => (int)v).ToArray() : LgDdcWhiteBalance.Unity();
        }

        var offsets = LgDdcWhiteBalance.FromSettings(layout, settings);
        var built = LgDdcWhiteBalance.BuildLut(layout, baseline, offsets);
        var keep = keepCalibrationMode || callerHeld;
        var upload = await calibration.Upload1dLutAsync(built.Select(v => (double)v).ToArray(), new LgCalibrationStepOptions { CalibrationModeActive = true, KeepCalibrationMode = keep }, cancellationToken).ConfigureAwait(false);
        if (!keep && calibration.IsActive)
        {
            // The upload failed inside the session this call opened: leave calibration mode.
            await calibration.EndAsync(cancellationToken).ConfigureAwait(false);
        }

        result = result with { Upload = upload };
        if (!upload.WriteAccepted)
        {
            return result with
            {
                ErrorCode = upload.ErrorCode.Length != 0 ? upload.ErrorCode : "lg-1d-lut-upload-rejected",
                Message = upload.Message.Length != 0 ? upload.Message : "LG TV rejected the 1D LUT white-balance upload.",
            };
        }

        lock (_ddcLock)
        {
            _ddc[key] = new DdcState(mode, signal, layout, baseline, offsets, _session.Lut1dUploads, ++_ddcSequence);
        }

        var picture = LgDdcWhiteBalance.ToPicture(layout, offsets, mode);
        return result with
        {
            Accepted = upload.Ok,
            ErrorCode = upload.Ok ? string.Empty : upload.ErrorCode,
            Message = upload.Ok
                ? $"LG white balance written as a 1D LUT upload ({LgDdcWhiteBalance.LayoutName(layout)}){(keep ? "; calibration mode stays on" : string.Empty)}."
                : upload.Message,
            Picture = picture,
        };
    }

    private static string DdcSignal(string mode, string? signalMode)
    {
        var signal = (signalMode ?? string.Empty).ToLowerInvariant();
        return signal.Length != 0 ? signal : LgPictureModes.SignalFor(mode);
    }

    private string DdcKey(string mode, string signal, LgDdcLayout layout)
    {
        var calibration = LgPictureModes.CalibrationMode(mode, _session.Capabilities, signal);
        return (calibration.Length != 0 ? calibration : mode.ToLowerInvariant()) + "|" + LgDdcWhiteBalance.LayoutName(layout);
    }

    // A state is current while no other 1D LUT upload has gone to the TV since it was written.
    private DdcState? CurrentDdcState(string key)
    {
        lock (_ddcLock)
        {
            if (!_ddc.TryGetValue(key, out var state))
            {
                return null;
            }

            return state.Lut1dUploads == _session.Lut1dUploads ? state : null;
        }
    }
}
