using System.Windows.Controls;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;

namespace Ambertune.App.Views;

/// <summary>Queue page. Reordering, removing and playing are handled by <see cref="EditableList"/>; the row menu by <see cref="QueueMenu"/>.</summary>
public partial class QueueView : UserControl
{
    public QueueView()
    {
        InitializeComponent();
        QueueMenu.Attach(UpNextList, () => DataContext as QueueViewModel);
    }
}
