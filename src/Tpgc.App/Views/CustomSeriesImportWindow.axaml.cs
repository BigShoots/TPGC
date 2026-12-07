using System;
using Avalonia.Controls;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class CustomSeriesImportWindow : Window
{
    public CustomSeriesImportWindow()
    {
        InitializeComponent();
        PopupTitleBar.Apply(this);
        this.FindControl<Button>("CloseButton")!.Click += (_, _) => Close(false);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not CustomSeriesImportViewModel model) return;
        model.PickOpenFile = (title, patterns) => DialogFiles.OpenAsync(this, title, patterns);
        model.Imported += () => Close(true);
    }
}
