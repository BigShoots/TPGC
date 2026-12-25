using System.Globalization;
using System.Text;
using System.Text.Json;
using Tpgc.Core.Patterns;

namespace Tpgc.Generators.PGenerator;

/// <summary>
/// Shows patches on a PGenerator elsewhere on the network through the device's HTTP
/// interface, so a Raspberry Pi can stay the pattern source while this application runs
/// the calibration.
/// </summary>
/// <remarks>
/// The device needs no login. It refuses state-changing requests that carry an Origin
/// header naming another host, so none is sent. Requests used here:
/// <list type="bullet">
/// <item><c>GET /api/ping</c> answers <c>{"ok":1,"ui_build":"..."}</c>.</item>
/// <item><c>GET /api/info</c> answers host name, version, resolution and board.</item>
/// <item><c>GET /api/config</c> answers every setting as a flat object of strings.</item>
/// <item><c>POST /api/config</c> takes a flat object of settings and answers
/// <c>{"status":"ok","restart":true,"restart_id":"..."}</c>.</item>
/// <item><c>GET /api/restart/status?id=...</c> answers the progress of that restart:
/// <c>pending</c>, <c>starting</c>, <c>ready</c> or <c>error</c>.</item>
/// <item><c>POST /api/pattern</c> takes the pattern and answers
/// <c>{"status":"ok","pattern":"patch"}</c> once the renderer has been given it.</item>
/// <item><c>GET /api/modes</c> answers the output modes of the connected display.</item>
/// </list>
/// </remarks>
public sealed class PGeneratorRemoteGenerator : IPatternGenerator
{
    private const GeneratorCapabilities AllCapabilities =
        GeneratorCapabilities.WindowSize | GeneratorCapabilities.ConstantApl |
        GeneratorCapabilities.Hdr10 | GeneratorCapabilities.Hlg | GeneratorCapabilities.DolbyVision |
        GeneratorCapabilities.SignalSwitching | GeneratorCapabilities.TenBit | GeneratorCapabilities.TwelveBit |
        GeneratorCapabilities.Images | GeneratorCapabilities.Video |
        GeneratorCapabilities.HdrMetadata | GeneratorCapabilities.OutputFormat;

    private readonly PGeneratorRemoteOptions _options;
    private readonly HttpClient _http;
    private readonly string _where;
    private PGeneratorConfig? _config;
    private IReadOnlyList<PGeneratorDisplayMode> _modes = [];
    private bool _disposed;

