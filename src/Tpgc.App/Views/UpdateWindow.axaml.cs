using System;
using Avalonia.Controls;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

/// <summary>Help, Check for Updates.</summary>
public partial class UpdateWindow : Window
{
    public UpdateWindow()
    {
        InitializeComponent();
        PopupTitleBar.Apply(this);
        this.FindControl<Button>("CloseButton")!.Click += (_, _) => Close();
        Opened += async (_, _) =>
        {
            if (DataContext is UpdateViewModel model) await model.CheckAsync();
        };
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
    }
}
