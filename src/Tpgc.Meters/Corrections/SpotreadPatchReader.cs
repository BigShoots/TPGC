using System.Text;
using Tpgc.Core.Meters;

namespace Tpgc.Meters.Corrections;

/// <summary>
/// Takes readings for a correction through spotread. A spectrometer is started with -s so each
/// reading carries its spectrum; a colorimeter is read in the base display mode it is given,
/// with no correction, so a new matrix is not stacked on another one.
/// </summary>
public sealed class SpotreadPatchReader : IPatchReader
{
    private readonly SpotreadMeter _meter;
    private readonly StringBuilder _output = new();
    private readonly object _gate = new();
    private readonly bool _spectral;

    private SpotreadPatchReader(SpotreadMeter meter, bool spectral)
    {
        _meter = meter;
        _spectral = spectral;
        _meter.OutputReceived += OnOutput;
    }

    /// <summary>The spotread arguments the meter was started with.</summary>
    public IReadOnlyList<string> Arguments => _meter.LastArguments;

    /// <summary>Starts spotread for an instrument.</summary>
    /// <param name="options">Instrument identity, locator and prompt handler.</param>
    /// <param name="displayTypeFlag">The -y value for a colorimeter: "l" or "c".</param>
    /// <param name="highResolution">Ask a spectrometer for high-resolution spectral mode (-H).</param>
    /// <param name="host">Process host, for tests; null for real processes.</param>
    /// <param name="cancellationToken">Stops the start.</param>
    public static async Task<SpotreadPatchReader> OpenAsync(
        SpotreadOptions options,
        string displayTypeFlag,
        bool highResolution,
        IProcessHost? host = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        bool spectral = options.Kind == MeterKind.Spectrometer;
        var extra = new List<string>(options.ExtraArguments);
        if (spectral)
        {
            extra.Add("-s");
            if (highResolution)
            {
                extra.Add("-H");
            }
        }

        // A correction is always made from freshly calibrated instruments (white tile or dark
        // calibration), never with -N reusing an earlier check in this session.
        var meter = new SpotreadMeter(options with { ExtraArguments = extra, CalibrationRegistry = new StartupCalibrationRegistry() }, host);
        var reader = new SpotreadPatchReader(meter, spectral);
        try
        {
            await meter.OpenAsync(new MeterSettings { DisplayType = displayTypeFlag }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return reader;
    }

    public async Task<PatchReading> ReadAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _output.Clear();
        }

        Measurement measurement = await _meter.ReadAsync(cancellationToken).ConfigureAwait(false);
        MeasuredSpectrum? spectrum = null;
        if (_spectral)
        {
            string text;
            lock (_gate)
            {
                text = TerminalTextCleaner.CleanAll(_output.ToString());
            }

            spectrum = CorrectionCreator.ParseSpotreadSpectrum(text)
                ?? throw new MeterException("The spectrophotometer did not report a spectrum for this reading.");
        }

        return new PatchReading(measurement.X, measurement.Y, measurement.Z, spectrum);
    }

    public async ValueTask DisposeAsync()
    {
        _meter.OutputReceived -= OnOutput;
        try
        {
            await _meter.CloseAsync().ConfigureAwait(false);
        }
        catch (MeterException)
        {
        }

        await _meter.DisposeAsync().ConfigureAwait(false);
    }

    private void OnOutput(string text)
    {
        lock (_gate)
        {
            _output.Append(text);
        }
    }
}
