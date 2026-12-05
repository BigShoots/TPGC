using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class SessionPageView : UserControl
{
    public SessionPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is SessionPageViewModel model)
        {
            model.PickSaveFile = PickSaveFileAsync;
            model.PickOpenFile = PickOpenFileAsync;
        }
    }

    private async Task<string?> PickSaveFileAsync(string suggestedName, string extension)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export HCFR session",
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("HCFR session") { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    private async Task<string?> PickOpenFileAsync(string extension)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return null;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import HCFR session",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("HCFR session") { Patterns = ["*" + extension] }],
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
