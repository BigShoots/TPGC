using Avalonia.Controls;

namespace Tpgc.App.Views;

public partial class ReportDialogWindow : Window
{
    public ReportDialogWindow()
    {
        InitializeComponent();
        PopupTitleBar.Apply(this);
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => Close(false);
        this.FindControl<Button>("GenerateButton")!.Click += (_, _) => Close(true);
    }
}
