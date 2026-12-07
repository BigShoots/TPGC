using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tpgc.App.Controls;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class CalibrationPageView
{
    private bool _syncingPatchScroll;
    private bool _patchChartRefreshQueued;

    private void OnThumbScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        var resized = e.ExtentDelta.X != 0 || e.ViewportDelta.X != 0;
        if (resized && DataContext is CalibrationPageViewModel model)
            RevealLivePatch(model);
        if (resized || e.OffsetDelta.X != 0)
            SyncPatchViewport();
    }

    private void RevealLivePatch(CalibrationPageViewModel model)
    {
        var width = ThumbScroll.Viewport.Width;
        if (width <= 0 || ThumbScroll.Extent.Width - width <= 1) return;
        var thumb = model.IsGreyscaleTab && model.LiveStimulus is { } stimulus
            ? model.Thumbs.FirstOrDefault(t => t.Step.StimulusPercent is { } level && Math.Abs(level - stimulus) < 1e-6)
            : model.IsColorTab && model.LiveBar is { } label
                ? model.Thumbs.FirstOrDefault(t => t.Label == label)
                : null;
        if (thumb is null) return;

        var tileWidth = PatchThumbnailPanel.TileWidth(width, model.Thumbs.Count);
        double left = thumb.Index * (tileWidth + PatchThumbnailPanel.Spacing);
        double right = left + tileWidth;
        double offset = ThumbScroll.Offset.X;
        // Move just far enough to reveal the whole patch. The existing scroll handler updates the charts.
        var target = left < offset ? left : Math.Max(offset, right - width);
        if (Math.Abs(target - offset) > 0.01)
            ThumbScroll.Offset = ThumbScroll.Offset.WithX(target);
    }

    private void OnPatchScrollValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingPatchScroll || sender is not ScrollBar { IsVisible: true }) return;
        ThumbScroll.Offset = ThumbScroll.Offset.WithX(e.NewValue);
        SyncPatchViewport();
    }

    private void SyncPatchViewport()
    {
        if (_syncingPatchScroll || DataContext is not CalibrationPageViewModel model) return;
        var viewport = ThumbScroll.Viewport.Width;
        var max = Math.Max(0, ThumbScroll.Extent.Width - viewport);
        var show = (model.IsGreyscaleTab || model.IsColorTab) && viewport > 0 && max > 1;
        var pitch = PatchThumbnailPanel.TileWidth(viewport, model.Thumbs.Count) + PatchThumbnailPanel.Spacing;
        _syncingPatchScroll = true;
        try
        {
            foreach (var bar in this.GetVisualDescendants().OfType<ScrollBar>().Where(b => b.Classes.Contains("patchscroll")))
            {
                bar.Maximum = max;
                bar.ViewportSize = viewport;
                bar.SmallChange = pitch;
                bar.LargeChange = viewport;
                bar.Value = Math.Clamp(ThumbScroll.Offset.X, 0, max);
                bar.IsVisible = show;
            }
        }
        finally
        {
            _syncingPatchScroll = false;
        }
        RefreshPatchCharts();
    }

    private void QueuePatchChartRefresh()
    {
        if (_patchChartRefreshQueued) return;
        _patchChartRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _patchChartRefreshQueued = false;
            RefreshPatchCharts();
        });
    }

    private IReadOnlyList<PatchThumb>? VisibleThumbs(CalibrationPageViewModel model)
    {
        var width = ThumbScroll.Viewport.Width;
        var offset = ThumbScroll.Offset.X;
        if (width <= 0 || ThumbScroll.Extent.Width - width <= 1 || model.Thumbs.Count == 0) return null;
        var pitch = PatchThumbnailPanel.TileWidth(width, model.Thumbs.Count) + PatchThumbnailPanel.Spacing;
        int first = Math.Clamp((int)Math.Floor((offset + PatchThumbnailPanel.Spacing) / pitch), 0, model.Thumbs.Count - 1);
        int end = Math.Clamp((int)Math.Ceiling((offset + width) / pitch), first + 1, model.Thumbs.Count);
        return model.Thumbs.Skip(first).Take(end - first).ToList();
    }

    private void RefreshPatchCharts()
    {
        if (DataContext is not CalibrationPageViewModel model) return;
        var visible = VisibleThumbs(model);
        if (model.IsGreyscaleTab)
        {
            var levels = visible?.Select(t => t.Step.StimulusPercent).OfType<double>().Distinct().OrderBy(x => x).ToArray();
            LuminanceChartControl.Data = VisibleLine(model.LuminanceChart, levels);
            EotfChartControl.Data = VisibleLine(model.EotfChart, levels);
            BalanceChartControl.Data = VisibleLine(model.BalanceChart, levels);
            GammaChartControl.Data = VisibleLine(model.GammaChart, levels);
            ErrorChartControl.Data = levels is { Length: > 0 } && model.ErrorChart is { } errors
                ? errors with { Bars = VisibleBars(errors, levels.Select(x => x.ToString("0.#", CultureInfo.InvariantCulture))) }
                : model.ErrorChart;
        }
        else if (model.IsColorTab)
        {
            var cie = model.CieData;
            // Saved runs can contain patches outside the selected preset. Keep every recorded
            // reading inspectable when that preset cannot represent the run.
            if (visible is not null && model.ShowingSavedColorSeries && cie is not null)
            {
                var available = model.Thumbs.Select(t => t.Label).ToHashSet(StringComparer.Ordinal);
                if (cie.Points.Any(p => !available.Contains(p.Name))) visible = null;
            }
            var names = visible?.Select(t => t.Label).ToHashSet(StringComparer.Ordinal);
            CubeChartControl.Data = VisibleScatter(model.CubeData, names);
            var data = model.DeltaEBars ?? new BarChartData { Guides = BarChartData.ErrorGuides };
            var planned = visible ?? model.Thumbs;
            var targets = planned.ToLookup(t => t.Label, StringComparer.Ordinal);
            var labels = planned.Select(t => t.Label);
            if (visible is null)
            {
                // Keep additional measurements from a saved run whose patches differ from the preset.
                labels = labels.Concat(data.Bars.Where(bar => !targets.Contains(bar.Label)).Select(bar => bar.Label));
            }
            var gamutTargets = cie?.Points.ToLookup(p => p.Name, StringComparer.Ordinal);
            DeltaEBarsControl.Data = data with
            {
                Bars = VisibleBars(data, labels)
                    .Select(bar => bar with
                    {
                        Target = bar.Target ?? gamutTargets?[bar.Label].FirstOrDefault()?.Color
                            ?? targets[bar.Label].FirstOrDefault()?.DisplayColor,
                        Actual = null,
                    }).ToList(),
            };
        }
    }

    private static ChartData? VisibleLine(ChartData? data, double[]? levels)
    {
        if (data is null || levels is not { Length: > 0 }) return data;
        var first = levels[0];
        var last = levels[^1];
        bool InRange(double x) => x >= first - 1e-9 && x <= last + 1e-9;
        return data with
        {
            XMin = first == last ? first - 0.5 : first,
            XMax = first == last ? last + 0.5 : last,
            XTicks = levels,
            InteractionSteps = levels,
            PatchSlots = data.PatchSlots is null ? null : levels,
            Lines = data.Lines.Select(line => line with { Points = line.Points.Where(p => InRange(p.X)).ToList() }).ToList(),
            ErrorBars = data.ErrorBars?.Where(bar => InRange(bar.X)).ToList(),
            ZeroLuminanceSteps = data.ZeroLuminanceSteps.Where(InRange).ToList(),
        };
    }

    private static IReadOnlyList<ChartBar> VisibleBars(BarChartData data, IEnumerable<string> labels)
    {
        var bars = data.Bars.ToLookup(b => b.Label, StringComparer.Ordinal);
        return labels.Select(label => bars[label].FirstOrDefault()
            ?? new ChartBar(label, null, ChartTheme.Axis)).ToList();
    }

    private static Scatter3DData? VisibleScatter(Scatter3DData? data, IReadOnlySet<string>? names)
    {
        if (data is null || names is null) return data;
        return data with
        {
            Points = data.Points.Where(p => names.Contains(p.Name)).ToList(),
            Lines = data.Lines.Where(line => (line.MeasurementName ?? line.TargetName) is not { } name || names.Contains(name)).ToList(),
        };
    }
}
