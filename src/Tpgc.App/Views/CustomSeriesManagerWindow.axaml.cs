using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class CustomSeriesManagerWindow : Window
{
    public CustomSeriesManagerWindow()
    {
        InitializeComponent();
        PopupTitleBar.Apply(this);
        this.FindControl<Button>("CloseButton")!.Click += (_, _) => Close();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not CustomSeriesManagerViewModel model) return;
        model.ShowEditor = editor => new CustomSeriesEditorWindow { DataContext = editor }.ShowDialog<bool>(this);
        model.ShowImport = wizard => new CustomSeriesImportWindow { DataContext = wizard }.ShowDialog<bool>(this);
        model.PickSaveFile = (name, extension) => DialogFiles.SaveAsync(this, name, extension);
        model.PickOpenFile = (title, patterns) => DialogFiles.OpenAsync(this, title, patterns);
        model.CloseRequested += Close;
    }
}

/// <summary>Native file dialogs owned by a window.</summary>
internal static class DialogFiles
{
    public static async Task<string?> SaveAsync(TopLevel owner, string suggestedName, string extension)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save as",
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(extension.TrimStart('.').ToUpperInvariant() + " file") { Patterns = ["*" + extension] }],
        });
        return file?.TryGetLocalPath();
    }

    public static async Task<string?> OpenAsync(TopLevel owner, string title, string[] patterns)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(string.Join(", ", patterns)) { Patterns = patterns }, FilePickerFileTypes.All],
        });
        return files.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p is not null);
    }
}
