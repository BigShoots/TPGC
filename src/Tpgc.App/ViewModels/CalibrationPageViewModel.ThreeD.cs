using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tpgc.App.Controls;
using Tpgc.Calibration.Series;

namespace Tpgc.App.ViewModels;

/// <summary>
/// The 3D chromaticity view (xyY or XYZ axes with drop lines to the floor) and the RGB cube
/// view of lattice series, as in the PGenerator+ colour charts.
/// </summary>
public partial class CalibrationPageViewModel
{
    /// <summary>Show the chromaticity chart in 3D.</summary>
    [ObservableProperty]
    public partial bool Cie3D { get; set; }

    /// <summary>3D axes: floor = chromaticity, up = Y cd/m². Off: X and Z on the floor, Y up.</summary>
    [ObservableProperty]
    public partial bool Cie3DXyY { get; set; }

    /// <summary>Vertical lines from each 3D mark to the floor.</summary>
    [ObservableProperty]
    public partial bool CieDropLines { get; set; } = true;

    [ObservableProperty]
    public partial Scatter3DData? Cie3DData { get; set; }

    /// <summary>The series is a full RGB lattice: the cube view replaces the colour error bars.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDeltaEBars), nameof(ShowCube))]
    public partial bool IsCubeSeries { get; set; }

