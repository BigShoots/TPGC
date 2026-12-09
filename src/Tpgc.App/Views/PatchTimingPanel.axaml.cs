using Avalonia.Controls;

namespace Tpgc.App.Views;

/// <summary>
/// The shared patch size, pattern delay and meter delay in a workspace's side pane. Its data context is the
/// application's one Measurement Options instance, so every pane and the Pattern Generator window agree.
/// </summary>
public partial class PatchTimingPanel : UserControl
{
    public PatchTimingPanel()
    {
        InitializeComponent();
    }
}
