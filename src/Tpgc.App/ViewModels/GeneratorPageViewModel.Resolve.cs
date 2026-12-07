using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;
using Tpgc.Generators.Resolve;

namespace Tpgc.App.ViewModels;

/// <summary>A patch size choice for Resolve patches; a null size follows the software.</summary>
public sealed record ResolveSizeChoice(int? Size, string Label)
{
    public override string ToString() => Label;
}

public partial class GeneratorPageViewModel
{
    private ResolveClient? _resolve;
    private CancellationTokenSource? _resolveConnect;

    public IReadOnlyList<ResolveSizeChoice> ResolveSizes { get; } =
        [new(null, "Auto (follow the software)"), .. ResolveProtocol.PatchSizes.Select(s => new ResolveSizeChoice(s, s == 100 ? "100% (full field)" : $"{s}% window"))];

    /// <summary>Where patches come from: calibration software over Resolve (true) or TPGC itself.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PatchesFromTpgc))]
    public partial bool PatchesFromResolve { get; set; }

    /// <summary>The TPGC side of the "Patches come from" choice, for its radio button.</summary>
    public bool PatchesFromTpgc
    {
        get => !PatchesFromResolve;
        set => PatchesFromResolve = !value;
    }

    partial void OnPatchesFromResolveChanged(bool value)
    {
        if (_settings.PatchesFromResolve != value)
        {
            _settings.PatchesFromResolve = value;
            SaveResolveSettings();
        }
        // Handing control back to TPGC ends the software's session.
        if (!value && !ResolveIdle) _ = ResolveDisconnectAsync();
    }

    [ObservableProperty]
    public partial string ResolveAddress { get; set; } = "";

    [ObservableProperty]
    public partial string ResolvePortText { get; set; } = "20002";

