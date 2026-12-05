using System.Collections.Generic;
using System.Linq;
using Tpgc.App.Controls;
using Tpgc.Calibration.Reports;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class CalibrationPageView : UserControl
{
    public CalibrationPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is CalibrationPageViewModel model)
        {
            model.PickSaveFile = PickSaveFileAsync;
            model.PickOpenFile = PickOpenFileAsync;
            model.ShowGreyEditor = ShowGreyEditorAsync;
            model.ShowCustomSeriesManager = ShowCustomSeriesManagerAsync;
            model.ShowReportDialog = ShowReportDialogAsync;
            model.RenderReportCharts = RenderReportCharts;
        }
    }

    private async Task<string?> PickSaveFileAsync(string suggestedName, string extension)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as",
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(extension.TrimStart('.').ToUpperInvariant() + " file") { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    private async void OnChartPoint(object? sender, double stimulus)
    {
        if (DataContext is CalibrationPageViewModel model) await model.SelectChartStimulusAsync(stimulus);
    }

    private async void OnChartLabel(object? sender, string label)
    {
        if (DataContext is CalibrationPageViewModel model) await model.SelectChartLabelAsync(label);
    }

    private async void OnThumbPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: PatchThumb thumb } || DataContext is not CalibrationPageViewModel model) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        var mods = e.KeyModifiers;
        await model.ClickThumbAsync(thumb,
            mods.HasFlag(Avalonia.Input.KeyModifiers.Control) || mods.HasFlag(Avalonia.Input.KeyModifiers.Meta),
            mods.HasFlag(Avalonia.Input.KeyModifiers.Shift));
    }

    private async Task<string?> PickOpenFileAsync(string title, string[] patterns)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(string.Join(", ", patterns)) { Patterns = patterns }],
        });
        return files.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p is not null);
    }

    private async Task<bool> ShowReportDialogAsync(ReportDialogViewModel dialog)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        return await new ReportDialogWindow { DataContext = dialog }.ShowDialog<bool>(owner);
    }

    /// <summary>The report pictures of a series, drawn by the same chart controls as the page.</summary>
    private static IReadOnlyList<ReportImage> RenderReportCharts(ReportSnapshot s)
    {
        var images = new List<ReportImage>();
        void Line(string title, ChartData? data)
        {
            if (data is not null) images.Add(new ReportImage(title, ChartImage.Render(new LineChart { Data = data }, 640, 340)));
        }
        void Bars(string title, BarChartData? data, bool wide = false)
        {
            if (data is not null) images.Add(new ReportImage(title, ChartImage.Render(new BarChart { Data = data }, wide ? 1300 : 640, 340), wide));
        }
        if (!s.IsColor)
        {
            Line("Luminance", s.Luminance);
            Line("RGB balance (%)", s.Balance);
            Line(s.GammaTitle, s.Gamma);
            Line("EOTF", s.Eotf);
            Bars(s.GreyErrorTitle, s.GreyError, wide: s.Eotf is null);
        }
        else
        {
            if (s.Cie is not null) images.Add(new ReportImage("Chromaticity (CIE 1931)", ChartImage.Render(new CieChart { Data = s.Cie }, 640, 560)));
            Bars(s.ColorErrorTitle, s.ColorError, wide: s.Readings > 12);
        }
        return images;
    }

    private async Task ShowCustomSeriesManagerAsync(CustomSeriesManagerViewModel manager)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        await new CustomSeriesManagerWindow { DataContext = manager }.ShowDialog(owner);
    }

    private async Task<bool> ShowGreyEditorAsync(GreyProfileEditorViewModel editor)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        var window = new GreyProfileEditorWindow { DataContext = editor };
        return await window.ShowDialog<bool>(owner);
    }
}
