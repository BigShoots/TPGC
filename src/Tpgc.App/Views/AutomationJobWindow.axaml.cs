using Avalonia.Controls;
using Avalonia.Interactivity;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

/// <summary>Edits one automation job or recipe; closes with the job, or null when cancelled.</summary>
public partial class AutomationJobWindow : Window
{
    public AutomationJobWindow()
    {
        InitializeComponent();
        PopupTitleBar.Apply(this);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AutomationJobEditorViewModel editor && editor.Accept() is { } job) Close(job);
    }
}
