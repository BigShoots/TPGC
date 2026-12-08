using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Services;
using Tpgc.Calibration.Series;
using Tpgc.Lg;
using Tpgc.Lg.Calibration.Greyscale;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The LG RGB panel of the greyscale view: the TV's white balance for the selected greyscale step,
/// with ▲/▼ and a value box per channel (and the per-point Brightness when the TV has it), as in the
/// PGenerator+ LG RGB widget. On the 22-point menu, values are read once per picture mode and every
/// change is written as one picture-settings write. On the LG ladder series, and on sets that take
/// white balance only that way (2021 and older), the step drives a slot of the 1D LUT white
/// balance (26 SDR or 20 HDR slots) and every change is a 1D LUT upload in calibration mode, which
/// stays on afterwards.
/// </summary>
public partial class CalibrationPageViewModel
{
    // UI-test hook: TPGC_DEMO_LG_RGB=1 shows the panel with a simulated TV (no writes leave the app).
    private static readonly bool DemoLgRgb = Environment.GetEnvironmentVariable("TPGC_DEMO_LG_RGB") == "1";

    private JsonObject? _lgRgbPicture;
    private LgDdcLayout? _lgRgbLayout;
    private LgPictureScope? _lgRgbScope;
    private string _lgRgbState = "idle";
    private string _lgRgbError = "";
    private bool _lgRgbNeedsRepair;
    private bool _lgRgbWriting;
    private int _lgRgbToken;
    private bool _lgRgbHooked;

    [ObservableProperty]
    public partial bool LgRgbVisible { get; set; }

    [ObservableProperty]
    public partial string LgRgbMeta { get; set; } = "";

    /// <summary>Text shown in place of the controls when there is nothing to adjust.</summary>
    [ObservableProperty]
    public partial string LgRgbMessage { get; set; } = "";

    [ObservableProperty]
    public partial bool LgRgbHasControls { get; set; }

    [ObservableProperty]
    public partial bool LgRgbCanEdit { get; set; }

    [ObservableProperty]
    public partial bool LgRgbHasBrightness { get; set; }

    [ObservableProperty]
    public partial bool LgRgbBusy { get; set; }

    [ObservableProperty]
    public partial string LgRgbRed { get; set; } = "";

    [ObservableProperty]
    public partial string LgRgbGreen { get; set; } = "";

    [ObservableProperty]
    public partial string LgRgbBlue { get; set; } = "";

    [ObservableProperty]
    public partial string LgRgbBrightness { get; set; } = "";

    [ObservableProperty]
    public partial string LgRgbTip { get; set; } = "";

    public bool LgRgbHasMessage => LgRgbMessage.Length > 0;

    partial void OnLgRgbMessageChanged(string value) => OnPropertyChanged(nameof(LgRgbHasMessage));

    private bool LgRgbConnected => DemoLgRgb || _lg?.IsConnected == true;

    private bool LgRgbTvBusy => _lgRgbWriting || (!DemoLgRgb && !string.IsNullOrEmpty(_lg?.CurrentCommand));

