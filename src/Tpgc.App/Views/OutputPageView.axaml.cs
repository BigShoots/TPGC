using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Tpgc.App.ViewModels;

namespace Tpgc.App.Views;

public partial class OutputPageView : UserControl
{
    public OutputPageView()
    {
        InitializeComponent();
    }

    // The form follows the device only while it is on screen.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is OutputPageViewModel page) page.IsShown = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (DataContext is OutputPageViewModel page) page.IsShown = false;
    }

    protected override void OnDataContextChanged(System.EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is OutputPageViewModel page && this.IsAttachedToVisualTree()) page.IsShown = true;
    }
}
