using System.Linq;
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

    private async Task<bool> ShowGreyEditorAsync(GreyProfileEditorViewModel editor)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        var window = new GreyProfileEditorWindow { DataContext = editor };
        return await window.ShowDialog<bool>(owner);
    }
}