    private void HookLgRgb()
    {
        if (_lgRgbHooked) return;
        _lgRgbHooked = true;
        if (DemoLgRgb)
        {
            _lgRgbPicture = DemoLgRgbPicture();
            _lgRgbState = "ok";
        }
        if (_lg is null) return;
        _lg.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            if (_lg.IsConnected && AutoCalStatus == AutoCalTvConnectionHint) SetAutoCalStatus("");
            _lgRgbPicture = null;
            _lgRgbLayout = null;
            _lgRgbScope = null;
            _lgRgbState = "idle";
            _ = SyncLgRgbAsync(false);
        });
        _lg.CommandChanged += () => Dispatcher.UIThread.Post(UpdateLgRgb);
    }

    /// <summary>The one selected greyscale step, or null.</summary>
    private SeriesStep? LgRgbStep()
    {
        var selected = Thumbs.Where(t => t.IsSelected).Take(2).ToList();
        if (selected.Count != 1) return null;
        var step = selected[0].Step;
        return step.Kind == SeriesStepKind.Greyscale && (step.NominalPercent ?? step.StimulusPercent) is not null ? step : null;
    }

    private LgWhiteBalanceTarget? LgRgbTarget() =>
        LgRgbStep() is { } step ? LgWhiteBalancePoints.Target((step.NominalPercent ?? step.StimulusPercent)!.Value, LgRgbDdcLayout()) : null;

    /// <summary>
    /// The 1D LUT slot layout the controls write through, or null for the TV's 22-point menu: the
    /// LG ladder series (26 SDR or 20 HDR slots, as the reference's 26-point and HDR ladders), and
    /// any series on a set that takes white balance only as a 1D LUT upload (2021 and older).
    /// </summary>
    private LgDdcLayout? LgRgbDdcLayout()
    {
        var ladder = SeriesTab == 0 && SelectedGreyscale?.Key == LgLadderKey;
        var ddcOnly = !DemoLgRgb && _lg?.Session?.Generation.DdcOnlyWhiteBalance == true;
        return ladder || ddcOnly ? LgDdcWhiteBalance.LayoutFor(SignalToken) : null;
    }

    /// <summary>True when the loaded tables are the ones the target is read from.</summary>
    private bool LgRgbPictureFits(LgWhiteBalanceTarget target) => _lgRgbPicture is not null && _lgRgbLayout == target.DdcLayout;

    /// <summary>Selection, connection or run state changed: refreshes the panel and reads the TV when needed.</summary>
    private void LgRgbSelectionChanged()
    {
        HookLgRgb();
        _ = SyncLgRgbAsync(false);
    }

    private void UpdateLgRgb()
    {
        LgRgbVisible = LgRgbConnected && SeriesTab == 0 && !IsTwoPoint;
        LgRgbBusy = LgRgbTvBusy;
        LgRgbHasControls = false;
        LgRgbCanEdit = false;
        LgRgbHasBrightness = false;
        LgRgbTip = "";
        if (!LgRgbVisible)
        {
            LgRgbMessage = "";
            LgRgbMeta = "";
            return;
        }
        var target = LgRgbTarget();
        if (target is null)
        {
            LgRgbMessage = "No greyscale patch selected.";
            LgRgbMeta = "LG TV";
            return;
        }
        if (target.Kind == LgWhiteBalanceTargetKind.Unsupported)
        {
            LgRgbMessage = "This greyscale step does not map to an LG white-balance control.";
            LgRgbMeta = $"LG {target.Label} · no WB control";
            return;
        }
        if (target.Kind == LgWhiteBalanceTargetKind.ReadOnly)
        {
            LgRgbMessage = "0% is black: the TV has no white-balance point for it.";
            LgRgbMeta = "LG 0% read-only";
            return;
        }
        if (DemoLgRgb && !LgRgbPictureFits(target))
        {
            _lgRgbPicture = DemoLgRgbPicture(target.DdcLayout);
            _lgRgbLayout = target.DdcLayout;
        }
        var picture = LgRgbPictureFits(target) ? _lgRgbPicture : null;
        if (picture is null)
        {
            LgRgbMessage = _lgRgbState == "error" ? _lgRgbError : "Loading...";
            LgRgbMeta = _lgRgbState == "error" ? (_lgRgbNeedsRepair ? "LG pairing required" : "LG read failed") : "LG " + target.Label;
            return;
        }
        LgRgbMessage = "";
        LgRgbHasControls = true;
        string Text(string key) => LgWhiteBalancePoints.Read(picture, key, target.Index) is { } v ? LgWhiteBalancePoints.Format(v) : "--";
        LgRgbRed = Text("whiteBalanceRed");
        LgRgbGreen = Text("whiteBalanceGreen");
        LgRgbBlue = Text("whiteBalanceBlue");
        LgRgbHasBrightness = LgWhiteBalancePoints.Supports(picture, "adjustingLuminance");
        LgRgbBrightness = LgRgbHasBrightness ? Text("adjustingLuminance") : "";
        LgRgbCanEdit = !LgRgbBusy && !IsRunningSeries && _lgRgbState == "ok";
        var mode = (string?)picture["pictureMode"] ?? _lgRgbScope?.PictureMode ?? "";
        if (mode.Length > 0 && _lg is not null && !DemoLgRgb) mode = _lg.PictureModeLabel(mode, _lgRgbScope?.SignalMode ?? SignalToken);
        var where = target.IsDdc ? target.Label + " 1D LUT" : target.Label;
        LgRgbMeta = IsRunningSeries ? $"LG {where} read-only"
            : _lgRgbState == "loading" ? $"LG {where} applying"
            : _lgRgbState == "error" && _lgRgbNeedsRepair ? "LG pairing required"
            : _lgRgbState == "error" && _lgRgbError.Length > 0 ? _lgRgbError
            : (mode.Length > 0 ? $"LG {mode} - " : "LG ") + where;
        LgRgbTip = target.IsDdc
            ? $"The TV's {LgDdcWhiteBalance.Labels(target.DdcLayout!.Value).Count}-slot 1D LUT white balance at {target.Label}: each change is uploaded as a 1D LUT in calibration mode, which stays on until you turn it off. One press moves a channel {LgWhiteBalancePoints.MenuStep} menu unit. Type a value and press Enter to set it."
            : $"The TV's 22-point white balance at {target.Label}: one press moves a channel {LgWhiteBalancePoints.MenuStep} menu unit. Type a value and press Enter to set it.";
    }

    /// <summary>Reads the white-balance tables when the panel needs them and they are not cached.</summary>
    private async Task SyncLgRgbAsync(bool force)
    {
        UpdateLgRgb();
        if (!LgRgbVisible || DemoLgRgb || _lg is null) return;
        if (LgRgbTarget() is not { IsAdjustable: true } target) return;
        var fits = LgRgbPictureFits(target);
        if (!force && fits && _lgRgbState is "ok" or "loading") return;
        if (!force && _lgRgbState == "loading") return;
        var token = ++_lgRgbToken;
        _lgRgbState = "loading";
        UpdateLgRgb();
        try
        {
            var status = await _lg.GetStatusAsync();
            var scope = new LgPictureScope
            {
                TvInput = status.InputKey,
                PictureMode = status.PictureMode,
                SignalMode = status.Signal.Length > 0 ? status.Signal : SignalToken,
            };
            if (target.DdcLayout is { } layout)
            {
                // The 1D LUT tables are the ones this connection last uploaded (zero until then);
                // the TV has no menu that reports them.
                var tables = _lg.GetDdcWhiteBalance(scope with { SignalMode = SignalToken });
                if (token != _lgRgbToken) return;
                _lgRgbScope = scope with { PictureMode = (string?)tables["pictureMode"] ?? scope.PictureMode, SignalMode = SignalToken };
                _lgRgbPicture = tables;
                _lgRgbLayout = layout;
                _lgRgbState = "ok";
                _lgRgbError = "";
                _lgRgbNeedsRepair = false;
                UpdateLgRgb();
                return;
            }
            var picture = await _lg.RunAsync("Reading LG white balance", c => c.GetPictureSettingsAsync(LgWhiteBalancePoints.PictureKeys, scope));
            if (token != _lgRgbToken) return;
            if (!picture.ContainsKey("pictureMode") && status.PictureMode.Length > 0) picture["pictureMode"] = status.PictureMode;
            if (!LgWhiteBalancePoints.Supports(picture, "whiteBalanceRed"))
            {
                LgRgbFail("The TV did not return its 22-point white balance for this picture mode.", false);
                return;
            }
            _lgRgbScope = scope;
            _lgRgbPicture = picture;
            _lgRgbLayout = null;
            _lgRgbState = "ok";
            _lgRgbError = "";
            _lgRgbNeedsRepair = false;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (token != _lgRgbToken) return;
            LgRgbFail(error.Message.Length > 0 ? error.Message : "Unable to read LG white-balance values.", error.Message.Contains("pair", StringComparison.OrdinalIgnoreCase));
        }
        UpdateLgRgb();
    }

    private void LgRgbFail(string message, bool needsRepair)
    {
        _lgRgbState = "error";
        _lgRgbError = message;
        _lgRgbNeedsRepair = needsRepair;
        UpdateLgRgb();
    }

    /// <summary>▲ or ▼ on a channel: "r:1", "g:-1", "lum:1".</summary>
    [RelayCommand]
    private Task LgRgbNudgeAsync(string? parameter)
    {
        var parts = (parameter ?? "").Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[1], out var delta)) return Task.CompletedTask;
        return LgRgbWriteAsync(parts[0], delta * LgWhiteBalancePoints.MenuStep, null);
    }

    /// <summary>Enter in a value box: sets the channel to the typed value.</summary>
    [RelayCommand]
    private Task LgRgbApplyAsync(string? channel)
    {
        var text = (channel switch
        {
            "r" => LgRgbRed,
            "g" => LgRgbGreen,
            "b" => LgRgbBlue,
            _ => LgRgbBrightness,
        }).Trim();
        if (text.Length == 0)
        {
            UpdateLgRgb();
            return Task.CompletedTask;
        }
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            Toasts.Show($"Enter a valid LG {LgWhiteBalancePoints.ChannelLabel(channel ?? "")} value.", true);
            UpdateLgRgb();
            return Task.CompletedTask;
        }
        return LgRgbWriteAsync(channel ?? "", 0, value);
    }

    /// <summary>Reads the TV's white balance again.</summary>
    [RelayCommand]
    private Task LgRgbRefreshAsync()
    {
        if (DemoLgRgb) return Task.CompletedTask;
        _lgRgbPicture = null;
        _lgRgbState = "idle";
        return SyncLgRgbAsync(true);
    }

    private async Task LgRgbWriteAsync(string channel, int delta, double? absolute)
    {
        var key = LgWhiteBalancePoints.SettingKey(channel);
        if (key.Length == 0) return;
        var label = LgWhiteBalancePoints.ChannelLabel(channel);
        if (LgRgbTvBusy)
        {
            Toasts.Show("LG white-balance write is still finishing.", true);
            return;
        }
        if (IsRunningSeries) return;
        if (LgRgbTarget() is not { IsAdjustable: true } target)
        {
            Toasts.Show("Select an LG-adjustable greyscale point before changing white balance.", true);
            return;
        }
        if (!LgRgbConnected)
        {
            Toasts.Show("Connect the LG TV before changing white balance.", true);
            return;
        }
        if (!LgRgbPictureFits(target) || _lgRgbState != "ok") await SyncLgRgbAsync(true);
        if (!LgRgbPictureFits(target) || _lgRgbPicture is not { } picture || _lgRgbState != "ok")
        {
            Toasts.Show(_lgRgbError.Length > 0 ? _lgRgbError : "Unable to read LG white-balance values.", true);
            return;
        }
        if (key == "adjustingLuminance" && !LgWhiteBalancePoints.Supports(picture, key))
        {
            Toasts.Show("This LG TV does not expose per-point Brightness for manual white balance.", true);
            return;
        }
        if (LgWhiteBalancePoints.Read(picture, key, target.Index) is not { } current)
        {
            Toasts.Show($"The LG {label} table does not include {target.Label}. Refresh or reconnect the LG TV.", true);
            return;
        }
        var next = LgWhiteBalancePoints.MenuValue(absolute ?? current + delta);
        if (next == current)
        {
            UpdateLgRgb();
            return;
        }
        var settings = LgWhiteBalancePoints.BuildWrite(picture, target, channel, next);
        if (settings is null) return;
        var previous = picture;
        _lgRgbPicture = LgWhiteBalancePoints.Merge(picture, settings);
        _lgRgbState = "loading";
        _lgRgbWriting = true;
        UpdateLgRgb();
        try
        {
            if (DemoLgRgb)
            {
                await Task.Delay(350);
            }
            else if (target.IsDdc)
            {
                var scope = _lgRgbScope ?? new LgPictureScope { SignalMode = SignalToken };
                var result = await _lg!.WriteDdcWhiteBalanceAsync($"LG TV {target.Label} {label} 1D LUT adjustment", settings, scope);
                if (!result.Accepted)
                {
                    // An upload the TV took but whose session end it did not confirm still changed the LUT.
                    _lgRgbPicture = result.Upload?.WriteAccepted == true ? result.Picture : previous;
                    Toasts.Show(result.Message.Length > 0 ? result.Message : "Unable to change LG white-balance settings.", true);
                    _lgRgbState = "ok";
                    return;
                }
                _lgRgbPicture = result.Picture;
            }
            else
            {
                var scope = _lgRgbScope ?? new LgPictureScope { SignalMode = SignalToken };
                var result = await _lg!.RunAsync($"LG TV {target.Label} {label} adjustment", c => c.SetPictureSettingsAsync(settings, scope));
                if (!result.Accepted)
                {
                    _lgRgbPicture = previous;
                    var message = result.Message.Length > 0 ? result.Message : "Unable to change LG white-balance settings.";
                    Toasts.Show(message, true);
                    _lgRgbState = "ok";
                    return;
                }
            }
            _lgRgbState = "ok";
            _lgRgbError = "";
            await RedrawLgPatternAfterWriteAsync();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _lgRgbPicture = previous;
            _lgRgbState = "ok";
            Toasts.Show("Unable to reach the LG TV: " + error.Message, true);
        }
        finally
        {
            _lgRgbWriting = false;
            UpdateLgRgb();
        }
    }

    /// <summary>
    /// The TV's internal pattern keeps the picture settings it was switched on with, so after a
    /// white-balance change the patch on screen is switched off and on again to show the new values.
    /// </summary>
    private async Task RedrawLgPatternAfterWriteAsync()
    {
        try
        {
            await _generators.RedrawLgPatternAsync();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Toasts.Show("The white balance was changed, but the TV's pattern could not be redrawn: " + error.Message, true);
        }
    }

    private static JsonObject DemoLgRgbPicture(LgDdcLayout? layout = null)
    {
        if (layout is { } ddc) return LgDdcWhiteBalance.ToPicture(ddc, LgDdcOffsets.Zero(ddc), "Expert (Dark Room)");
        JsonArray Table(Func<int, int> value) => new(Enumerable.Range(0, 22).Select(i => (JsonNode?)JsonValue.Create(value(i))).ToArray());
        return new JsonObject
        {
            ["pictureMode"] = "Expert (Dark Room)",
            ["whiteBalanceMethod"] = "22",
            ["whiteBalanceRed"] = Table(i => i % 5 - 2),
            ["whiteBalanceGreen"] = Table(i => i % 3 - 1),
            ["whiteBalanceBlue"] = Table(i => 2 - i % 4),
            ["adjustingLuminance"] = Table(_ => 0),
        };
    }
}
