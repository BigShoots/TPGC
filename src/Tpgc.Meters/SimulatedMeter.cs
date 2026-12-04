using System.Diagnostics;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Meters;

/// <summary>How a <see cref="SimulatedMeter"/> behaves.</summary>
public sealed record SimulatedMeterOptions
{
    /// <summary>How long each reading takes.</summary>
    public TimeSpan ReadDelay { get; init; } = TimeSpan.Zero;

    /// <summary>How long opening the meter takes.</summary>
    public TimeSpan OpenDelay { get; init; } = TimeSpan.Zero;

    /// <summary>Standard deviation of the gain error applied to the whole reading, as a fraction (0.0035 is 0.35%).</summary>
    public double RelativeNoise { get; init; }

    /// <summary>Extra gain error near black: this value divided by (1 + Y) is added to <see cref="RelativeNoise"/>.</summary>
    public double LowLightNoise { get; init; }

    /// <summary>Standard deviation of the error added to each of X, Y and Z, in cd/m².</summary>
    public double AbsoluteNoise { get; init; }

    /// <summary>Standard deviation of the error added to chromaticity x and y.</summary>
    public double ChromaticityNoise { get; init; }

    /// <summary>Seed for the noise, or null for a different sequence every run.</summary>
    public int? Seed { get; init; }

    /// <summary>What the meter reports about itself.</summary>
    public MeterInfo Info { get; init; } = new("Simulated Meter", MeterKind.Colorimeter, "SIM-0001");

    /// <summary>No noise and no delay: every reading is exactly what the display model returns.</summary>
    public static SimulatedMeterOptions Exact { get; } = new();

    /// <summary>Noise and timing like a real colorimeter on a real panel.</summary>
    public static SimulatedMeterOptions Realistic { get; } = new()
    {
        ReadDelay = TimeSpan.FromMilliseconds(600),
        OpenDelay = TimeSpan.FromMilliseconds(800),
        RelativeNoise = 0.0035,
        LowLightNoise = 0.004,
        AbsoluteNoise = 0.0015,
        ChromaticityNoise = 0.0006,
    };
}

/// <summary>
/// A meter with no hardware behind it. Each reading asks a display model what the patch
/// now on screen would measure, then adds optional noise and delay. Used for the demo mode
/// and for tests.
/// </summary>
public sealed class SimulatedMeter : IMeter
{
    private readonly Func<PatchRequest?> _currentPatch;
    private readonly Func<PatchRequest?, Measurement> _display;
    private readonly SimulatedMeterOptions _options;
    private readonly Random _random;
    private readonly SemaphoreSlim _operation = new(1, 1);
    private CancellationTokenSource? _session;
    private volatile bool _open;

    /// <summary>Creates a simulated meter.</summary>
    /// <param name="currentPatch">Returns the patch now on screen, or null when nothing is shown.</param>
    /// <param name="display">Returns the XYZ a patch would measure; Y is in cd/m². Null uses <see cref="SimulatedDisplay.Measure"/>.</param>
    /// <param name="options">Noise and timing, or null for an exact meter.</param>
    public SimulatedMeter(
        Func<PatchRequest?> currentPatch,
        Func<PatchRequest?, Measurement>? display = null,
        SimulatedMeterOptions? options = null)
    {
        _currentPatch = currentPatch ?? throw new ArgumentNullException(nameof(currentPatch));
        _display = display ?? SimulatedDisplay.Measure;
        _options = options ?? SimulatedMeterOptions.Exact;
        _random = _options.Seed is { } seed ? new Random(seed) : new Random();
    }

    /// <inheritdoc />
    public MeterInfo? Info => _open ? _options.Info : null;

    /// <inheritdoc />
    public bool IsOpen => _open;

    /// <summary>The settings the meter was opened with. They do not change the readings.</summary>
    public MeterSettings? Settings { get; private set; }

    /// <summary>How many readings have been taken since the meter was created.</summary>
    public int ReadCount { get; private set; }

    /// <inheritdoc />
    public async Task OpenAsync(MeterSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_open)
            {
                throw new MeterException("The meter is already open.");
            }

            if (_options.OpenDelay > TimeSpan.Zero)
            {
                await Task.Delay(_options.OpenDelay, cancellationToken).ConfigureAwait(false);
            }

