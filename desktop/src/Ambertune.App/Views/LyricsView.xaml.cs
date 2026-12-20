using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ambertune.App.Infrastructure;
using Ambertune.App.ViewModels;

namespace Ambertune.App.Views;

/// <summary>
/// The lyrics page. For time-stamped lyrics it glides to the line being sung, keeping it a little above the middle; after
/// you scroll yourself it leaves the view alone for a few seconds.
/// </summary>
public partial class LyricsView : UserControl
{
    private static readonly TimeSpan GlideTime = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan HandsOff = TimeSpan.FromSeconds(4);

    private LyricsViewModel? _viewModel;
    private DateTime _manualUntil;
    private double _glideFrom;
    private double _glideTo;
    private DateTime _glideStart;
    private bool _gliding;

    public LyricsView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.CurrentLineChanged -= OnCurrentLineChanged;
            }

            _viewModel = e.NewValue as LyricsViewModel;
            if (_viewModel is not null)
            {
                _viewModel.CurrentLineChanged += OnCurrentLineChanged;
            }
        };

        // Your own scrolling wins for a moment.
        SyncedScroller.PreviewMouseWheel += (_, _) => TakeOver();
        SyncedScroller.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (WindowHelpers.FindAncestor<ScrollBar>(e.OriginalSource as DependencyObject) is not null)
            {
                TakeOver();
            }
        };

        // Room below the last line, so it too can come up to the middle.
        SyncedScroller.SizeChanged += (_, _) => LineList.Margin = new Thickness(0, 12, 12, Math.Max(40, SyncedScroller.ActualHeight * 0.55));
        Unloaded += (_, _) => StopGlide();
    }

    private void TakeOver()
    {
        _manualUntil = DateTime.Now + HandsOff;
        StopGlide();
    }

    private void OnCurrentLineChanged(object? sender, bool jump) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ScrollToCurrent(jump)); // after the new lines are laid out

    private void ScrollToCurrent(bool jump)
    {
        if (_viewModel is not { IsSynced: true } viewModel || !IsVisible || (!jump && DateTime.Now < _manualUntil))
        {
            return;
        }

        double target = 0;
        if (viewModel.CurrentIndex >= 0 && LineList.ItemContainerGenerator.ContainerFromIndex(viewModel.CurrentIndex) is FrameworkElement line)
        {
            var top = line.TransformToAncestor(LineList).Transform(new Point(0, 0)).Y + LineList.Margin.Top;
            target = top + line.ActualHeight / 2 - SyncedScroller.ViewportHeight * 0.4;
        }

        target = Math.Clamp(target, 0, SyncedScroller.ScrollableHeight);
        if (jump)
        {
            StopGlide();
            _manualUntil = DateTime.MinValue;
            SyncedScroller.ScrollToVerticalOffset(target);
            return;
        }

        _glideFrom = SyncedScroller.VerticalOffset;
        _glideTo = target;
        _glideStart = DateTime.Now;
        if (!_gliding)
        {
            _gliding = true;
            CompositionTarget.Rendering += OnFrame;
        }
    }

    // One frame of the glide (eased out).
    private void OnFrame(object? sender, EventArgs e)
    {
        var t = Math.Min(1, (DateTime.Now - _glideStart) / GlideTime);
        var eased = 1 - Math.Pow(1 - t, 3);
        SyncedScroller.ScrollToVerticalOffset(_glideFrom + (_glideTo - _glideFrom) * eased);
        if (t >= 1)
        {
            StopGlide();
        }
    }

    private void StopGlide()
    {
        if (_gliding)
        {
            _gliding = false;
            CompositionTarget.Rendering -= OnFrame;
        }
    }
}
