// Developer command line for exercising parts of TPGC without the interface.
using System.Globalization;
using Tpgc.Core.Patterns;
using Tpgc.Generators.PGenerator;
using Tpgc.PatchGenerator;

if (args.Length == 0)
{
    Console.WriteLine("       Tpgc.DevCli discover");
    Console.WriteLine("       Tpgc.DevCli pgenerator <address>   (reads identity and signal settings; shows nothing)");
    Console.WriteLine("usage: Tpgc.DevCli patches <patch generator exe> [--display=NAME] [--fullscreen] [--hdr] [--hold=ms] R,G,B[@size] ...");
    return 1;
}

switch (args[0])
{
    case "patches":
        return await PatchesAsync(args[1..]);
    case "lg-status":
        return await LgStatusAsync(args[1]);
    case "lg-measure":
        return await LgMeasureAsync(args[1..]);
    case "lg-pair":
        return await LgPairAsync(args[1], args[2]);
    case "discover":
        return await DiscoverAsync();
    case "pgenerator":
        return await PGeneratorInfoAsync(args[1]);
    default:
        Console.Error.WriteLine($"unknown command {args[0]}");
        return 1;
}

static async Task<int> PatchesAsync(string[] args)
{
    var exe = args[0];
    string? display = null;
    var fullscreen = false;
    var hdr = false;
    var hold = 1500;
    var patches = new List<string>();
    foreach (var arg in args[1..])
    {
        if (arg.StartsWith("--display=")) display = arg[10..];
        else if (arg == "--fullscreen") fullscreen = true;
        else if (arg == "--hdr") hdr = true;
        else if (arg.StartsWith("--hold=")) hold = int.Parse(arg[7..]);
        else patches.Add(arg);
    }

    await using var generator = new BuiltInPatchGenerator(new BuiltInPatchGeneratorOptions
    {
        ExecutablePath = exe,
        Display = display,
        Fullscreen = fullscreen,
    });
    await generator.ConnectAsync();
    var status = generator.Status;
    Console.WriteLine($"connected: version {status.Version}, display \"{status.Display}\", renderer {status.Renderer}, hdr {status.HdrActive}, peak {status.OutputMaxLuminance} cd/m2, {status.OutputBitsPerColor} bit");

    foreach (var text in patches)
    {
        var parts = text.Split('@');
        var rgb = parts[0].Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        var size = parts.Length > 1 ? int.Parse(parts[1]) : 100;
        var started = DateTime.UtcNow;
        await generator.ShowPatchAsync(new PatchRequest
        {
            R = rgb[0], G = rgb[1], B = rgb[2],
            InputMax = hdr ? 1023 : 255,
            Signal = hdr ? SignalMode.Hdr10 : SignalMode.Sdr,
            WindowPercent = size,
        });
        Console.WriteLine($"shown {text} in {(DateTime.UtcNow - started).TotalMilliseconds:F0} ms (renderer {generator.Status.Renderer})");
        await Task.Delay(hold);
    }
    return 0;
}

static async Task<int> DiscoverAsync()
{
    var devices = await PGeneratorDiscovery.DiscoverAsync();
    foreach (var device in devices) Console.WriteLine($"{device.Name}\t{device.Address}");
    Console.WriteLine($"{devices.Count} found");
    return 0;
}

static async Task<int> PGeneratorInfoAsync(string address)
{
    await using var generator = new PGeneratorRemoteGenerator(new PGeneratorRemoteOptions { Host = address });
    await generator.ConnectAsync();
    var device = generator.Device!;
    var config = generator.CurrentConfig!;
    Console.WriteLine($"name {device.Hostname}, version {device.Version}, board {device.Model}, resolution {device.Resolution}");
    Console.WriteLine($"signal {config.Signal}, {config.BitDepth}-bit, format {config.ColorFormat}, range {config.Range}, colorimetry {config.Colorimetry}");
    Console.WriteLine($"metadata max {config.MaxLuminance}, min {config.MinLuminance}, CLL {config.MaxCll}, FALL {config.MaxFall}");
    return 0;
}

// Pairs with an LG TV by PIN. The PIN is read from a text file that appears while
// the command waits, so a PIN shown on the TV can be handed over from elsewhere.
// The key is saved where the application looks for it.
static async Task<int> LgPairAsync(string address, string pinFile)
{
    var dataDir = Environment.GetEnvironmentVariable("TPGC_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TPGC");
    var keyFolder = Path.Combine(dataDir, "lg");
    Directory.CreateDirectory(keyFolder);
    var store = new Tpgc.Lg.Pairing.LgKeyStore(Path.Combine(keyFolder, "clients.json"));
    if (File.Exists(pinFile)) File.Delete(pinFile);

    async Task<string?> WaitForPin(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            if (File.Exists(pinFile))
            {
                var pin = (await File.ReadAllTextAsync(pinFile, cancellationToken)).Trim();
                if (pin.Length > 0) return pin;
            }
            await Task.Delay(500, cancellationToken);
        }
        return null;
    }

    var result = await Tpgc.Lg.Pairing.LgPairing.PairWithPinAsync(address, null, WaitForPin,
        pinOptions: new Tpgc.Lg.Pairing.LgPinPairingOptions
        {
            PinWaitTimeout = TimeSpan.FromMinutes(15),
            PinShown = () => Console.WriteLine("PIN shown on the TV; waiting for it"),
        });
    await store.RecordConnectionAsync(result);
    if (File.Exists(pinFile)) File.Delete(pinFile);
    Console.WriteLine($"paired: model {result.ModelName}, software {result.SoftwareVersion}, transport {result.Transport}, manifest {result.Manifest}, key saved");
    return 0;
}

