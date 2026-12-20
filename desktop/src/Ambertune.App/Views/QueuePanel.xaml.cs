using System.Windows;
using System.Windows.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;

namespace Ambertune.App.Views;

/// <summary>
/// The queue as a panel that slides in from the right over the page (the player bar's queue button). Reordering,
/// removing and playing are handled by <see cref="EditableList"/>; the row menu by <see cref="QueueMenu"/>.
/// </summary>
public partial class QueuePanel : UserControl
{
    public QueuePanel()
    {
        InitializeComponent();
        QueueMenu.Attach(UpNextList, () => DataContext as QueueViewModel);

        // Songs dragged onto Next up go in where its line shows (EditableList); nothing else on the panel takes drops.
    }

    /// <summary>The panel's ✕ (or Esc).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>"Open the Queue page": the whole page instead of the panel.</summary>
    public event EventHandler? OpenPageRequested;

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnOpenPageClick(object sender, RoutedEventArgs e) => OpenPageRequested?.Invoke(this, EventArgs.Empty);
}
