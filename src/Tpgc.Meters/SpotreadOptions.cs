using System.Collections.Concurrent;
using System.Globalization;
using Tpgc.Core.Meters;

namespace Tpgc.Meters;

/// <summary>A step that needs the operator, or the application, before measuring can go on.</summary>
public enum MeterPromptKind
{
    /// <summary>
    /// Show a full-field 80% white patch (code 204 of 255); the instrument is about to
    /// measure the display's refresh rate from it.
    /// </summary>
    RefreshCalibration,

    /// <summary>Cover the sensor, or lay the instrument face down on a dark surface.</summary>
    DarkCalibration,

    /// <summary>Place the spectrometer flat on its white calibration tile.</summary>
    WhiteTileCalibration,

    /// <summary>The tile calibration failed; re-seat the spectrometer on its tile.</summary>
    CalibrationRetry,

    /// <summary>Calibration is complete; aim the instrument at the patch area of the screen.</summary>
    PositionOnScreen,
}

/// <summary>A request for a step that needs the operator.</summary>
/// <param name="Kind">What to do.</param>
/// <param name="Message">A sentence to show the operator.</param>
public sealed record MeterPrompt(MeterPromptKind Kind, string Message);

/// <summary>
/// Carries out the steps an instrument asks for. The returned task completes when the step
/// has been done (the sensor is covered, the white patch is on screen, ...); only then is
/// the instrument told to continue.
/// </summary>
public interface IMeterPromptHandler
{
    /// <summary>Does the step, or asks the operator to do it and waits for confirmation.</summary>
    Task HandleAsync(MeterPrompt prompt, CancellationToken cancellationToken);
}

/// <summary>Integration mode used for dim patches (the spotread -Y averaging flag).</summary>
public enum IntegrationMode
{
    /// <summary>Normal integration.</summary>
    Off,

    /// <summary>The -Y a mode.</summary>
    A,

    /// <summary>The -Y aa mode.</summary>
    Aa,

    /// <summary>The -Y aaa mode.</summary>
    Aaa,
}

/// <summary>
/// Remembers which instruments have completed a start-up calibration check since the
/// application started. The first spotread process for a spectrometer or a Spyder runs
/// with its calibration check; later processes pass -N to reuse it.
/// </summary>
public sealed class StartupCalibrationRegistry
{
    private readonly ConcurrentDictionary<string, bool> _checked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The registry shared by every meter in the process unless another is supplied.</summary>
    public static StartupCalibrationRegistry Shared { get; } = new();

    /// <summary>True when the instrument has already been checked.</summary>
    public bool IsChecked(string? instrumentId) => _checked.ContainsKey(Key(instrumentId));

    /// <summary>Records that the instrument has been checked.</summary>
    public void MarkChecked(string? instrumentId) => _checked[Key(instrumentId)] = true;

    /// <summary>Forgets an instrument, or every instrument when the id is null.</summary>
    public void Reset(string? instrumentId = null)
    {
        if (instrumentId is null)
        {
            _checked.Clear();
        }
        else
        {
            _checked.TryRemove(Key(instrumentId), out _);
        }
    }

    private static string Key(string? instrumentId)
    {
        string key = new((instrumentId ?? string.Empty).Where(char.IsAsciiLetterOrDigit).ToArray());
        return key.Length == 0 ? "unknown" : key;
    }
}

/// <summary>How a <see cref="SpotreadMeter"/> finds, starts and waits for spotread.</summary>
public sealed record SpotreadOptions
{
    /// <summary>Where the bundled tools are.</summary>
    public ArgyllLocator Locator { get; init; } = new();

    /// <summary>
    /// The instrument's number in spotread's list (the -c value). Null picks the first
    /// instrument found when the meter is opened.
    /// </summary>
    public int? Port { get; init; }

    /// <summary>Kind of instrument. A spectrometer is started without -y and -X.</summary>
    public MeterKind Kind { get; init; } = MeterKind.Colorimeter;

    /// <summary>USB vendor and product id as "vvvv:pppp", when known.</summary>
    public string? UsbId { get; init; }

