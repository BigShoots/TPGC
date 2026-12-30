using System;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class PastReportsWindow : Window
{
    public PastReportsWindow()
    {
        InitializeComponent();
        PopupTitleBar.Apply(this);
        this.FindControl<Button>("CloseButton")!.Click += (_, _) => Close();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is PastReportsViewModel model)
            model.PickSaveFile = async name => (await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = name,
                DefaultExtension = "html",
                FileTypeChoices = [new FilePickerFileType("HTML") { Patterns = ["*.html"] }],
            }))?.TryGetLocalPath();
    }
}
