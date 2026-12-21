using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class MeterProfilingPageView : UserControl
{
    public MeterProfilingPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MeterProfilingPageViewModel model)
        {
            model.PickOpenFile = PickOpenFileAsync;
            model.PickSaveFile = PickSaveFileAsync;
            if (this.IsAttachedToVisualTree()) ScheduleScan();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ScheduleScan();
    }

    private void ScheduleScan()
    {
        // The initial tab can attach while its window is still being constructed.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsEffectivelyVisible && this.IsAttachedToVisualTree() && DataContext is MeterProfilingPageViewModel model)
                model.OnShown();
        }, DispatcherPriority.Background);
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

    private async Task<string?> PickSaveFileAsync(string suggestedName, string extension)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save " + extension,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(extension + " file") { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }
}
