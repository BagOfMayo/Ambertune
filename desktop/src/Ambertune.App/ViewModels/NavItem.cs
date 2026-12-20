using CommunityToolkit.Mvvm.ComponentModel;

namespace Ambertune.App.ViewModels;

/// <summary>A sidebar entry: title, Segoe MDL2 glyph and the page view model it shows.</summary>
public sealed partial class NavItem(string title, string icon, object page) : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Small count shown next to the title (jobs in progress on a tool page); null hides it.</summary>
    [ObservableProperty]
    private string? _badge;

    public string Title { get; } = title;

    public string Icon { get; } = icon;

    public object Page { get; } = page;
}
