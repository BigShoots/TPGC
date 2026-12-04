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