    [ObservableProperty]
    public partial Scatter3DData? CubeData { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CubeColumn), nameof(CubeColumnSpan), nameof(CubeExpandGlyph), nameof(ShowCieChart))]
    public partial bool CubeExpanded { get; set; }

    public bool Cie2D => !Cie3D;
    // Not while the cube shows a LUT being built: the bars would hold the raw panel.
    public bool ShowDeltaEBars => !CieExpanded && !IsCubeSeries && !LutBuild.IsVisible;
    public bool ShowCube => IsCubeSeries && (!CieExpanded || CubeExpanded);
    public bool ShowCieChart => !(IsCubeSeries && CubeExpanded);
    public int CubeColumn => CubeExpanded ? 0 : 1;
    public int CubeColumnSpan => CubeExpanded ? 2 : 1;
    public string CubeExpandGlyph => CubeExpanded ? "⤡" : "⤢";

    [RelayCommand]
    private void ToggleCubeExpand() => CubeExpanded = !CubeExpanded;

    partial void OnCieExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowDeltaEBars));
        OnPropertyChanged(nameof(ShowCube));
    }

    partial void OnCie3DChanged(bool value)
    {
        OnPropertyChanged(nameof(Cie2D));
        _settings.Cie3D = value;
        SaveSettingsQuietly();
        BuildCie3D();
    }

    partial void OnCie3DXyYChanged(bool value)
    {
        _settings.Cie3DXyY = value;
        SaveSettingsQuietly();
        BuildCie3D();
    }

    partial void OnCieDropLinesChanged(bool value)
    {
        _settings.CieDropLines = value;
        SaveSettingsQuietly();
        BuildCie3D();
    }

    private void LoadThreeDOptions()
    {
        Cie3D = _settings.Cie3D;
        Cie3DXyY = _settings.Cie3DXyY;
        CieDropLines = _settings.CieDropLines;
    }

    private static string F3(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Builds the 3D chromaticity view from the 2D chart data.</summary>
    private void BuildCie3D()
    {
        if (!Cie3D || CieData is not { } cie || cie.Points.Count == 0)
        {
            Cie3DData = null;
            return;
        }
        var points = new List<Scatter3DPoint>();
        var lines = new List<Scatter3DLine>();
        var labels = new List<Scatter3DLabel>();
        var axis = ChartTheme.Axis;
        var drop = Color.FromArgb(110, axis.R, axis.G, axis.B);
        static (double X, double Y, double Z) Xyz(double x, double y, double lum) =>
            y <= 0 ? (0, 0, 0) : (x / y * lum, lum, (1 - x - y) / y * lum);

        if (Cie3DXyY)
        {
            var top = cie.Points.SelectMany(p => new[] { p.TargetLuminance ?? 0, p.MeasuredLuminance ?? 0 }).DefaultIfEmpty(1).Max();
            if (!(top > 0)) top = 1;
            if (CieShowLocus)
            {
                var locus = CieChart.LocusPoints;
                for (int i = 0; i < locus.Count; i++)
                {
                    var a = locus[i];
                    var b = locus[(i + 1) % locus.Count];
                    lines.Add(new Scatter3DLine(a.X, 0, a.Y, b.X, 0, b.Y, ChartTheme.Locus, 1.2));
                }
            }
            if (CieShowGamut && cie.Gamut.Count >= 3)
            {
                for (int i = 0; i < 3; i++)
                {
                    var a = cie.Gamut[i];
                    var b = cie.Gamut[(i + 1) % 3];
                    lines.Add(new Scatter3DLine(a.X, 0, a.Y, b.X, 0, b.Y, ChartTheme.Gamut, 1.2, true));
                }
            }
            lines.Add(new Scatter3DLine(0, 0, 0, 0.8, 0, 0, axis));
            lines.Add(new Scatter3DLine(0, 0, 0, 0, 0, 0.9, axis));
            lines.Add(new Scatter3DLine(0, 0, 0, 0, top, 0, axis));
            labels.Add(new Scatter3DLabel(0.84, 0, 0, "x"));
            labels.Add(new Scatter3DLabel(0, 0, 0.94, "y"));
            labels.Add(new Scatter3DLabel(0, top * 1.06, 0, $"Y {F3(top, "0.#")} cd/m²"));
            foreach (var p in cie.Points)
            {
                if (ShowTargetsIn3D && p.TargetLuminance is { } ty)
                {
                    points.Add(new Scatter3DPoint(p.TargetX, ty, p.TargetY, p.Color, false, p.Name, $"Target x {F3(p.TargetX, "0.0000")} y {F3(p.TargetY, "0.0000")} Y {F3(ty, "0.00")}"));
                    if (CieDropLines) lines.Add(new Scatter3DLine(p.TargetX, 0, p.TargetY, p.TargetX, ty, p.TargetY, drop, TargetName: p.Name));
                }
                if (p.MeasuredX is { } mx && p.MeasuredY is { } my && p.MeasuredLuminance is { } my2)
                {
                    points.Add(new Scatter3DPoint(mx, my2, my, p.Color, true, p.Name, $"Measured x {F3(mx, "0.0000")} y {F3(my, "0.0000")} Y {F3(my2, "0.00")}"));
                    if (CieDropLines) lines.Add(new Scatter3DLine(mx, 0, my, mx, my2, my, drop, MeasurementName: p.Name));
                }
            }
            Cie3DData = new Scatter3DData
            {
                Points = points,
                Lines = lines,
                Labels = labels,
                Box = (0, 0, 0, 0.8, top, 0.9),
                Footer = $"{cie.Points.Count} patches · floor x y, up Y cd/m² · □ target ● measured",
            };
            return;
        }

        var max = 0.0;
        foreach (var p in cie.Points)
        {
            if (p.TargetLuminance is { } ty)
            {
                var t = Xyz(p.TargetX, p.TargetY, ty);
                max = Math.Max(max, Math.Max(t.X, Math.Max(t.Y, t.Z)));
                if (ShowTargetsIn3D)
                {
                    points.Add(new Scatter3DPoint(t.X, t.Y, t.Z, p.Color, false, p.Name, $"Target X {F3(t.X, "0.00")} Y {F3(t.Y, "0.00")} Z {F3(t.Z, "0.00")}"));
                    if (CieDropLines) lines.Add(new Scatter3DLine(t.X, 0, t.Z, t.X, t.Y, t.Z, drop, TargetName: p.Name));
                }
            }
            if (p.MeasuredX is { } mx && p.MeasuredY is { } my && p.MeasuredLuminance is { } ml)
            {
                var m = Xyz(mx, my, ml);
                max = Math.Max(max, Math.Max(m.X, Math.Max(m.Y, m.Z)));
                points.Add(new Scatter3DPoint(m.X, m.Y, m.Z, p.Color, true, p.Name, $"Measured X {F3(m.X, "0.00")} Y {F3(m.Y, "0.00")} Z {F3(m.Z, "0.00")}"));
                if (CieDropLines) lines.Add(new Scatter3DLine(m.X, 0, m.Z, m.X, m.Y, m.Z, drop, MeasurementName: p.Name));
            }
        }
        if (!(max > 0)) max = 1;
        lines.Add(new Scatter3DLine(0, 0, 0, max, 0, 0, axis));
        lines.Add(new Scatter3DLine(0, 0, 0, 0, max, 0, axis));
        lines.Add(new Scatter3DLine(0, 0, 0, 0, 0, max, axis));
        labels.Add(new Scatter3DLabel(max * 1.06, 0, 0, "X"));
        labels.Add(new Scatter3DLabel(0, max * 1.06, 0, "Y"));
        labels.Add(new Scatter3DLabel(0, 0, max * 1.06, "Z"));
        Cie3DData = new Scatter3DData
        {
            Points = points,
            Lines = lines,
            Labels = labels,
            Box = (0, 0, 0, max, max, max),
            Footer = $"{cie.Points.Count} patches · tristimulus X Z floor, Y up (cd/m²) · □ target ● measured",
        };
    }

    private bool ShowTargetsIn3D => CieShowTargets;

    /// <summary>
    /// Finds whether the current series is a full RGB lattice (every combination of N levels per
    /// channel) and, if so, builds the cube view: nodes at their signal RGB in the patch colour,
    /// hollow until measured.
    /// </summary>
    private void BuildCube()
    {
        var steps = Thumbs.Select(t => t.Step).ToList();
        var nodes = new List<(SeriesStep Step, double R, double G, double B)>();
        foreach (var s in steps)
        {
            var max = Math.Max(1, s.Patch.InputMax);
            nodes.Add((s, Math.Round(s.Patch.R / max, 4), Math.Round(s.Patch.G / max, 4), Math.Round(s.Patch.B / max, 4)));
        }
        var levels = nodes.Select(n => n.R).Distinct().Count();
        var combos = nodes.Select(n => (n.R, n.G, n.B)).Distinct().Count();
        var cube = SeriesTab == 1 && levels >= 2 && levels == nodes.Select(n => n.G).Distinct().Count()
            && levels == nodes.Select(n => n.B).Distinct().Count() && combos >= levels * levels * levels && levels * levels * levels >= 8;
        IsCubeSeries = cube;
        if (!cube)
        {
            CubeData = null;
            return;
        }
        var measured = ColorPlotInputs().Select(r => r.Step.Name).ToHashSet();
        var points = nodes.Select(n => new Scatter3DPoint(n.R, n.G, n.B,
            Color.FromRgb((byte)Math.Round(n.R * 255), (byte)Math.Round(n.G * 255), (byte)Math.Round(n.B * 255)),
            measured.Contains(n.Step.Name), n.Step.Name,
            $"Signal R {F3(n.R * 100, "0.#")} % G {F3(n.G * 100, "0.#")} % B {F3(n.B * 100, "0.#")} %")).ToList();
        var edge = ChartTheme.Axis;
        var lines = new List<Scatter3DLine>();
        foreach (var (a, b) in new[]
        {
            ((0, 0, 0), (1, 0, 0)), ((0, 0, 0), (0, 1, 0)), ((0, 0, 0), (0, 0, 1)),
            ((1, 1, 1), (0, 1, 1)), ((1, 1, 1), (1, 0, 1)), ((1, 1, 1), (1, 1, 0)),
            ((1, 0, 0), (1, 1, 0)), ((1, 0, 0), (1, 0, 1)), ((0, 1, 0), (1, 1, 0)),
            ((0, 1, 0), (0, 1, 1)), ((0, 0, 1), (1, 0, 1)), ((0, 0, 1), (0, 1, 1)),
        })
        {
            lines.Add(new Scatter3DLine(a.Item1, a.Item2, a.Item3, b.Item1, b.Item2, b.Item3, edge));
        }
        CubeData = new Scatter3DData
        {
            Points = points,
            Lines = lines,
            Labels =
            [
                new Scatter3DLabel(1.08, 0, 0, "R", Color.Parse("#FF5252")),
                new Scatter3DLabel(0, 1.08, 0, "G", Color.Parse("#4CAF50")),
                new Scatter3DLabel(0, 0, 1.08, "B", Color.Parse("#42A5F5")),
                new Scatter3DLabel(1.06, 1.06, 1.06, "W"),
            ],
            Box = (0, 0, 0, 1, 1, 1),
            Footer = $"{points.Count} nodes · {nodes.Count(n => measured.Contains(n.Step.Name))} measured",
        };
    }
}