    [ObservableProperty]
    public partial ResolveSizeChoice? ResolveSize { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResolveStateText), nameof(ResolveConnected), nameof(ResolveConnecting), nameof(ResolveIdle), nameof(ResolveDisconnectLabel))]
    [NotifyCanExecuteChangedFor(nameof(ResolveConnectCommand), nameof(ResolveDisconnectCommand))]
    public partial ResolveState ResolveState { get; set; }

    [ObservableProperty]
    public partial string ResolveDetail { get; set; } = "Not connected.";

    [ObservableProperty]
    public partial string ResolveError { get; set; } = "";

    public string ResolveStateText => ResolveState switch
    {
        ResolveState.Connected => "Connected",
        ResolveState.Connecting => "Connecting",
        _ => "Disconnected",
    };

    public bool ResolveConnected => ResolveState == ResolveState.Connected;
    public bool ResolveConnecting => ResolveState == ResolveState.Connecting;
    public bool ResolveIdle => ResolveState == ResolveState.Disconnected;
    public string ResolveDisconnectLabel => ResolveConnecting ? "Cancel" : "Disconnect";

    private void LoadResolveSettings()
    {
        ResolveAddress = _settings.ResolveAddress ?? "";
        ResolvePortText = (_settings.ResolvePort is >= 1 and <= 65535 ? _settings.ResolvePort : ResolveProtocol.DefaultPort).ToString(System.Globalization.CultureInfo.InvariantCulture);
        ResolveSize = ResolveSizes.FirstOrDefault(c => c.Size == _settings.ResolvePatchSize) ?? ResolveSizes[0];
        PatchesFromResolve = _settings.PatchesFromResolve;
    }

    partial void OnResolveSizeChanged(ResolveSizeChoice? value)
    {
        if (value is null || _settings.ResolvePatchSize == value.Size) return;
        _settings.ResolvePatchSize = value.Size;
        SaveResolveSettings();
        // Redraw the patch on screen with the new size straight away.
        if (_resolve?.LastPattern is { } last && ResolveConnected) _ = ShowResolvePatchAsync(last, CancellationToken.None);
    }

    [RelayCommand(CanExecute = nameof(ResolveIdle))]
    private async Task ResolveConnectAsync()
    {
        ResolveError = "";
        var address = ResolveAddress.Trim();
        if (address.Length == 0)
        {
            ResolveError = "Enter the address of the computer running HCFR, DisplayCAL or other Resolve-compatible software.";
            return;
        }
        if (!int.TryParse(ResolvePortText.Trim(), out var port) || port is < 1 or > 65535)
        {
            ResolveError = "The port must be a number from 1 to 65535.";
            return;
        }
        _settings.ResolveAddress = address;
        _settings.ResolvePort = port;
        SaveResolveSettings();
        if (_resolve is null)
        {
            _resolve = new ResolveClient();
            _resolve.StateChanged += state => Dispatcher.UIThread.Post(() => OnResolveClientStateChanged(state));
            _resolve.PatternReceived += (pattern, token) => Dispatcher.UIThread.InvokeAsync(() => ShowResolvePatchAsync(pattern, token));
        }
        _resolveConnect = new CancellationTokenSource();
        ResolveDetail = $"Connecting to {address}:{port}…";
        try
        {
            await _resolve.ConnectAsync(address, port, _resolveConnect.Token);
        }
        catch (OperationCanceledException)
        {
            ResolveDetail = "Connection cancelled.";
        }
        catch (Exception error)
        {
            ResolveError = error.Message;
        }
        finally
        {
            _resolveConnect.Dispose();
            _resolveConnect = null;
        }
    }

    private bool CanResolveDisconnect() => !ResolveIdle;

    /// <summary>Disconnects, or cancels a connection that has not been answered yet.</summary>
    [RelayCommand(CanExecute = nameof(CanResolveDisconnect))]
    private async Task ResolveDisconnectAsync()
    {
        _resolveConnect?.Cancel();
        if (_resolve is not null) await _resolve.DisconnectAsync();
    }

    private void OnResolveClientStateChanged(ResolveState state)
    {
        ResolveState = state;
        var client = _resolve;
        ResolveDetail = state switch
        {
            ResolveState.Connected => $"Connected to {client?.Peer}. Start the measurements in the calibration software.",
            ResolveState.Connecting => $"Connecting to {client?.Peer}…",
            _ => client?.LastError is { Length: > 0 } why ? why : "Not connected.",
        };
        if (state == ResolveState.Disconnected && client?.PatternsReceived > 0)
            ResolveDetail += $" {client.PatternsReceived} patches were shown.";
    }

    private async Task ShowResolvePatchAsync(ResolvePattern pattern, CancellationToken cancellationToken)
    {
        if (_generators.Current is null)
        {
            ResolveError = "A patch arrived but no pattern generator is running. Start one above.";
            return;
        }
        ResolveError = "";
        // The patch is drawn in the output's current mode; Resolve never switches it (as on the device itself).
        var signal = PatchSignal();
        try
        {
            // Like PGenerator, follow the bit depth the software states (an 8-bit output would round 10-bit codes).
            if (_generators.Current is PGeneratorRemoteGenerator output && ResolveProtocol.OutputBitDepth(pattern, output.CurrentConfig) is { } bits)
                await output.SetConfigAsync(new PGeneratorConfigChange { BitDepth = bits }, cancellationToken);
            var patch = ResolveProtocol.ToPatch(pattern, ResolveSize?.Size, signal);
            await _generators.ShowPatchAsync(patch, cancellationToken);
            var size = patch.WindowPercent >= 100 ? "full field" : $"{patch.WindowPercent}% window";
            ResolveDetail = $"Connected to {_resolve?.Peer}. Patch {_resolve?.PatternsReceived}: {pattern.Red}, {pattern.Green}, {pattern.Blue} ({pattern.Bits}-bit), {size}.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            ResolveError = error.Message;
        }
    }

    private void SaveResolveSettings()
    {
        try
        {
            _store?.Save(_settings);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
        {
            ResolveError = $"The settings could not be saved: {error.Message}";
        }
    }
}
