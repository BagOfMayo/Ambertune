using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Ambertune.App.Infrastructure;

namespace Ambertune.App.Controls;

/// <summary>
/// The header of a song list's title column, where the artist sits under the title in the rows: two headers of their
/// own side by side, <b>Title</b> and <b>Artist</b>, each lighting up on its own, with its own sort arrow. A click on one
/// sorts by it (again: the other way round). The one the list is sorted by is bolder and has the arrow.
/// </summary>
public class SortPartsHeader : StackPanel
{
    private readonly Button _first = new();
    private readonly Button _second = new();
    private readonly TextBlock _firstText = new();
    private readonly TextBlock _secondText = new();
    private readonly TextBlock _firstArrow = Arrow();
    private readonly TextBlock _secondArrow = Arrow();
    private string? _pressed;

    public SortPartsHeader()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Build(_first, _firstText, _firstArrow, new Thickness(-8, 0, 0, 0));
        Build(_second, _secondText, _secondArrow, new Thickness(8, 0, 0, 0));
        _first.Click += (_, e) => SortBy(FirstPath, e);
        _second.Click += (_, e) => SortBy(SecondPath, e);
        Update();
    }

    public string FirstText { get; set; } = "Title";

    /// <summary>What the first header sorts by (the column's SortMemberPath then).</summary>
    public string FirstPath { get; set; } = "Title";

    public string SecondText { get; set; } = "Artist";

    public string SecondPath { get; set; } = "Artist";

    /// <summary>The header sorted by now (null: the list is sorted by another column, or not at all).</summary>
    public string? ActivePath { get; private set; }

    /// <summary>The headers' buttons (Title, Artist), for tests.</summary>
    public Button FirstButton => _first;

    public Button SecondButton => _second;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        Update();
    }

    /// <summary>The header clicked for this sort (then forgotten), or null (a click on the column's header beside them).</summary>
    public string? TakePressedPath()
    {
        var pressed = _pressed;
        _pressed = null;
        return pressed;
    }

    /// <summary>As if the header sorting by <paramref name="path"/> was clicked (the list sorts next).</summary>
    public void Press(string path) => _pressed = path;

    /// <summary>Shows which header the list is sorted by, and which way (null: neither).</summary>
    public void ShowActive(string? path, ListSortDirection? direction = null)
    {
        ActivePath = path == FirstPath || path == SecondPath ? path : null;
        var glyph = direction == ListSortDirection.Descending ? "" : "";
        _firstArrow.Text = ActivePath == FirstPath ? glyph : "";
        _secondArrow.Text = ActivePath == SecondPath ? glyph : "";
        Update();
    }

    private static TextBlock Arrow() => new()
    {
        FontSize = 9,
        Margin = new Thickness(6, 1, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private void Build(Button button, TextBlock text, TextBlock arrow, Thickness margin)
    {
        arrow.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(text);
        content.Children.Add(arrow);
        button.Content = content;
        button.Margin = margin;
        button.SetResourceReference(StyleProperty, "SortPartButtonStyle");
        Children.Add(button);
    }

    // A click on one header: the list sorts by it (the column's own header, around them, doesn't get the click).
    private void SortBy(string path, RoutedEventArgs e)
    {
        e.Handled = true;
        if (WindowHelpers.FindAncestor<DataGridColumnHeader>(this) is { Column: { } column }
            && WindowHelpers.FindAncestor<TrackDataGrid>(this) is { } grid)
        {
            grid.SortByPart(column, path);
        }
    }

    private void Update()
    {
        _firstText.Text = FirstText;
        _secondText.Text = SecondText;
        _first.ToolTip = $"Sort by {FirstText.ToLowerInvariant()}";
        _second.ToolTip = $"Sort by {SecondText.ToLowerInvariant()}";
        System.Windows.Automation.AutomationProperties.SetName(_first, $"Sort by {FirstText.ToLowerInvariant()}");
        System.Windows.Automation.AutomationProperties.SetName(_second, $"Sort by {SecondText.ToLowerInvariant()}");
        _firstText.FontWeight = ActivePath == FirstPath ? FontWeights.SemiBold : FontWeights.Normal;
        _secondText.FontWeight = ActivePath == SecondPath ? FontWeights.SemiBold : FontWeights.Normal;
    }

    public override string ToString() => $"{FirstText} | {SecondText}";
}
