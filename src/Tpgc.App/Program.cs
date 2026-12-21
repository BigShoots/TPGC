using Avalonia;
using Tpgc.App.Services;
using Tpgc.Meters;
using System;

namespace Tpgc.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is not ["--list-meters"])
        {
            if (!args.Contains(CompanionHostLauncher.Argument, StringComparer.OrdinalIgnoreCase))
                StartupLog.Start();
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        // Run the UI detector without opening a window or claiming a device.
        if (AppPaths.ArgyllDirectory is not { } folder)
        {
            Console.Error.WriteLine("Cannot find the bundled spotread tool.");
            return 1;
        }
        var result = new MeterDetector(new ArgyllLocator(folder)).DetectAsync().GetAwaiter().GetResult();
        if (result.Error is not null)
        {
            Console.Error.WriteLine(result.Error);
            return 1;
        }
        Console.WriteLine($"Meters found: {result.Instruments.Count}");
        foreach (var meter in result.Instruments)
            Console.WriteLine($"{meter.Port}: {meter.Model}");
        return 0;
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