static async Task<Tpgc.Lg.LgSession> OpenLgAsync(string address)
{
    var dataDir = Environment.GetEnvironmentVariable("TPGC_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TPGC");
    var store = new Tpgc.Lg.Pairing.LgKeyStore(Path.Combine(dataDir, "lg", "clients.json"));
    var key = await store.FindClientKeyForAddressAsync(address);
    if (key.Length == 0) throw new InvalidOperationException("No pairing key is saved for this TV. Run lg-pair first.");
    return await Tpgc.Lg.LgSession.OpenAsync(address, key);
}

static async Task<int> LgStatusAsync(string address)
{
    await using var session = await OpenLgAsync(address);
    var client = new Tpgc.Lg.LgTvClient(session);
    var mode = await client.GetCurrentPictureModeAsync();
    var input = await client.GetCurrentInputAsync();
    Console.WriteLine($"model {session.ModelName}, software {session.SoftwareVersion}");
    Console.WriteLine($"picture mode {mode}, signal {Tpgc.Lg.LgPictureModes.SignalFor(mode)}, input {input.Label} {input.InputId}");
    return 0;
}

// lg-measure <address> [--hdr] [--settle=ms] [--hold=ms] [--size=percent] [--no-meter] R,G,B ...
// Shows each patch with the pattern generator inside the TV and reads it with the first meter.
static async Task<int> LgMeasureAsync(string[] args)
{
    var address = args[0];
    var hdr = false;
    var settle = 1500;
    var hold = 0;
    var size = 10;
    var useMeter = true;
    var codes = new List<string>();
    foreach (var arg in args[1..])
    {
        if (arg == "--hdr") hdr = true;
        else if (arg == "--no-meter") useMeter = false;
        else if (arg.StartsWith("--settle=")) settle = int.Parse(arg[9..]);
        else if (arg.StartsWith("--hold=")) hold = int.Parse(arg[7..]);
        else if (arg.StartsWith("--size=")) size = int.Parse(arg[7..]);
        else codes.Add(arg);
    }

    await using var session = await OpenLgAsync(address);
    await using var generator = new Tpgc.Lg.Patterns.LgTvPatternGenerator(session);
    await generator.ConnectAsync();

    Tpgc.Core.Meters.IMeter? meter = null;
    if (useMeter)
    {
        var locator = new Tpgc.Meters.ArgyllLocator(Environment.GetEnvironmentVariable("TPGC_ARGYLL_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TPGC-dev", "argyll"));
        var library = new Tpgc.Meters.CorrectionLibrary(Path.Combine(locator.ToolsDirectory, "ccss"));
        var (type, correction) = library.ResolveDisplayType("oled_generic");
        meter = new Tpgc.Meters.SpotreadMeter(new Tpgc.Meters.SpotreadOptions { Locator = locator, Port = 1 });
        await meter.OpenAsync(new Tpgc.Core.Meters.MeterSettings { DisplayType = type, CorrectionFile = correction });
        Console.WriteLine($"meter open: display type {type}, correction {Path.GetFileName(correction ?? "none")}");
    }

    try
    {
        foreach (var text in codes)
        {
            var v = text.Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            var patch = new PatchRequest
            {
                R = v[0], G = v[1], B = v[2],
                InputMax = hdr ? 1023 : 255,
                Range = SignalRange.Full,
                Signal = hdr ? SignalMode.Hdr10 : SignalMode.Sdr,
                WindowPercent = size,
            };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await generator.ShowPatchAsync(patch);
            var shown = clock.ElapsedMilliseconds;
            await Task.Delay(settle);
            if (meter is not null)
            {
                var m = await meter.ReadAsync();
                var sum = m.X + m.Y + m.Z;
                Console.WriteLine($"{text,-14} shown in {shown} ms   Y {m.Y,9:F4} cd/m2   x {(sum > 0 ? m.X / sum : 0):F4}  y {(sum > 0 ? m.Y / sum : 0):F4}");
            }
            else
            {
                Console.WriteLine($"{text,-14} shown in {shown} ms");
            }
            if (hold > 0) await Task.Delay(hold);
        }
    }
    finally
    {
        await generator.ClearAsync();
        if (meter is not null) await meter.DisposeAsync();
    }
    return 0;
}
