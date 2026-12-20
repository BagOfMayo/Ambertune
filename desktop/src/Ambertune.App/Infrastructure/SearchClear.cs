using System.Windows.Controls;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace Ambertune.App.Infrastructure;

/// <summary>The X in the search boxes: empties the box (as deleting the text would, so the list shows everything again).</summary>
public static class SearchClear
{
    public static ICommand Command { get; } = new RelayCommand<TextBox>(Clear);

    public static void Clear(TextBox? box)
    {
        if (box is null)
        {
            return;
        }

        box.Clear(); // the box's binding passes the empty text on, as for typing
        box.Focus(); // ready for a new search
    }
}
