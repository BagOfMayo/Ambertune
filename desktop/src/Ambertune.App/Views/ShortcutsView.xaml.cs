using System.Windows.Controls;
using System.Windows.Input;

namespace Ambertune.App.Views;

/// <summary>The keyboard shortcuts page. Esc in its search box clears the search.</summary>
public partial class ShortcutsView : UserControl
{
    public ShortcutsView()
    {
        InitializeComponent();
        SearchBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && SearchBox.Text.Length > 0)
            {
                SearchBox.Clear();
                e.Handled = true;
            }
        };
    }
}
