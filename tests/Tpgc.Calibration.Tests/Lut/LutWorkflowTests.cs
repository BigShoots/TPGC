using Tpgc.Calibration.Lut;
using Tpgc.Calibration.Runner;
using Tpgc.Calibration.Series;
using Tpgc.Core.Meters;
using Tpgc.Core.Patterns;

namespace Tpgc.Calibration.Tests.Lut;

// The 3D LUT workspace flow without the UI: a profiling series is measured on a simulated
// display through the series runner, solved, and saved to the LUT library.
public class LutWorkflowTests
{
    private sealed class Generator : IPatternGenerator
    {
        public PatchRequest? Last { get; private set; }
        public GeneratorInfo Info { get; } = new("sim", "Simulated", GeneratorCapabilities.WindowSize);
        public bool IsConnected => true;
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ShowPatchAsync(PatchRequest patch, CancellationToken cancellationToken = default)
        {
            Last = patch;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // A display with the given primaries and a pure power response; brightness 100 cd/m2.
    private sealed class Display(Generator generator, double gamma, string gamut) : IMeter
    {
        public MeterInfo? Info { get; } = new("Simulated", MeterKind.Colorimeter);
        public bool IsOpen => true;
        public Task OpenAsync(MeterSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<Measurement> ReadAsync(CancellationToken cancellationToken = default)
        {
            var p = generator.Last!;
            double max = p.InputMax;
            var lin = new[] { Math.Pow(p.R / max, gamma), Math.Pow(p.G / max, gamma), Math.Pow(p.B / max, gamma) };
            var xyz = LutMath.Multiply(LutMath.GamutRgbToXyz(gamut), lin);
            return Task.FromResult(new Measurement(xyz[0] * 100, xyz[1] * 100, xyz[2] * 100));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<List<LutReading>> MeasureAsync(ProfilingSeries profile, double gamma, string gamut = "bt709")
    {
        var generator = new Generator();
        var runner = new SeriesRunner(generator, new Display(generator, gamma, gamut), (_, _) => Task.CompletedTask);
        var result = await runner.RunAsync(profile.Build(new SeriesOptions()), new SeriesRunOptions { SettleDelay = TimeSpan.Zero });
        Assert.True(result.Completed, result.Error);
        return result.Readings.Select(r => new LutReading(r.Step.Name, r.Measurement.X, r.Measurement.Y, r.Measurement.Z)).ToList();
    }

    [Fact]
    public async Task Hybrid3_OnAnIdealDisplay_SolvesNearIdentity()
    {
        var readings = await MeasureAsync(ProfilingSeries.Hybrid3, 2.4);
        Assert.Equal(63, readings.Count);
        var result = LutSolver.Solve(new LutSolveRequest { Readings = readings, Method = "hybrid", TargetGamma = "2.4", CubeSize = 17 });
        Assert.Equal("measured_inverse", result.Report.Mode);
        int size = result.CubeSize, worst = 0;
        string where = "";
        for (int i = 0; i < size * size * size; i++)
        {
            int r = i / (size * size), g = i / size % size, b = i % size;
            int[] ideal = [r, g, b];
            // Near black the measured inverse leans on the forward model's lowest ramp steps.
            if (ideal.Any(v => v is > 0 and < 4)) continue;
            for (int c = 0; c < 3; c++)
            {
                int d = (int)Math.Abs(result.CubeValues[i * 3 + c] - 4095.0 * ideal[c] / (size - 1));
                if (d > worst) { worst = d; where = $"{r},{g},{b} ch{c} -> {result.CubeValues[i * 3]},{result.CubeValues[i * 3 + 1]},{result.CubeValues[i * 3 + 2]}"; }
            }
        }
        // 8-bit patch codes sit slightly off the nominal percentages, so allow about 1.5% of signal.
        Assert.True(worst <= 60, $"worst node is {worst} codes from identity at {where}");
    }

    [Fact]
    public async Task Matrix_OnAWideGamutDisplay_PullsPrimariesIn()
    {
        // A P3 panel showing BT.709 content: full red must be desaturated by adding green.
        var readings = await MeasureAsync(ProfilingSeries.Matrix, 2.4, "p3d65");
        Assert.Equal(5, readings.Count);
        var result = LutSolver.Solve(new LutSolveRequest { Readings = readings, Method = "matrix", TargetGamut = "bt709", TargetGamma = "2.4", CubeSize = 17 });
        int size = result.CubeSize;
        int red = (16 * size * size) * 3;
        Assert.True(result.CubeValues[red + 1] > 200, $"full red maps to {result.CubeValues[red]},{result.CubeValues[red + 1]},{result.CubeValues[red + 2]}");
        int white = (size * size * size - 1) * 3;
        Assert.All(new[] { result.CubeValues[white], result.CubeValues[white + 1], result.CubeValues[white + 2] }, v => Assert.InRange(v, 4000, 4095));

        var dir = Path.Combine(Path.GetTempPath(), "tpgc-lutflow-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new LutLibrary(dir);
            var export = library.Export(result);
            var cube = CubeFile.Parse(library.ReadCube(export.CubeName));
            Assert.True(cube.Ok);
            Assert.Equal(17, cube.Size);
            Assert.Equal(export.CubeName, library.List().Single().Name);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
