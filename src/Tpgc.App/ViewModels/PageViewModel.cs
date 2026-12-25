using CommunityToolkit.Mvvm.ComponentModel;

namespace Tpgc.App.ViewModels;

/// <summary>One workspace in the sidebar.</summary>
public abstract partial class PageViewModel : ViewModelBase
{
    /// <summary>False while an automation batch uses the TV and meter this page would need.</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; set; } = true;

    public abstract string Title { get; }

    /// <summary>Path data for the sidebar icon (24 by 24 units).</summary>
    public abstract string Icon { get; }
}

/// <summary>A workspace that has not been built yet.</summary>
public sealed class PlaceholderPageViewModel(string title, string icon, string summary) : PageViewModel
{
    public override string Title { get; } = title;
    public override string Icon { get; } = icon;
    public string Summary { get; } = summary;
}
