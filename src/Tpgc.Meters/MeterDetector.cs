using System.Text;
using System.Text.RegularExpressions;
using Tpgc.Core.Meters;

namespace Tpgc.Meters;

/// <summary>An instrument in spotread's list.</summary>
public sealed record DetectedInstrument
{
    /// <summary>The instrument's number in the list; pass it to spotread with -c.</summary>
    public required int Port { get; init; }

    /// <summary>The device path spotread printed, for example "usb:/bus0/dev1/".</summary>
    public required string DevicePath { get; init; }

    /// <summary>Model name.</summary>
    public required string Model { get; init; }

    /// <summary>The description spotread printed in brackets after the path, if any.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>USB vendor and product id as "vvvv:pppp" in lower case, when known.</summary>
    public string? UsbId { get; init; }

    /// <summary>Colorimeter or spectrometer, or null when it cannot be told from the id or the name.</summary>
    public MeterKind? Kind { get; init; }

    /// <summary>True for a USB or HID instrument, false for a serial port entry.</summary>
    public bool IsUsb { get; init; } = true;

    /// <summary>True when the instrument accepts a spectral sample correction (.ccss).</summary>
    public bool SupportsCcss { get; init; }

    /// <summary>True when the instrument accepts a matrix correction (.ccmx).</summary>
    public bool SupportsCcmx { get; init; }

    /// <summary>True when the display type (-y) applies to the instrument.</summary>
    public bool SupportsDisplayType { get; init; }

    /// <summary>True when a refresh rate can be given with -Y R: instead of being measured.</summary>
    public bool SupportsRefreshOverride { get; init; }

    /// <summary>True when an observer other than the 1931 2 degree one can be used.</summary>
    public bool SupportsObserver { get; init; }

    /// <summary>True when the low-light integration modes (-Y a, aa, aaa) apply.</summary>
    public bool SupportsLowLightIntegration { get; init; }

    /// <summary>True when the instrument asks the operator for calibration steps (tile or covered sensor).</summary>
    public bool NeedsOperatorCalibration { get; init; }

    /// <summary>The kind as core meter information.</summary>
    public MeterInfo ToMeterInfo() => new(Model, Kind ?? MeterKind.Colorimeter);
}

/// <summary>The outcome of looking for instruments.</summary>
/// <param name="Instruments">Instruments found, in list order.</param>
/// <param name="SpotreadAvailable">False when spotread is missing or could not run.</param>
/// <param name="Error">Why spotread could not run, when it could not.</param>
public sealed record DetectionResult(IReadOnlyList<DetectedInstrument> Instruments, bool SpotreadAvailable, string? Error = null)
{
    /// <summary>True when at least one instrument was found.</summary>
    public bool Detected => Instruments.Count > 0;
}

