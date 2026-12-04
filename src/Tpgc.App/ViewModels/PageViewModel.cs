namespace Tpgc.App.ViewModels;

/// <summary>One workspace in the sidebar.</summary>
public abstract class PageViewModel : ViewModelBase
{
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
