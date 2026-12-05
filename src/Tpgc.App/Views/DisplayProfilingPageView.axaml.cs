using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class DisplayProfilingPageView : UserControl
{
    public DisplayProfilingPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is DisplayProfilingPageViewModel model) model.PickSaveFile = PickSaveFileAsync;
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