    /// <summary>Model name to report in <see cref="IMeter.Info"/>.</summary>
    public string? Model { get; init; }

    /// <summary>Serial number to report in <see cref="IMeter.Info"/>.</summary>
    public string? Serial { get; init; }

    /// <summary>Sets I1D3_DISABLE_AIO=1 for the child process.</summary>
    public bool DisableAio { get; init; }

    /// <summary>Integration mode used when <see cref="MeterSettings.LowLightMode"/> is on.</summary>
    public IntegrationMode LowLightIntegration { get; init; } = IntegrationMode.Aa;

    /// <summary>Carries out calibration steps. Null means nobody is there to do them.</summary>
    public IMeterPromptHandler? PromptHandler { get; init; }

    /// <summary>Which instruments have had their start-up calibration check.</summary>
    public StartupCalibrationRegistry CalibrationRegistry { get; init; } = StartupCalibrationRegistry.Shared;

    /// <summary>
    /// Further arguments added at the end of the command line, for example "-s" to print the
    /// spectrum of each reading or "-H" for high-resolution spectral mode.
    /// </summary>
    public IReadOnlyList<string> ExtraArguments { get; init; } = [];

    /// <summary>Longest silence allowed while spotread starts. The clock restarts after each handled prompt.</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>Longest wait for one reading unless the read request gives its own.</summary>
    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>Extra time allowed after a failed reading is retried.</summary>
    public TimeSpan RetryExtension { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Extra time allowed after a calibration in the middle of a reading.</summary>
    public TimeSpan CalibrationExtension { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Longest wait for a dark calibration to finish.</summary>
    public TimeSpan DarkCalibrationTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Longest wait for a tile calibration, or a calibration asked for by the operator, to finish.</summary>
    public TimeSpan ReferenceCalibrationTimeout { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>Wait between showing the white patch and telling the instrument to measure the refresh rate.</summary>
    public TimeSpan RefreshCalibrationSettle { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Longest wait for the refresh-rate measurement that follows the ready prompt.</summary>
    public TimeSpan RefreshCalibrationTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long spotread is given to end after it is asked to quit.</summary>
    public TimeSpan QuitGrace { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>How long a killed process is given to disappear.</summary>
    public TimeSpan KillGrace { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Pause after spotread ends so the operating system releases the USB device.</summary>
    public TimeSpan PostExitDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How many times an all-zero reading of a lit patch is measured again.</summary>
    public int NullReadRetries { get; init; } = 2;

    /// <summary>How many failed readings (misread, communication problem) are retried within one read.</summary>
    public int FailedReadRetries { get; init; } = 1;

    /// <summary>Options for an instrument found by <see cref="MeterDetector"/>.</summary>
    public static SpotreadOptions ForInstrument(DetectedInstrument instrument, ArgyllLocator? locator = null)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return new SpotreadOptions
        {
            Locator = locator ?? new ArgyllLocator(),
            Port = instrument.Port,
            Kind = instrument.Kind ?? MeterKind.Colorimeter,
            UsbId = instrument.UsbId,
            Model = instrument.Model,
        };
    }
}

/// <summary>Builds the spotread command line and environment.</summary>
public static class SpotreadCommandLine
{
    /// <summary>USB id of the Datacolor SpyderX.</summary>
    public const string SpyderXUsbId = "085c:0a00";

    /// <summary>USB id of the Datacolor Spyder 5.</summary>
    public const string Spyder5UsbId = "085c:0500";

    /// <summary>Name of the variable that gives the i1 Display 3 driver an extra unlock key.</summary>
    public const string UnlockVariable = "I1D3_ESCAPE";

    /// <summary>Unlock key supplied when the variable is not already set.</summary>
    public const string DefaultUnlockKey = "c9bfafe002871166";

    /// <summary>Name of the variable that makes ArgyllCMS read keys from standard input.</summary>
    public const string NotInteractiveVariable = "ARGYLL_NOT_INTERACTIVE";

    private static readonly HashSet<string> Observers = new(StringComparer.Ordinal)
    {
        "1931_2", "1964_10", "2015_2", "2015_10",
    };

    /// <summary>True when the id is a SpyderX.</summary>
    public static bool IsSpyderX(string? usbId) => string.Equals(usbId, SpyderXUsbId, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the instrument does a covered-sensor calibration in its first process (SpyderX, Spyder 5).</summary>
    public static bool IsSpyderFamily(string? usbId) =>
        IsSpyderX(usbId) || string.Equals(usbId, Spyder5UsbId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the observer to pass with -Q, or null for the standard 1931 2 degree observer.
    /// Unknown names are treated as the standard observer.
    /// </summary>
    public static string? NormalizeObserver(string? observer)
    {
        if (observer is null || !Observers.Contains(observer) || observer == "1931_2")
        {
            return null;
        }

        return observer;
    }

    /// <summary>Formats a refresh rate for -Y R:.</summary>
    public static string FormatRefreshRate(double hertz) => hertz.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>
    /// Builds the argument list:
    /// <c>[-N] -e [-y type] [-X file] -c port [-Q observer] -x [-Y a|aa|aaa] [-Y R:rate]</c>.
    /// </summary>
    /// <param name="options">Instrument identity.</param>
    /// <param name="settings">Measurement settings.</param>
    /// <param name="port">The instrument's number in spotread's list.</param>
    /// <param name="skipInitialCalibration">Pass -N; only honoured for spectrometers and the Spyder family.</param>
    public static IReadOnlyList<string> BuildArguments(SpotreadOptions options, MeterSettings settings, int port, bool skipInitialCalibration)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(settings);
        bool spectrometer = options.Kind == MeterKind.Spectrometer;
        bool spyderX = IsSpyderX(options.UsbId);
        var arguments = new List<string>();

        if (skipInitialCalibration && (spectrometer || IsSpyderFamily(options.UsbId)))
        {
            arguments.Add("-N");
        }

        arguments.Add("-e");

        string? correction = string.IsNullOrWhiteSpace(settings.CorrectionFile) ? null : settings.CorrectionFile;
        double? refresh = settings.RefreshRate is > 0 ? settings.RefreshRate : null;
        if (spyderX)
        {
            // The SpyderX takes a matrix correction but not spectral samples, and has no refresh override.
            if (correction is not null && !correction.EndsWith(".ccmx", StringComparison.OrdinalIgnoreCase))
            {
                correction = null;
            }

            refresh = null;
        }

        if (!spectrometer)
        {
            string displayType = string.IsNullOrWhiteSpace(settings.DisplayType) ? "l" : settings.DisplayType;
            bool useCorrection = correction is not null && File.Exists(correction);
            if (useCorrection && correction!.EndsWith(".ccss", StringComparison.OrdinalIgnoreCase))
            {
                // The spectral sample file says whether the display is a refresh type.
                displayType = CorrectionLibrary.DisplayTypeFlagForFile(correction);
            }

            arguments.Add("-y");
            arguments.Add(displayType);
            if (useCorrection)
            {
                arguments.Add("-X");
                arguments.Add(correction!);
            }
        }

        arguments.Add("-c");
        arguments.Add(port.ToString(CultureInfo.InvariantCulture));

        // An alternate observer needs spectral data, so colorimeters stay on the standard one.
        string? observer = spectrometer ? NormalizeObserver(settings.Observer) : null;
        if (observer is not null)
        {
            arguments.Add("-Q");
            arguments.Add(observer);
        }

        arguments.Add("-x");

        if (settings.LowLightMode && !spectrometer)
        {
            string? mode = options.LowLightIntegration switch
            {
                IntegrationMode.A => "a",
                IntegrationMode.Aa => "aa",
                IntegrationMode.Aaa => "aaa",
                _ => null,
            };
            if (mode is not null)
            {
                arguments.Add("-Y");
                arguments.Add(mode);
            }
        }

        if (refresh is { } rate)
        {
            arguments.Add("-Y");
            arguments.Add("R:" + FormatRefreshRate(rate));
        }

        arguments.AddRange(options.ExtraArguments);
        return arguments;
    }

    /// <summary>Builds the environment variables added for the child process.</summary>
    /// <param name="options">Instrument options.</param>
    /// <param name="existingUnlockKey">Value of I1D3_ESCAPE in the current environment, if any.</param>
    public static IReadOnlyDictionary<string, string> BuildEnvironment(SpotreadOptions options, string? existingUnlockKey)
    {
        ArgumentNullException.ThrowIfNull(options);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // An extra unlock key for OEM i1 Display 3 variants. The driver tries its own keys
            // first; other drivers ignore the variable. A value already set by the user wins.
            [UnlockVariable] = string.IsNullOrEmpty(existingUnlockKey) ? DefaultUnlockKey : existingUnlockKey,
        };
        if (options.DisableAio)
        {
            environment["I1D3_DISABLE_AIO"] = "1";
        }

        // With this set, ArgyllCMS reads keys from standard input instead of the console,
        // one key per line.
        environment[NotInteractiveVariable] = "1";

        return environment;
    }
}

/// <summary>What is known about the patch being read, and how long to wait.</summary>
public sealed record SpotreadReadRequest
{
    /// <summary>Longest wait for the reading, or null for the meter's default.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>
    /// True when the patch on screen is known to emit light. An all-zero reading of such a
    /// patch is measured again rather than accepted.
    /// </summary>
    public bool PatchDrivesLight { get; init; }
}

/// <summary>A reading with the details spotread and the driver know about it.</summary>
/// <param name="Measurement">The reading.</param>
/// <param name="Result">The values on spotread's result line.</param>
/// <param name="NullReadRetries">How many all-zero readings were discarded first.</param>
/// <param name="NullReadFlagged">True when the reading is still all zero after every retry on a lit patch.</param>
/// <param name="FailedReadRetries">How many failed readings were retried first.</param>
public sealed record SpotreadReading(Measurement Measurement, SpotreadResult Result, int NullReadRetries, bool NullReadFlagged, int FailedReadRetries);

/// <summary>Rules about readings that depend on the patch being measured.</summary>
public static class SpotreadReadPolicy
{
    /// <summary>
    /// The wait allowed for one reading of a patch at the given stimulus level: 90 s, 120 s
    /// at or below 25%, and 140 s at or below 5%.
    /// </summary>
    public static TimeSpan TimeoutForStimulus(double percent)
    {
        if (percent <= 5)
        {
            return TimeSpan.FromSeconds(140);
        }

        return percent <= 25 ? TimeSpan.FromSeconds(120) : TimeSpan.FromSeconds(90);
    }

    /// <summary>Limits a caller-supplied timeout to the accepted range of 10 to 300 seconds.</summary>
    public static TimeSpan ClampTimeout(TimeSpan requested, TimeSpan fallback)
    {
        if (requested < TimeSpan.FromSeconds(10))
        {
            return fallback;
        }

        return requested > TimeSpan.FromSeconds(300) ? TimeSpan.FromSeconds(300) : requested;
    }

    /// <summary>
    /// True when the patch drives light: its stimulus level is above zero, or any code value
    /// is above limited-range black for its bit depth.
    /// </summary>
    public static bool PatchDrivesLight(double r, double g, double b, double stimulusPercent, int inputMax = 255)
    {
        if (stimulusPercent > 0)
        {
            return true;
        }

        double max = inputMax <= 0 ? 255 : inputMax;
        double blackFloor = Math.Floor((16.0 * (max + 1.0) / 256.0) + 0.5);
        return Math.Max(r, Math.Max(g, b)) > blackFloor;
    }

    /// <summary>
    /// True when a reading is the all-zero result an instrument reports when it saw nothing:
    /// no luminance, or under 0.5 cd/m² with chromaticity pinned at one third.
    /// </summary>
    public static bool IsNullReading(double luminance, double x, double y)
    {
        if (luminance <= 0)
        {
            return true;
        }

        return luminance < 0.5 && Math.Abs(x - 0.333333) < 0.0002 && Math.Abs(y - 0.333333) < 0.0002;
    }
}
