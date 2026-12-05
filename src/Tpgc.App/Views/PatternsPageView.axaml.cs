using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Tpgc.App.ViewModels;
using Tpgc.Core.Patterns;

namespace Tpgc.App.Views;

public partial class PatternsPageView : UserControl
{
    public PatternsPageView()
    {
        InitializeComponent();
    }

    private async void OnAddFiles(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PatternsPageViewModel model || TopLevel.GetTopLevel(this) is not { } top) return;
        static string[] Patterns(System.Collections.Generic.IEnumerable<string> extensions) => extensions.Select(x => "*" + x).ToArray();
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add images or videos",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Images and videos") { Patterns = Patterns(DiagnosticAssets.ImageExtensions.Concat(DiagnosticAssets.VideoExtensions)) },
                new FilePickerFileType("Images") { Patterns = Patterns(DiagnosticAssets.ImageExtensions) },
                new FilePickerFileType("Videos") { Patterns = Patterns(DiagnosticAssets.VideoExtensions) },
            ],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => p is not null).Select(p => p!).ToList();
        if (paths.Count > 0) model.AddFiles(paths);
    }
}
