using Avalonia.Controls;
using Avalonia.Interactivity;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class GreyProfileEditorWindow : Window
{
    public GreyProfileEditorWindow()
    {
        InitializeComponent();
        PopupTitleBar.Apply(this);
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => Close(false);
        this.FindControl<Button>("SaveButton")!.Click += OnSave;
    }

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (DataContext is GreyProfileEditorViewModel model && model.Save()) Close(true);
    }
}