    /// <summary>Creates a generator for the device named in <paramref name="options"/>.</summary>
    /// <param name="options">Where the device is and how long to wait for it.</param>
    /// <param name="handler">Optional HTTP handler, for callers that supply their own transport.</param>
    public PGeneratorRemoteGenerator(PGeneratorRemoteOptions options, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Host))
            throw new ArgumentException("A host name or IP address is required.", nameof(options));
        _options = options;
        var host = options.Host.Trim();
        var uriHost = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        _where = options.Port == 80 ? host : $"{host}:{options.Port}";
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = new Uri($"http://{uriHost}:{options.Port}/");
        _http.Timeout = Timeout.InfiniteTimeSpan;
        Info = new GeneratorInfo("pgenerator-remote", $"PGenerator ({_where})", AllCapabilities);
    }

    /// <inheritdoc />
    public GeneratorInfo Info { get; private set; }

    /// <inheritdoc />
    public bool IsConnected { get; private set; }

    /// <summary>What the device reported about itself when it was connected; empty before that.</summary>
    public PGeneratorDeviceInfo? Device { get; private set; }

    /// <summary>The signal settings last read from the device; empty before connecting.</summary>
    public PGeneratorConfig? CurrentConfig => _config;

    /// <summary>Raised after a readback changes the signal, range, or depth used to build patches.</summary>
    public event Action? PatchFormatChanged;

    /// <summary>
    /// Checks that the device answers, then reads its identity and its signal settings.
    /// </summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IsConnected = false;
        var ping = await SendAsync(HttpMethod.Get, "api/ping", null, "checking that it is running", cancellationToken).ConfigureAwait(false);
        if (!IsTruthy(ping, "ok"))
            throw new PatternGeneratorException($"The device at {_where} answered, but not like a PGenerator. Check the address.");

        Device = await ReadDeviceAsync(Text(ping, "ui_build"), cancellationToken).ConfigureAwait(false);
        _config = await ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        var label = Device.Hostname.Length > 0 ? Device.Hostname : "PGenerator";
        Info = Info with { DisplayName = $"{label} ({_where})" };
        IsConnected = true;
    }

    /// <summary>Fetches current interface addresses without restarting the renderer or changing the output.</summary>
    public async Task RefreshDeviceAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConnected) throw new PatternGeneratorException("Connect to the PGenerator first.");
        Device = await ReadDeviceAsync(Device?.UiBuild ?? "", cancellationToken).ConfigureAwait(false);
    }

    private async Task<PGeneratorDeviceInfo> ReadDeviceAsync(string build, CancellationToken cancellationToken)
    {
        var info = await SendAsync(HttpMethod.Get, "api/info", null, "reading the device information", cancellationToken).ConfigureAwait(false);
        var model = info.ValueKind == JsonValueKind.Object && info.TryGetProperty("hdmi_port", out var port) ? Text(port, "board") : "";
        var addresses = new Dictionary<string, string>();
        if (info.ValueKind == JsonValueKind.Object && info.TryGetProperty("interfaces", out var interfaces)
            && interfaces.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in interfaces.EnumerateObject())
            {
                if (entry.Name == "lo" || entry.Value.ValueKind != JsonValueKind.String) continue;
                var value = entry.Value.GetString()?.Trim();
                if (!string.IsNullOrEmpty(value)) addresses[entry.Name] = value;
            }
        }
        return new PGeneratorDeviceInfo(Text(info, "hostname"), Text(info, "version"), model, Text(info, "resolution"), build)
        {
            Interfaces = addresses,
            Ethernet = Text(info, "ethernet"),
        };
    }

    /// <summary>The web page of the device, where its updates are installed.</summary>
    public Uri WebPage => _http.BaseAddress!;

    /// <summary>
    /// Runs the device's own update check (it asks the release server, which can take up to half a
    /// minute). Null when the check fails or the device does not offer one; this only reads, it never
    /// installs anything.
    /// </summary>
    public async Task<PGeneratorUpdateInfo?> CheckUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            using var response = await _http.GetAsync("api/update/check", limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "status") != "ok") return null;
            var published = Text(root, "published");
            if (published.Length >= 10) published = published[..10];
            return new PGeneratorUpdateInfo(Text(root, "current"), Text(root, "latest"), IsTruthy(root, "update_available"), published);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>Address the device is reached at, for messages.</summary>
    public string Where => _where;

    /// <summary>
    /// Asks the device whether it is running, with a short timeout of its own. True when it answers like
    /// a PGenerator; false when it does not answer or answers with an error. Never throws for those.
    /// </summary>
    public async Task<bool> PingAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (_disposed) return false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            using var response = await _http.GetAsync("api/ping", limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            var text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            return IsTruthy(document.RootElement, "ok");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Shows a patch. The code values are rounded to whole numbers, because the device
    /// accepts whole code values only. The device answers after it has handed the patch to
    /// its renderer. The signal mode of the patch tells the device how to treat the code
    /// values; it does not switch the output. Use <see cref="SetSignalModeAsync"/> for that.
    /// </summary>
    public async Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        EnsureConnected();
        var body = BuildPatchBody(patch, _options.TransportRange ?? _config?.Range ?? patch.Range);
        var reply = await SendPatchAsync(body, cancellationToken).ConfigureAwait(false);
        ThrowIfRefused(reply, "show the patch");
        var shown = Text(reply, "pattern");
        if (shown != "patch")
        {
            throw new PatternGeneratorException(
                $"The PGenerator at {_where} showed its idle pattern instead of the patch, because a measurement was stopped on the device. Send the patch again.");
        }
    }

    // Showing the same patch twice is harmless, so a device that drops off the network for a moment is tried again.
    private async Task<JsonElement> SendPatchAsync(string body, CancellationToken cancellationToken)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var wait = TimeSpan.FromMilliseconds(500); ; wait = TimeSpan.FromSeconds(Math.Min(5, wait.TotalSeconds * 2)))
        {
            try
            {
                return await SendAsync(HttpMethod.Post, "api/pattern", body, "showing a patch", cancellationToken).ConfigureAwait(false);
            }
            catch (PatternGeneratorException lost) when (lost.InnerException is HttpRequestException or IOException or OperationCanceledException
                && clock.Elapsed + wait < _options.PatchRetryTime)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Removes the patch: the device goes back to its idle picture (black).</summary>
    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var reply = await SendAsync(HttpMethod.Post, "api/pattern", "{\"name\":\"stop\"}", "clearing the pattern", cancellationToken).ConfigureAwait(false);
        ThrowIfRefused(reply, "clear the pattern");
    }

    /// <summary>
    /// Shows one of the device's built-in patterns by name, for example <c>white_clipping</c>,
    /// <c>black_clipping</c>, <c>color_bars</c>, <c>gray_ramp</c> or <c>overscan</c>.
    /// </summary>
    /// <param name="name">Pattern name: letters, digits, spaces, underscores and hyphens.</param>
    /// <param name="signal">Signal mode the pattern is drawn for; empty to use the device's current mode.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task ShowNamedPatternAsync(string name, SignalMode? signal = null, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        if (string.IsNullOrEmpty(name) || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or ' ' or '-')))
            throw new PatternGeneratorException($"\"{name}\" is not a valid PGenerator pattern name.");
        var body = new StringBuilder("{\"name\":\"").Append(name).Append('"');
        if (signal is { } mode) body.Append(",\"signal_mode\":\"").Append(SignalModeToken(mode)).Append('"');
        body.Append('}');
        var reply = await SendAsync(HttpMethod.Post, "api/pattern", body.ToString(), $"showing the pattern {name}", cancellationToken, _options.DiagnosticTimeout).ConfigureAwait(false);
        ThrowIfRefused(reply, $"show the pattern {name}");
    }

    /// <summary>Size of each upload chunk, as the device's web interface sends them.</summary>
    public const int DiagnosticChunkBytes = 192 * 1024;

    private static string KindToken(DiagnosticAssetKind kind) => kind == DiagnosticAssetKind.Video ? "video" : "image";

    /// <summary>The diagnostic images or videos stored on the device.</summary>
    public async Task<IReadOnlyList<string>> ListDiagnosticFilesAsync(DiagnosticAssetKind kind, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var reply = await SendAsync(HttpMethod.Get, "api/diagnostic/" + KindToken(kind) + "s", null, "listing its diagnostic files", cancellationToken).ConfigureAwait(false);
        if (reply.ValueKind != JsonValueKind.Object || !reply.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return [];
        return files.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(f => f.GetString()!).ToList();
    }

    /// <summary>
    /// Stores a diagnostic image or video on the device, in 192 KiB chunks. Returns the name the
    /// device stored it under. <paramref name="progress"/> gets the fraction sent (0 to 1).
    /// </summary>
    public async Task<string> UploadDiagnosticFileAsync(DiagnosticAssetKind kind, string fileName, byte[] data, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        if (data.Length == 0) throw new PatternGeneratorException("The file is empty.");
        if (data.Length > DiagnosticAssets.MaxBytes(kind)) throw new PatternGeneratorException($"{fileName} is larger than the device accepts.");
        var name = DiagnosticAssets.SafeFileName(fileName, kind);
        var uploadId = KindToken(kind) + "_" + Guid.NewGuid().ToString("N")[..12];
        var stored = name;
        for (var offset = 0; offset < data.Length; offset += DiagnosticChunkBytes)
        {
            var length = Math.Min(DiagnosticChunkBytes, data.Length - offset);
            var final = offset + length >= data.Length;
            var body = new StringBuilder(length * 4 / 3 + 200)
                .Append("{\"kind\":\"").Append(KindToken(kind))
                .Append("\",\"upload_id\":\"").Append(uploadId)
                .Append("\",\"filename\":\"").Append(name)
                .Append(CultureInfo.InvariantCulture, $"\",\"offset\":{offset},\"total_size\":{data.Length},\"is_final\":{(final ? "true" : "false")}")
                .Append(",\"content\":\"").Append(Convert.ToBase64String(data, offset, length)).Append("\"}");
            var reply = await SendAsync(HttpMethod.Post, "api/diagnostic/upload", body.ToString(), $"uploading {name}", cancellationToken).ConfigureAwait(false);
            ThrowIfRefused(reply, $"store {name}");
            if (Text(reply, "filename") is { Length: > 0 } saved) stored = saved;
            progress?.Report((double)(offset + length) / data.Length);
        }
        return stored;
    }

    /// <summary>
    /// Sends the frame sequence the device plays for a stored diagnostic video (PNG frames, at most
    /// <see cref="DiagnosticAssets.SequenceMaxFrames"/>). <paramref name="progress"/> gets the fraction sent.
    /// </summary>
    public async Task UploadVideoFramesAsync(string videoFileName, IReadOnlyList<byte[]> frames, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        if (frames.Count == 0 || frames.Count > DiagnosticAssets.SequenceMaxFrames)
            throw new PatternGeneratorException($"A video needs 1 to {DiagnosticAssets.SequenceMaxFrames} frames.");
        var uploadId = "diagseq_" + Guid.NewGuid().ToString("N")[..12];
        for (var i = 0; i < frames.Count; i++)
        {
            var body = new StringBuilder(frames[i].Length * 4 / 3 + 200)
                .Append("{\"upload_id\":\"").Append(uploadId)
                .Append("\",\"video_filename\":\"").Append(videoFileName)
                .Append(CultureInfo.InvariantCulture, $"\",\"frame_index\":{i},\"frame_total\":{frames.Count}")
                .Append(",\"content\":\"").Append(Convert.ToBase64String(frames[i])).Append("\"}");
            var reply = await SendAsync(HttpMethod.Post, "api/diagnostic/video-sequence", body.ToString(), $"sending the frames of {videoFileName}", cancellationToken).ConfigureAwait(false);
            ThrowIfRefused(reply, $"store the frames of {videoFileName}");
            progress?.Report((i + 1.0) / frames.Count);
        }
    }

    /// <summary>Deletes a stored diagnostic image or video (and the frames of a video).</summary>
    public async Task DeleteDiagnosticFileAsync(DiagnosticAssetKind kind, string fileName, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var body = "{\"kind\":\"" + KindToken(kind) + "\",\"filename\":\"" + DiagnosticAssets.SafeFileName(fileName, kind) + "\"}";
        var reply = await SendAsync(HttpMethod.Post, "api/diagnostic/delete", body, $"deleting {fileName}", cancellationToken).ConfigureAwait(false);
        ThrowIfRefused(reply, $"delete {fileName}");
    }

    /// <summary>Shows a stored diagnostic image or video full screen.</summary>
    public async Task ShowDiagnosticFileAsync(DiagnosticAssetKind kind, string fileName, SignalMode? signal = null, double? maxLuminance = null, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var body = new StringBuilder("{\"name\":\"").Append(kind == DiagnosticAssetKind.Video ? "uploaded_diag_video" : "uploaded_diag_image")
            .Append("\",\"filename\":\"").Append(DiagnosticAssets.SafeFileName(fileName, kind)).Append('"');
        if (signal is { } mode) body.Append(",\"signal_mode\":\"").Append(SignalModeToken(mode)).Append('"');
        if (maxLuminance is { } peak) body.Append(",\"max_luma\":\"").Append(peak.ToString("0.####", CultureInfo.InvariantCulture)).Append('"');
        body.Append('}');
        var reply = await SendAsync(HttpMethod.Post, "api/pattern", body.ToString(), $"showing {fileName}", cancellationToken, _options.DiagnosticTimeout).ConfigureAwait(false);
        ThrowIfRefused(reply, $"show {fileName}");
    }

    /// <summary>Reads the device's signal settings.</summary>
    public async Task<PGeneratorConfig> GetConfigAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var previous = _config;
        var current = await ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        _config = current;
        if (previous is not null &&
            ((previous.Signal, previous.Range, previous.BitDepth) != (current.Signal, current.Range, current.BitDepth)
             || (current.Signal == SignalMode.DolbyVision &&
                 previous.Raw.GetValueOrDefault("dv_map_mode") != current.Raw.GetValueOrDefault("dv_map_mode"))))
        {
            PatchFormatChanged?.Invoke();
        }
        return current;
    }

    /// <summary>
    /// Changes signal settings on the device. When the change restarts the device's
    /// renderer (signal mode, bit depth, colour format, range, HDR metadata and output mode
    /// all do), this waits until the device reports the renderer is running again.
    /// </summary>
    /// <returns>The settings as the device reports them after the change.</returns>
    public async Task<PGeneratorConfig> SetConfigAsync(PGeneratorConfigChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var values = change.ToWireValues();
        if (values.Count == 0) return await GetConfigAsync(cancellationToken).ConfigureAwait(false);

        var body = new StringBuilder("{");
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0) body.Append(',');
            body.Append('"').Append(values[i].Key).Append("\":\"").Append(values[i].Value).Append('"');
        }
        body.Append('}');

        var reply = await SendAsync(HttpMethod.Post, "api/config", body.ToString(), "changing the signal settings", cancellationToken).ConfigureAwait(false);
        ThrowIfRefused(reply, "change the signal settings");
        if (IsTruthy(reply, "restart"))
            await WaitForRendererAsync(Text(reply, "restart_id"), cancellationToken).ConfigureAwait(false);
        return await GetConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Switches the output between SDR, HDR10, HLG and Dolby Vision and waits for the
    /// device's renderer to restart.
    /// </summary>
    public Task<PGeneratorConfig> SetSignalModeAsync(SignalMode signal, CancellationToken cancellationToken = default) =>
        SetConfigAsync(new PGeneratorConfigChange { Signal = signal }, cancellationToken);

    /// <summary>
    /// Switches the output to <paramref name="signal"/> when it is in another mode, because the device
    /// shows every patch in the mode its output is in. Returns true when the output was switched.
    /// </summary>
    public async Task<bool> EnsureSignalModeAsync(SignalMode signal, CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var config = _config ?? await GetConfigAsync(cancellationToken).ConfigureAwait(false);
        if (config.Signal == signal) return false;
        await SetSignalModeAsync(signal, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Restarts the device's pattern renderer (POST /api/restart) and waits until it answers again. Used after
    /// an LG picture-mode switch, which resets the TV's HDMI link and can leave an older renderer showing the old frame.
    /// </summary>
    public async Task RestartRendererAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var reply = await SendAsync(HttpMethod.Post, "api/restart", "{}", "restarting the pattern renderer", cancellationToken).ConfigureAwait(false);
        ThrowIfRefused(reply, "restart the pattern renderer");
        await WaitForRendererAsync(Text(reply, "restart_id"), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads what the display connected to the device accepts, from its EDID.</summary>
    public async Task<PGeneratorCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var reply = await SendAsync(HttpMethod.Get, "api/capabilities", null, "reading what the display accepts", cancellationToken).ConfigureAwait(false);
        return PGeneratorCapabilities.FromJson(reply);
    }

    /// <summary>Lists the output modes of the display connected to the device.</summary>
    public async Task<IReadOnlyList<PGeneratorDisplayMode>> GetModesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var reply = await SendAsync(HttpMethod.Get, "api/modes", null, "reading the display modes", cancellationToken).ConfigureAwait(false);
        var modes = new List<PGeneratorDisplayMode>();
        if (reply.ValueKind != JsonValueKind.Array) return modes;
        foreach (var item in reply.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            _ = int.TryParse(Text(item, "idx"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index);
            _ = double.TryParse(Text(item, "refresh"), NumberStyles.Float, CultureInfo.InvariantCulture, out var refresh);
            _ = int.TryParse(Text(item, "clock"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var clock);
            modes.Add(new PGeneratorDisplayMode(index, Text(item, "resolution"), refresh, clock, Text(item, "flags")));
        }
        _modes = modes;
        return modes;
    }

    /// <summary>
    /// The refresh rate of the output mode in use, in Hz, or null when the device does not say which mode
    /// that is. Uses the settings and mode list last read, reading them first when there are none.
    /// </summary>
    public async Task<double?> GetActiveRefreshAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected();
        var config = _config ?? await GetConfigAsync(cancellationToken).ConfigureAwait(false);
        var modes = _modes.Count > 0 ? _modes : await GetModesAsync(cancellationToken).ConfigureAwait(false);
        return ActiveMode(modes, config.ModeIndex)?.RefreshHz is > 0 and var hz ? hz : null;
    }

    /// <summary>The mode numbered <paramref name="modeIndex"/> in <paramref name="modes"/>, or null.</summary>
    public static PGeneratorDisplayMode? ActiveMode(IReadOnlyList<PGeneratorDisplayMode> modes, int? modeIndex)
    {
        ArgumentNullException.ThrowIfNull(modes);
        return modeIndex is { } index ? modes.FirstOrDefault(m => m.Index == index) : null;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            IsConnected = false;
            _http.Dispose();
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>The name the device uses for a signal mode: sdr, hdr10, hlg or dv.</summary>
    public static string SignalModeToken(SignalMode signal) => signal switch
    {
        SignalMode.Sdr => "sdr",
        SignalMode.Hdr10 => "hdr10",
        SignalMode.Hlg => "hlg",
        SignalMode.DolbyVision => "dv",
        _ => throw new PatternGeneratorException($"Signal mode {signal} is not supported by PGenerator."),
    };

    /// <summary>
    /// The size value the device expects: 1 to 100 is the window area in percent, and
    /// 101 to 998 is a 10% window on a background that gives an average picture level of
    /// the value minus 100.
    /// </summary>
    /// <remarks>
    /// The device's pattern API carries no background colour: its only surround is the grey of the
    /// constant-APL code. A <see cref="PatchRequest.Background"/> on a 10% window (or a constant-APL
    /// patch) is therefore sent as the APL that makes the device draw the background's luma-weighted
    /// grey (in whole APL percent, so about 1% of the range). Any colour tint is lost, and on other
    /// window sizes the background is not drawn (the window sits on black).
    /// </remarks>
    public static int PatchSize(PatchRequest patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        if (PatchBackground.Visible(patch) is { } background
            && (patch.AplPercent is not null || patch.WindowPercent == PatchBackground.SurroundWindowPercent))
        {
            var surround = (int)Math.Round(PatchBackground.SurroundAplPercent(patch, background), MidpointRounding.AwayFromZero);
            return surround <= 0 ? PatchBackground.SurroundWindowPercent : 100 + Math.Min(surround, 100);
        }
        if (patch.AplPercent is { } apl)
        {
            // An average picture level of zero is a 10% window on black.
            return apl <= 0 ? 10 : 100 + Math.Min(apl, 100);
        }
        return Math.Clamp(patch.WindowPercent, 1, 100);
    }

    /// <summary>Builds the request body for a patch.</summary>
    /// <param name="patch">The patch to show.</param>
    /// <param name="transportRange">Quantisation range the HDMI output should use while the patch is shown.</param>
    public static string BuildPatchBody(PatchRequest patch, SignalRange transportRange)
    {
        ArgumentNullException.ThrowIfNull(patch);
        var inputMax = patch.InputMax > 0 ? patch.InputMax : 255;
        int Code(double value) => double.IsNaN(value) ? 0 : (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, inputMax);
        static string RangeCode(SignalRange range) => range == SignalRange.Limited ? "1" : "2";

        var body = new StringBuilder(200);
        body.Append("{\"name\":\"patch\"");
        body.Append(CultureInfo.InvariantCulture, $",\"r\":{Code(patch.R)},\"g\":{Code(patch.G)},\"b\":{Code(patch.B)}");
        body.Append(CultureInfo.InvariantCulture, $",\"size\":{PatchSize(patch)},\"input_max\":{inputMax}");
        body.Append(",\"signal_mode\":\"").Append(SignalModeToken(patch.Signal)).Append('"');
        if (patch.Signal != SignalMode.Sdr)
        {
            var maxLuma = Math.Clamp(double.IsNaN(patch.MaxLuminance) ? 1000 : patch.MaxLuminance, 1, 10000);
            body.Append(",\"max_luma\":").Append(maxLuma.ToString("0.####", CultureInfo.InvariantCulture));
        }
        body.Append(",\"signal_range\":\"").Append(RangeCode(patch.Range)).Append('"');
        body.Append(",\"transport_signal_range\":\"").Append(RangeCode(transportRange)).Append('"');
        // A measurement stopped on the device makes it swap later patches for its idle
        // picture unless the request states it is a new, deliberate patch.
        body.Append(",\"allow_after_stop\":true}");
        return body.ToString();
    }

    private void EnsureConnected()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsConnected)
            throw new PatternGeneratorException($"Not connected to the PGenerator at {_where}. Connect to it first.");
    }

    private async Task<PGeneratorConfig> ReadConfigAsync(CancellationToken cancellationToken)
    {
        var reply = await SendAsync(HttpMethod.Get, "api/config", null, "reading the signal settings", cancellationToken).ConfigureAwait(false);
        if (reply.ValueKind != JsonValueKind.Object)
            throw new PatternGeneratorException($"The PGenerator at {_where} sent signal settings this application cannot read. Update the device software.");
        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in reply.EnumerateObject())
        {
            raw[property.Name] = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString() ?? ""
                : property.Value.GetRawText();
        }
        return PGeneratorConfig.FromRaw(raw);
    }

    private async Task WaitForRendererAsync(string restartId, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        var deadline = started + _options.RendererRestartTimeout;
        var lastState = "pending";
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? failure = null;
            try
            {
                if (restartId.Length > 0)
                {
                    var status = await SendAsync(HttpMethod.Get, "api/restart/status?id=" + Uri.EscapeDataString(restartId), null,
                        "waiting for the renderer to restart", cancellationToken).ConfigureAwait(false);
                    lastState = Text(status, "state");
                    if (lastState == "ready") return;
                    if (lastState == "error" || Text(status, "status") == "error")
                    {
                        var message = Text(status, "message");
                        failure = $"The PGenerator at {_where} could not restart its renderer after the settings change: " +
                                  (message.Length > 0 ? message : "no reason was given.") +
                                  " Check the HDMI connection and apply the settings again.";
                    }
                }
                else
                {
                    // Older device software gives no restart identifier: let the restart
                    // begin, then wait until the device answers again.
                    if (DateTime.UtcNow - started >= TimeSpan.FromSeconds(2))
                    {
                        var ping = await SendAsync(HttpMethod.Get, "api/ping", null, "waiting for the renderer to restart", cancellationToken).ConfigureAwait(false);
                        if (IsTruthy(ping, "ok")) return;
                    }
                }
            }
            catch (PatternGeneratorException)
            {
                // The device can be briefly unreachable while it restarts; keep waiting.
            }
            if (failure is not null) throw new PatternGeneratorException(failure);

            if (DateTime.UtcNow >= deadline)
            {
                throw new PatternGeneratorException(
                    $"The PGenerator at {_where} did not finish restarting its renderer within {_options.RendererRestartTimeout.TotalSeconds:0} seconds (last state: {lastState}). " +
                    "Check that the display is on and connected, then apply the settings again.");
            }
            await Task.Delay(_options.RestartPollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private void ThrowIfRefused(JsonElement reply, string action)
    {
        if (Text(reply, "status") == "ok") return;
        var message = Text(reply, "message");
        throw new PatternGeneratorException(message.Length > 0
            ? $"The PGenerator at {_where} could not {action}: {message}"
            : $"The PGenerator at {_where} could not {action} and gave no reason. Check the device's web page for its state.");
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, string? body, string doing, CancellationToken cancellationToken, TimeSpan? diagnosticTimeout = null)
    {
        var limit = diagnosticTimeout ?? _options.RequestTimeout;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                // The device asks for this header on its most sensitive writes; sending it
                // on every write keeps this client on the right side of that check.
                request.Headers.TryAddWithoutValidation("X-PGenerator-Write", "1");
            }
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            JsonElement? json = null;
            try
            {
                using var document = JsonDocument.Parse(text);
                json = document.RootElement.Clone();
            }
            catch (JsonException)
            {
            }

            if (!response.IsSuccessStatusCode)
            {
                var message = json is { } element ? Text(element, "message") : "";
                throw new PatternGeneratorException(
                    $"The PGenerator at {_where} refused the request while {doing} (HTTP {(int)response.StatusCode}" +
                    (message.Length > 0 ? $": {message}" : "") + ").");
            }
            if (json is null)
            {
                throw new PatternGeneratorException(
                    $"The device at {_where} sent an answer this application cannot read while {doing}. Check that the address belongs to a PGenerator.");
            }
            return json.Value;
        }
        catch (OperationCanceledException late) when (!cancellationToken.IsCancellationRequested)
        {
            if (diagnosticTimeout.HasValue)
                throw new DiagnosticTimeoutException($"The PGenerator did not reply within {limit.TotalSeconds:0.#} seconds. The pattern may still appear. Use Stop to clear it.");
            throw new PatternGeneratorException(
                $"The PGenerator at {_where} did not answer within {limit.TotalSeconds:0.#} seconds while {doing}. " +
                "Check that it is switched on and on the same network.", late);
        }
        catch (HttpRequestException ex)
        {
            throw new PatternGeneratorException(
                $"Could not reach the PGenerator at {_where} while {doing} ({ex.Message}). Check the address and that the device is switched on and on the same network.", ex);
        }
        catch (IOException ex)
        {
            throw new PatternGeneratorException(
                $"The connection to the PGenerator at {_where} was lost while {doing} ({ex.Message}). Check the network and try again.", ex);
        }
    }

    private static string Text(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => "",
        };
    }

    private static bool IsTruthy(JsonElement element, string name) => Text(element, name) is "1" or "true";
}
