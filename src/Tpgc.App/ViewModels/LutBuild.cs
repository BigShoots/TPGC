using System.Collections.Immutable;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Tpgc.Calibration.Lut;

namespace Tpgc.App.ViewModels;

/// <summary>A colour measured while a 3D LUT is built, at its place in the cube (0..1 per channel).</summary>
/// <param name="Error">Its ΔE 2000 through the LUT, or null while there is none (not read yet, or a profile reading).</param>
public sealed record LutBuildPoint(string Name, double R, double G, double B, bool Read, bool IsCurrent, double? Error);

/// <summary>
/// The cube shown while an Auto Cal makes its 3D LUT: the colours as they are read, and the grid of the
/// LUT that is on the TV, which moves when a new one is solved or corrected.
/// </summary>
public sealed partial class LutBuild : ObservableObject
{
    /// <summary>Grid points drawn per axis.</summary>
    public const int Steps = 9;

    private int _shown;

    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    [ObservableProperty]
    public partial string Caption { get; set; } = "";

    [ObservableProperty]
    public partial ImmutableArray<LutBuildPoint> Points { get; set; } = [];

    /// <summary>Where the LUT sends each grid point: Steps³ x RGB, 0..1, red fastest.</summary>
    [ObservableProperty]
    public partial float[] Grid { get; set; } = Identity();

    public static float[] Identity()
    {
        var grid = new float[Steps * Steps * Steps * 3];
        for (int i = 0; i < grid.Length / 3; i++)
            (grid[i * 3], grid[i * 3 + 1], grid[i * 3 + 2]) = (i % Steps / (Steps - 1f), i / Steps % Steps / (Steps - 1f), i / (Steps * Steps) / (Steps - 1f));
        return grid;
    }

    /// <summary>The grid of an LG payload (red fastest, 12-bit).</summary>
    public static float[] FromPayload(ushort[] payload)
    {
        int n = (int)Math.Round(Math.Cbrt(payload.Length / 3.0));
        var grid = Identity();
        if (n < 2 || n * n * n * 3 != payload.Length) return grid;
        int At(float v) => (int)Math.Round(v * (n - 1), MidpointRounding.AwayFromZero);
        for (int i = 0; i < grid.Length; i += 3)
        {
            int from = ((At(grid[i + 2]) * n + At(grid[i + 1])) * n + At(grid[i])) * 3;
            for (int c = 0; c < 3; c++) grid[i + c] = payload[from + c] / 4095f;
        }
        return grid;
    }

    /// <summary>Opens the view. The grid starts as an untouched cube, or as the LUT that is on the TV.</summary>
    public void Begin(string caption, ushort[]? lut = null)
    {
        _shown++;
        Points = [];
        Grid = lut is null ? Identity() : FromPayload(lut);
        Caption = caption;
        IsVisible = true;
    }

    /// <summary>The colours of the next readings. Those already there keep their result until they are read again.</summary>
    public void Expect(IEnumerable<LutBuildPoint> points)
    {
        var shown = Points.Where(p => p.Read).ToDictionary(p => p.Name);
        var next = points.Select(p => shown.TryGetValue(p.Name, out var old) ? p with { Read = true, Error = old.Error } : p).ToDictionary(p => p.Name);
        Points = [.. Points.Where(p => !next.ContainsKey(p.Name)).Select(p => p with { IsCurrent = false }), .. next.Values];
    }

    public void Reading(string name) => Points = [.. Points.Select(p => p.IsCurrent != (p.Name == name) ? p with { IsCurrent = p.Name == name } : p)];

    public void Done(string name, double? error) => Points = [.. Points.Select(p => p.Name == name ? p with { Read = true, IsCurrent = false, Error = error } : p)];

    /// <summary>Shows the results of an earlier LUT again, after a correction was thrown away.</summary>
    public void Restore(IReadOnlyDictionary<string, double> errors) =>
        Points = [.. Points.Select(p => errors.TryGetValue(p.Name, out double e) ? p with { Error = e } : p)];

    /// <summary>A new LUT is on its way to the TV.</summary>
    public void Move(ushort[] lut, string caption)
    {
        Grid = FromPayload(lut);
        Caption = caption;
    }

    /// <summary>Closes the view after a moment, so the last move can be seen; a new run keeps it open.</summary>
    public void End()
    {
        int run = _shown;
        DispatcherTimer.RunOnce(() =>
        {
            if (run == _shown) IsVisible = false;
        }, TimeSpan.FromSeconds(4));
    }
}