            _session = new CancellationTokenSource();
            Settings = settings;
            _open = true;
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <inheritdoc />
    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        _open = false;
        CancellationTokenSource? session = _session;
        if (session is not null)
        {
            try
            {
                session.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (ReferenceEquals(_session, session))
            {
                _session = null;
            }

            session?.Dispose();
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Measurement> ReadAsync(CancellationToken cancellationToken = default)
    {
        await _operation.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CancellationTokenSource? session = _session;
            if (!_open || session is null)
            {
                throw new MeterException("The meter is not open.");
            }

            var clock = Stopwatch.StartNew();
            if (_options.ReadDelay > TimeSpan.Zero)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Token);
                try
                {
                    await Task.Delay(_options.ReadDelay, linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new MeterException("The meter was closed while it was reading.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            Measurement ideal = _display(_currentPatch())
                ?? throw new MeterException("The simulated display returned no reading.");
            (double X, double Y, double Z) = AddNoise(ideal.X, ideal.Y, ideal.Z);
            ReadCount++;
            return new Measurement(X, Y, Z) { Duration = clock.Elapsed };
        }
        finally
        {
            _operation.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
    }

    private (double X, double Y, double Z) AddNoise(double X, double Y, double Z)
    {
        bool noisy = _options.RelativeNoise > 0 || _options.LowLightNoise > 0
            || _options.AbsoluteNoise > 0 || _options.ChromaticityNoise > 0;
        if (!noisy)
        {
            return (X, Y, Z);
        }

        double relative = _options.RelativeNoise + (_options.LowLightNoise / (1.0 + Math.Max(0.0, Y)));
        double gain = Math.Max(0.7, 1.0 + Gauss(relative));
        X = Math.Max(0.0, (X * gain) + Gauss(_options.AbsoluteNoise));
        Y = Math.Max(0.0, (Y * gain) + Gauss(_options.AbsoluteNoise));
        Z = Math.Max(0.0, (Z * gain) + Gauss(_options.AbsoluteNoise));

        double sum = X + Y + Z;
        if (_options.ChromaticityNoise > 0 && sum > 1e-9 && Y > 0)
        {
            double x = Math.Max(0.001, (X / sum) + Gauss(_options.ChromaticityNoise));
            double y = Math.Max(0.001, (Y / sum) + Gauss(_options.ChromaticityNoise));
            X = x * Y / y;
            Z = Math.Max(0.0, (1.0 - x - y) * Y / y);
        }

        return (X, Y, Z);
    }

    private double Gauss(double sigma)
    {
        if (sigma <= 0)
        {
            return 0.0;
        }

        double u1 = Math.Max(_random.NextDouble(), 1e-9);
        double u2 = _random.NextDouble();
        return sigma * Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}

/// <summary>
/// A deliberately imperfect display for the simulated meter: a slightly warm white point,
/// a different gamma on each channel, primaries a little off target, a raised black level
/// and, in HDR, a panel that rolls off below the signal's peak. Charts and colour errors
/// made from it look like those of a real uncalibrated panel.
/// </summary>
public static class SimulatedDisplay
{
    private const double SdrPeak = 224.0;
    private const double SdrBlack = 0.115;
    private const double HdrPeak = 772.0;
    private const double HdrBlack = 0.006;

    private static readonly double[] Gain = [1.020, 1.000, 0.958];
    private static readonly double[] Gamma = [2.34, 2.42, 2.27];

    // Panel primaries: SDR slightly off Rec.709; HDR close to P3 inside the BT.2020 container.
    private static readonly double[,] SdrMatrix = RgbToXyz(0.646, 0.332, 0.292, 0.612, 0.155, 0.061, 0.3160, 0.3295);
    private static readonly double[,] HdrMatrix = RgbToXyz(0.674, 0.316, 0.272, 0.677, 0.150, 0.055, 0.3155, 0.3300);

    /// <summary>Returns what the simulated panel would measure for a patch. No patch measures as panel black.</summary>
    public static Measurement Measure(PatchRequest? patch)
    {
        patch ??= new PatchRequest { R = 0, G = 0, B = 0 };
        bool limited = patch.Range == SignalRange.Limited;
        double r = Normalize(patch.R, patch.InputMax, limited);
        double g = Normalize(patch.G, patch.InputMax, limited);
        double b = Normalize(patch.B, patch.InputMax, limited);

        double[,] matrix;
        double black;
        double[] linear;
        switch (patch.Signal)
        {
            case SignalMode.Hdr10:
            case SignalMode.DolbyVision:
                matrix = HdrMatrix;
                black = HdrBlack;
                linear = [ToneMap(PqToNits(r)), ToneMap(PqToNits(g)), ToneMap(PqToNits(b))];
                break;
            case SignalMode.Hlg:
                matrix = HdrMatrix;
                black = HdrBlack;
                linear = [HdrPeak * Math.Pow(HlgToScene(r), 1.2), HdrPeak * Math.Pow(HlgToScene(g), 1.2), HdrPeak * Math.Pow(HlgToScene(b), 1.2)];
                break;
            default:
                matrix = SdrMatrix;
                black = SdrBlack;
                linear = [SdrPeak * Math.Pow(r, Gamma[0]), SdrPeak * Math.Pow(g, Gamma[1]), SdrPeak * Math.Pow(b, Gamma[2])];
                break;
        }

        double[] xyz = new double[3];
        for (int row = 0; row < 3; row++)
        {
            double value = 0.0;
            double white = 0.0;
            for (int column = 0; column < 3; column++)
            {
                value += matrix[row, column] * linear[column] * Gain[column];
                white += matrix[row, column];
            }

            // Light leaking through at black has the panel's own white colour.
            xyz[row] = value + (white * black);
        }

        return new Measurement(xyz[0], xyz[1], xyz[2]);
    }

    private static double Normalize(double code, int inputMax, bool limited)
    {
        double max = inputMax <= 0 ? 255 : inputMax;
        double value;
        if (limited)
        {
            double low = max * 16.0 / 255.0;
            double high = max * 235.0 / 255.0;
            value = (code - low) / (high - low);
        }
        else
        {
            value = code / max;
        }

        return Math.Clamp(value, 0.0, 1.09);
    }

    private static double PqToNits(double signal)
    {
        const double m1 = 2610.0 / 16384.0;
        const double m2 = 2523.0 / 32.0;
        const double c1 = 3424.0 / 4096.0;
        const double c2 = 2413.0 / 128.0;
        const double c3 = 2392.0 / 128.0;
        signal = Math.Clamp(signal, 0.0, 1.0);
        double power = Math.Pow(signal, 1.0 / m2);
        double denominator = Math.Max(c2 - (c3 * power), 1e-12);
        return 10000.0 * Math.Pow(Math.Max(power - c1, 0.0) / denominator, 1.0 / m1);
    }

    private static double HlgToScene(double signal)
    {
        const double a = 0.17883277;
        const double b = 0.28466892;
        const double c = 0.55991073;
        signal = Math.Clamp(signal, 0.0, 1.0);
        return signal <= 0.5 ? signal * signal / 3.0 : (Math.Exp((signal - c) / a) + b) / 12.0;
    }

    private static double ToneMap(double nits)
    {
        double knee = 0.65 * HdrPeak;
        if (nits <= knee)
        {
            return nits;
        }

        double span = HdrPeak - knee;
        return knee + (span * (1.0 - Math.Exp(-(nits - knee) / span)));
    }

    /// <summary>Builds the RGB to XYZ matrix for a set of primaries, scaled so white has Y = 1.</summary>
    private static double[,] RgbToXyz(double rx, double ry, double gx, double gy, double bx, double by, double wx, double wy)
    {
        double[,] p =
        {
            { rx / ry, gx / gy, bx / by },
            { 1.0, 1.0, 1.0 },
            { (1 - rx - ry) / ry, (1 - gx - gy) / gy, (1 - bx - by) / by },
        };
        double[] w = [wx / wy, 1.0, (1 - wx - wy) / wy];

        double det = (p[0, 0] * ((p[1, 1] * p[2, 2]) - (p[1, 2] * p[2, 1])))
            - (p[0, 1] * ((p[1, 0] * p[2, 2]) - (p[1, 2] * p[2, 0])))
            + (p[0, 2] * ((p[1, 0] * p[2, 1]) - (p[1, 1] * p[2, 0])));
        double[] s = new double[3];
        for (int column = 0; column < 3; column++)
        {
            double[,] m = (double[,])p.Clone();
            for (int row = 0; row < 3; row++)
            {
                m[row, column] = w[row];
            }

            double d = (m[0, 0] * ((m[1, 1] * m[2, 2]) - (m[1, 2] * m[2, 1])))
                - (m[0, 1] * ((m[1, 0] * m[2, 2]) - (m[1, 2] * m[2, 0])))
                + (m[0, 2] * ((m[1, 0] * m[2, 1]) - (m[1, 1] * m[2, 0])));
            s[column] = d / det;
        }

        double[,] result = new double[3, 3];
        for (int row = 0; row < 3; row++)
        {
            for (int column = 0; column < 3; column++)
            {
                result[row, column] = p[row, column] * s[column];
            }
        }

        return result;
    }
}
