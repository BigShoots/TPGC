using System.Globalization;
using System.Text;
using Tpgc.Meters.Corrections;

namespace Tpgc.Meters.Tests.Corrections;

/// <summary>Synthetic spectra and files shared by the correction tests.</summary>
internal static class CorrectionTestData
{
    /// <summary>A narrow-band emitter: a Gaussian peak.</summary>
    public static double Peak(double nm, double centre, double width, double height) =>
        height * Math.Exp(-0.5 * Math.Pow((nm - centre) / width, 2));

    /// <summary>Red, green, blue and white sets sampled every <paramref name="step"/> nm from 380 to 780.</summary>
    public static (double[] Wavelengths, List<double[]> Sets) Rgbw(double step = 5)
    {
        int count = (int)Math.Round(400 / step) + 1;
        double[] nm = Enumerable.Range(0, count).Select(i => 380 + i * step).ToArray();
        double[] red = nm.Select(x => Peak(x, 630, 12, 2.0)).ToArray();
        double[] green = nm.Select(x => Peak(x, 530, 18, 3.0)).ToArray();
        double[] blue = nm.Select(x => Peak(x, 455, 10, 4.0)).ToArray();
        double[] white = nm.Select((_, i) => red[i] + green[i] + blue[i]).ToArray();
        return (nm, [red, green, blue, white]);
    }

    /// <summary>A spectral table as CSV with a header row.</summary>
    public static string TableCsv(bool withWhite = true)
    {
        (double[] nm, List<double[]> sets) = Rgbw();
        var text = new StringBuilder(withWhite ? "wavelength,R,G,B,W\n" : "nm,red,green,blue\n");
        for (int i = 0; i < nm.Length; i++)
        {
            text.Append(nm[i].ToString(CultureInfo.InvariantCulture));
            for (int s = 0; s < (withWhite ? 4 : 3); s++)
            {
                text.Append(',').Append(sets[s][i].ToString("R", CultureInfo.InvariantCulture));
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    /// <summary>Builds a CCSS from the synthetic sets.</summary>
    public static string Ccss(string name = "Test panel (WRGB OLED)") =>
        SpectralCorrection.Build(Rgbw().Wavelengths, Rgbw().Sets, name, null, "Test", new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));

    public static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "tpgc-mprof-tests-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>The ArgyllCMS tools folder of this machine, or null.</summary>
    public static string? ArgyllFolder()
    {
        string?[] candidates =
        [
            Environment.GetEnvironmentVariable("TPGC_ARGYLL_DIR"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TPGC-dev", "argyll"),
        ];
        string tool = "ccxxmake" + ArgyllLocator.ExecutableSuffix;
        foreach (string? folder in candidates)
        {
            if (string.IsNullOrEmpty(folder))
            {
                continue;
            }

            if (File.Exists(Path.Combine(folder, tool)))
            {
                return folder;
            }

            if (File.Exists(Path.Combine(folder, "bin", tool)))
            {
                return Path.Combine(folder, "bin");
            }
        }

        return null;
    }
}

/// <summary>A test that runs only where the ArgyllCMS tools are installed.</summary>
public sealed class ArgyllFactAttribute : FactAttribute
{
    public ArgyllFactAttribute()
    {
        if (CorrectionTestData.ArgyllFolder() is null)
        {
            Skip = "ccxxmake is not installed on this machine.";
        }
    }
}

/// <summary>A tool runner that records calls and writes the expected output file.</summary>
internal sealed class FakeToolRunner : IArgyllToolRunner
{
    private readonly Func<string, IReadOnlyList<string>, string, ToolResult> _run;

    public FakeToolRunner(Func<string, IReadOnlyList<string>, string, ToolResult> run, params string[] tools)
    {
        _run = run;
        Tools = tools;
    }

    public string[] Tools { get; }

    public List<(string Tool, IReadOnlyList<string> Arguments, Dictionary<string, string> Files)> Calls { get; } = [];

    public bool HasTool(string tool) => Tools.Contains(tool);

    public Task<ToolResult> RunAsync(string tool, IReadOnlyList<string> arguments, string workingDirectory, CancellationToken cancellationToken = default)
    {
        Dictionary<string, string> files = Directory.EnumerateFiles(workingDirectory).ToDictionary(f => Path.GetFileName(f), f => File.ReadAllText(f));
        Calls.Add((tool, arguments, files));
        return Task.FromResult(_run(tool, arguments, workingDirectory));
    }
}