/// <summary>
/// Lists connected instruments by running <c>spotread -?</c> and reading the port list in
/// its usage text.
/// </summary>
public sealed partial class MeterDetector
{
    private static readonly Dictionary<string, string> KnownModels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0765:5020"] = "Calibrite/X-Rite i1Display Pro Plus",
        ["0765:5001"] = "X-Rite HueyL",
        ["0765:6008"] = "X-Rite i1Studio / ColorChecker Studio",
        ["0765:6009"] = "X-Rite i1Pro 3",
        ["0971:2000"] = "X-Rite i1Pro / i1Pro 2",
        ["0971:2007"] = "X-Rite ColorMunki Photo / Design",
        ["085c:0500"] = "Datacolor Spyder 5",
        ["085c:0a00"] = "Datacolor SpyderX",
        ["04db:0100"] = "ColorVision Spyder",
        ["0670:0001"] = "Sequel Chroma 5",
    };

    private static readonly Dictionary<string, MeterKind> KnownKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0765:5020"] = MeterKind.Colorimeter,
        ["0765:5001"] = MeterKind.Colorimeter,
        ["0765:6008"] = MeterKind.Spectrometer,
        ["0765:6009"] = MeterKind.Spectrometer,
        ["0971:2000"] = MeterKind.Spectrometer,
        ["0971:2007"] = MeterKind.Spectrometer,
        ["085c:0500"] = MeterKind.Colorimeter,
        ["085c:0a00"] = MeterKind.Colorimeter,
        ["04db:0100"] = MeterKind.Colorimeter,
        ["0670:0001"] = MeterKind.Colorimeter,
    };

    private readonly ArgyllLocator _locator;
    private readonly IProcessHost _host;

    /// <summary>Creates a detector.</summary>
    /// <param name="locator">Where the bundled tools are.</param>
    /// <param name="host">Process starter, or null to run real processes.</param>
    public MeterDetector(ArgyllLocator? locator = null, IProcessHost? host = null)
    {
        _locator = locator ?? new ArgyllLocator();
        _host = host ?? new SystemProcessHost();
    }

    /// <summary>How long spotread is given to print its list.</summary>
    public TimeSpan ListTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Looks up the USB id ("vvvv:pppp") of a device path from the list, or returns null. The
    /// operating system knows this; spotread does not print it.
    /// </summary>
    public Func<string, string?>? UsbIdResolver { get; init; }

    /// <summary>Forces the kind of every instrument found, for instruments the tables do not know.</summary>
    public MeterKind? ForcedKind { get; init; }

    /// <summary>Also returns serial port entries. They are left out by default.</summary>
    public bool IncludeSerialPorts { get; init; }

    /// <summary>When false, a missing spotread file is not checked before starting it.</summary>
    public bool CheckToolExists { get; init; } = true;

    /// <summary>Runs spotread's instrument listing and returns what it found.</summary>
    public async Task<DetectionResult> DetectAsync(CancellationToken cancellationToken = default)
    {
        string spotread = _locator.Spotread;
        if (CheckToolExists && !File.Exists(spotread))
        {
            return new DetectionResult([], SpotreadAvailable: false, $"spotread was not found at '{spotread}'.");
        }

        string listing;
        bool timedOut;
        try
        {
            (listing, timedOut) = await RunListingAsync(spotread, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new DetectionResult([], SpotreadAvailable: false, ex.Message);
        }

        string? runtimeError = FindRuntimeError(listing);
        if (runtimeError is not null)
        {
            return new DetectionResult([], SpotreadAvailable: false, runtimeError);
        }

        return new DetectionResult(ParseListing(listing, UsbIdResolver, ForcedKind, IncludeSerialPorts), SpotreadAvailable: true,
            Error: timedOut ? "Meter scan timed out. The device list may be incomplete. Try Look for meters again." : null);
    }

    /// <summary>
    /// Finds the list number to use for an instrument. The USB id describes the model,
    /// so use the requested number when several connected instruments share that id.
    /// A model match can recover a shifted port if there is exactly one match.
    /// </summary>
    /// <returns>The list number, or null when the list is empty.</returns>
    public static int? ChoosePort(IReadOnlyList<DetectedInstrument> instruments, int? requestedPort, string? requestedUsbId)
    {
        ArgumentNullException.ThrowIfNull(instruments);
        if (!string.IsNullOrEmpty(requestedUsbId))
        {
            var matching = instruments.Where(instrument =>
                string.Equals(instrument.UsbId, requestedUsbId, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matching.Length > 0)
            {
                var selected = matching.FirstOrDefault(instrument => instrument.Port == requestedPort);
                return selected?.Port ?? (matching.Length == 1 ? matching[0].Port : null);
            }
        }

        if (requestedPort is { } wanted && instruments.Any(i => i.Port == wanted))
        {
            return wanted;
        }

        return instruments.Count > 0 ? instruments[0].Port : null;
    }

    /// <summary>Reads the port list out of spotread's usage text.</summary>
    /// <param name="listing">Everything <c>spotread -?</c> printed.</param>
    /// <param name="usbIdResolver">Looks up a USB id from a device path, or null.</param>
    /// <param name="forcedKind">Overrides the kind of every entry, or null.</param>
    /// <param name="includeSerialPorts">Also return serial port entries.</param>
    public static IReadOnlyList<DetectedInstrument> ParseListing(
        string listing,
        Func<string, string?>? usbIdResolver = null,
        MeterKind? forcedKind = null,
        bool includeSerialPorts = false)
    {
        ArgumentNullException.ThrowIfNull(listing);
        var instruments = new List<DetectedInstrument>();
        string clean = TerminalTextCleaner.CleanAll(listing);
        foreach (string line in clean.Split('\n'))
        {
            Match match = PortLineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            int port = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            string entry = match.Groups[2].Value.Trim();
            string path = entry;
            string description = string.Empty;
            Match parts = PathAndDescriptionRegex().Match(entry);
            if (parts.Success)
            {
                path = parts.Groups[1].Value.Trim();
                description = parts.Groups[2].Value.Trim();
            }

            bool usb = IsUsbPath(path);
            if (!usb && !includeSerialPorts)
            {
                continue;
            }

            string? usbId = NormalizeUsbId(usbIdResolver?.Invoke(path)) ?? InferUsbId(description);
            string model = usbId is not null && KnownModels.TryGetValue(usbId, out string? known) ? known : description;
            if (model.Length == 0)
            {
                model = usb ? "USB Meter" : path;
            }

            MeterKind? kind = usbId is not null && KnownKinds.TryGetValue(usbId, out MeterKind knownKind)
                ? knownKind
                : KindFromName(model);
            if (forcedKind is not null)
            {
                kind = forcedKind;
            }

            instruments.Add(Describe(port, path, description, model, usbId, kind, usb));
        }

        return instruments;
    }

    /// <summary>Works out the kind of instrument from its name, or returns null when the name is not recognised.</summary>
    public static MeterKind? KindFromName(string? name)
    {
        string lower = (name ?? string.Empty).ToLowerInvariant();
        if (ColorimeterNameRegex().IsMatch(lower))
        {
            return MeterKind.Colorimeter;
        }

        if (SpectrometerNameRegex().IsMatch(lower))
        {
            return MeterKind.Spectrometer;
        }

        return null;
    }

    /// <summary>
    /// Returns the line that shows spotread itself could not run (a missing library, a missing
    /// file, no permission), or null.
    /// </summary>
    public static string? FindRuntimeError(string listing)
    {
        foreach (string line in listing.Split('\n'))
        {
            if (RuntimeErrorRegex().IsMatch(line))
            {
                return line.Trim();
            }
        }

        return null;
    }

    private static DetectedInstrument Describe(int port, string path, string description, string model, string? usbId, MeterKind? kind, bool usb)
    {
        bool spectrometer = kind == MeterKind.Spectrometer;
        bool spyderX = SpotreadCommandLine.IsSpyderX(usbId);
        string lower = (model + " " + description).ToLowerInvariant();

        // Only the i1 Display 3 family and the Spyder 4/5 take spectral samples. The SpyderX
        // takes matrix corrections only, and older tristimulus instruments take neither kind
        // of spectral data.
        bool ccss = !spectrometer && !spyderX
            && (string.Equals(usbId, "0765:5020", StringComparison.OrdinalIgnoreCase)
                || string.Equals(usbId, SpotreadCommandLine.Spyder5UsbId, StringComparison.OrdinalIgnoreCase)
                || CcssNameRegex().IsMatch(lower));

        return new DetectedInstrument
        {
            Port = port,
            DevicePath = path,
            Description = description,
            Model = model,
            UsbId = usbId,
            Kind = kind,
            IsUsb = usb,
            SupportsCcss = ccss,
            SupportsCcmx = !spectrometer,
            SupportsDisplayType = !spectrometer,
            SupportsRefreshOverride = !spyderX,
            SupportsObserver = spectrometer,
            SupportsLowLightIntegration = !spectrometer,
            NeedsOperatorCalibration = spectrometer || SpotreadCommandLine.IsSpyderFamily(usbId),
        };
    }

    private static bool IsUsbPath(string path) =>
        UsbOrHidPrefix().IsMatch(path)
        || path.StartsWith("libusb0-", StringComparison.OrdinalIgnoreCase)
        || path.StartsWith("/dev/bus/usb/", StringComparison.Ordinal);

    // macOS numbers the transport (hid0:, usb1:) separately from the -c port.
    [GeneratedRegex(@"^(?:usb|hid)[0-9]*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsbOrHidPrefix();

    private static string? NormalizeUsbId(string? usbId)
    {
        if (usbId is null)
        {
            return null;
        }

        string trimmed = usbId.Trim().ToLowerInvariant();
        return UsbIdRegex().IsMatch(trimmed) ? trimmed : null;
    }

    /// <summary>
    /// Recognises, from the name spotread printed, the instruments whose USB id changes how
    /// they are driven. Used when the operating system was not asked for the id.
    /// </summary>
    private static string? InferUsbId(string description)
    {
        string lower = description.ToLowerInvariant();
        if (SpyderXNameRegex().IsMatch(lower))
        {
            return SpotreadCommandLine.SpyderXUsbId;
        }

        if (Spyder5NameRegex().IsMatch(lower))
        {
            return SpotreadCommandLine.Spyder5UsbId;
        }

        return null;
    }

    private async Task<(string Listing, bool TimedOut)> RunListingAsync(string spotread, CancellationToken cancellationToken)
    {
        var request = new ProcessStartRequest(spotread, ["-?"])
        {
            Environment = new Dictionary<string, string> { [SpotreadCommandLine.NotInteractiveVariable] = "1" },
        };
        IHostedProcess process = _host.Start(request);
        var text = new StringBuilder();
        try
        {
            process.CloseInput();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(ListTimeout);
            try
            {
                await foreach (string chunk in process.Output.ReadAllAsync(limit.Token).ConfigureAwait(false))
                {
                    text.Append(chunk);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return (text.ToString(), true);
            }
        }
        finally
        {
            process.Kill();
            await process.DisposeAsync().ConfigureAwait(false);
        }

        return (text.ToString(), false);
    }

    [GeneratedRegex(@"^\s*(\d+)\s*=\s*'([^']*)'", RegexOptions.CultureInvariant)]
    private static partial Regex PortLineRegex();

    [GeneratedRegex(@"^(\S+)\s*\((.*)\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex PathAndDescriptionRegex();

    [GeneratedRegex(@"spyder|display\s*pro|i1display|i1\s*display|colormunki\s*display|colorchecker\s*display|huey|klein|sequel\s*chroma", RegexOptions.CultureInvariant)]
    private static partial Regex ColorimeterNameRegex();

    [GeneratedRegex(@"(^|[^a-z0-9])(jeti|specbos|spectro|spectroradi|i1\s*pro|i1pro|i1\s*studio|i1studio|colorchecker\s*studio|colormunki(\s*(photo|design))?|cs-1000|cs-150|cs-2000|cr-2[0-9]{2}|cr-3[0-9]{2}|fd-5|fd-7|myiro)([^a-z0-9]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex SpectrometerNameRegex();

    [GeneratedRegex(@"display\s*pro|i1\s*display\s*3|i1d3|colormunki\s*display|colorchecker\s*display|spyder\s*[45]", RegexOptions.CultureInvariant)]
    private static partial Regex CcssNameRegex();

    [GeneratedRegex(@"spyder\s*x", RegexOptions.CultureInvariant)]
    private static partial Regex SpyderXNameRegex();

    [GeneratedRegex(@"spyder\s*5", RegexOptions.CultureInvariant)]
    private static partial Regex Spyder5NameRegex();

    [GeneratedRegex(@"^[0-9a-f]{4}:[0-9a-f]{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex UsbIdRegex();

    [GeneratedRegex(@"error while loading shared libraries|cannot open shared object file|No such file or directory|Permission denied", RegexOptions.CultureInvariant)]
    private static partial Regex RuntimeErrorRegex();
}
