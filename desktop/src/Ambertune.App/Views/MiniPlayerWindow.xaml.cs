using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;

namespace Ambertune.App.Views;

/// <summary>
/// A small always-on-top player: the song, like, previous / play / next, the volume and the position. Right-click it to
/// hide parts (it gets smaller) or make its background see-through.
/// </summary>
public partial class MiniPlayerWindow : Window
{
    private readonly NowPlayingViewModel _nowPlaying;
    private DateTime _volumeClosedUtc;

    public MiniPlayerWindow(NowPlayingViewModel nowPlaying)
    {
        _nowPlaying = nowPlaying;
        InitializeComponent();
        DataContext = nowPlaying;
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
    }

    /// <summary>"Back to the full window" (the button, a double-click on the cover, Ctrl+M or Esc).</summary>
    public event EventHandler? ExpandRequested;

    /// <summary>Closing the mini player any other way (Alt+F4, the taskbar) means closing Ambertune.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Set when Ambertune itself closes the mini player.</summary>
    public bool AllowClose { get; set; }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // The button was already released.
            }
        }
    }

    private void OnCoverClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            ExpandRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnExpand(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke(this, EventArgs.Empty);

    private void OnMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Root.ContextMenu is not { } menu)
        {
            return;
        }

        menu.Items.Clear();
        MiniPlayerMenu.Fill(menu.Items, _nowPlaying.MiniOptions, "Back to the full window", "",
            () => ExpandRequested?.Invoke(this, EventArgs.Empty));
    }

    // The volume opens above the button that was clicked; pressing that button again closes it.
    private void OnVolumeClick(object sender, RoutedEventArgs e)
    {
        if (VolumePopup.IsOpen)
        {
            VolumePopup.IsOpen = false; // from the keyboard (a mouse click outside closes it by itself)
            return;
        }

        if (DateTime.UtcNow - _volumeClosedUtc < TimeSpan.FromMilliseconds(250))
        {
            return; // this click's press just closed it
        }

        VolumePopup.PlacementTarget = (UIElement)sender;
        VolumePopup.HorizontalOffset = -(150 - ((FrameworkElement)sender).ActualWidth) / 2;
        VolumePopup.IsOpen = true;
    }

    private void OnVolumePopupClosed(object? sender, EventArgs e) => _volumeClosedUtc = DateTime.UtcNow;

    private void OnVolumeWheel(object sender, MouseWheelEventArgs e)
    {
        var player = _nowPlaying.Player;
        player.Volume = Math.Clamp(Math.Round(player.Volume + (Math.Sign(e.Delta) * 0.05), 2), 0, 1);
        e.Handled = true;
    }

    /// <summary>The size it will have once shown (it follows what it shows), for placing it before that.</summary>
    public Size MeasureSize()
    {
        Dispatcher.Invoke(DispatcherPriority.Loaded, () => { }); // bindings first (what's shown decides the size)
        var content = (UIElement)Content;
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = content.DesiredSize;
        return size.Width > 0 && size.Height > 0 ? size : new Size(400, 98);
    }

    // No shortcuts of its own (keys only reach it while it's the active window; the global shortcuts work from
    // anywhere). Space and Enter are swallowed so they don't press the last button clicked (e.g. "back to the full window").
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key is Key.Space or Key.Enter)
        {
            e.Handled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!AllowClose)
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        }
    }
}
