using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Ambertune.App.Controls;

/// <summary>One step of the tour: what it says, and the part of the window it points at (null: a card in the middle).</summary>
/// <param name="Enter">Run when the step shows (it may open the page it's about).</param>
public sealed record TourStep(string Title, string Text, Func<FrameworkElement?>? Target = null, Action? Enter = null);

/// <summary>
/// The short tour: the window dims except for the part a step is about (lit, with an accent ring), and a card next to it
/// says what it is, with Back, Next and Skip. Esc skips; Enter or → goes on; ← goes back. Clicks on the dimmed window do
/// nothing while it shows.
/// </summary>
public sealed class TourOverlay : Grid
{
    private const double Gap = 6; // room around the lit part
    private const double CardWidth = 340;
    private readonly System.Windows.Shapes.Path _dim = new();
    private readonly Border _ring = new() { BorderThickness = new Thickness(2), IsHitTestVisible = false };
    private readonly Canvas _canvas = new();
    private readonly Border _card = new() { Width = CardWidth, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(20, 18, 20, 16) };
    private readonly TextBlock _title = new() { FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), LineHeight = 20 };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly Button _back = new() { Content = "Back", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(16, 6, 16, 6) };
    private readonly Button _next = new() { Content = "Next", Padding = new Thickness(18, 6, 18, 6), IsDefault = true };
    private readonly Button _skip = new() { Content = "Skip tour", Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<TourStep> _steps = [];
    private Rect? _hole;

    public TourOverlay()
    {
        Visibility = Visibility.Collapsed;
        Focusable = true;
        Background = Brushes.Transparent; // takes the clicks meant for the window under it
        _dim.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TourDimBrush");
        _ring.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        _card.SetResourceReference(Border.BackgroundProperty, "PopupBrush");
        _card.SetResourceReference(Border.BorderBrushProperty, "PopupBorderBrush");
        _card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.35 };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _count.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _back.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
        _next.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        _skip.SetResourceReference(StyleProperty, "LinkButtonStyle");
        AutomationPropertiesHelper(_card, "Tour");

        var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_count, Dock.Left);
        buttons.Children.Add(_count);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(right, Dock.Right);
        right.Children.Add(_skip);
        right.Children.Add(_back);
        right.Children.Add(_next);
        buttons.Children.Add(right);
        _card.Child = new StackPanel { Children = { _title, _text, buttons } };

        _canvas.Children.Add(_ring);
        _canvas.Children.Add(_card);
        Children.Add(_dim);
        Children.Add(_canvas);

        _next.Click += (_, _) => Go(Index + 1);
        _back.Click += (_, _) => Go(Index - 1);
        _skip.Click += (_, _) => Finish();
        SizeChanged += (_, _) => Place(animate: false);
    }

    /// <summary>The step showing (0-based).</summary>
    public int Index { get; private set; }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>The steps' count.</summary>
    public int Count => _steps.Count;

    /// <summary>The card (tests read its text and press its buttons).</summary>
    public Border Card => _card;

    public Button NextButton => _next;

    public Button BackButton => _back;

    public Button SkipButton => _skip;

    /// <summary>The lit part, in the overlay's coordinates (null: none).</summary>
    public Rect? Hole => _hole;

    /// <summary>Raised when the tour ends (done or skipped).</summary>
    public event EventHandler? Closed;

    public void Start(IReadOnlyList<TourStep> steps)
    {
        _steps = steps;
        Visibility = Visibility.Visible;
        Go(0);
        Dispatcher.BeginInvoke(() => _next.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    public void Go(int index)
    {
        if (index >= _steps.Count)
        {
            Finish();
            return;
        }

        Index = Math.Max(0, index);
        var step = _steps[Index];
        _title.Text = step.Title;
        _text.Text = step.Text;
        _count.Text = $"{Index + 1} of {_steps.Count}";
        _back.Visibility = Index == 0 ? Visibility.Collapsed : Visibility.Visible;
        _skip.Visibility = Index == _steps.Count - 1 ? Visibility.Collapsed : Visibility.Visible;
        _next.Content = Index == 0 ? "Show me" : Index == _steps.Count - 1 ? "Done" : "Next";
        if (step.Enter is { } enter)
        {
            enter();
            UpdateLayout(); // (the page it opened is measured before the part is lit)
        }

        Place(animate: IsLoaded);
    }

    public void Finish()
    {
        if (!IsOpen)
        {
            return;
        }

        Visibility = Visibility.Collapsed;
        _hole = null;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        switch (e.Key)
        {
            case Key.Escape:
                Finish();
                e.Handled = true;
                break;
            case Key.Right:
                Go(Index + 1);
                e.Handled = true;
                break;
            case Key.Left when Index > 0:
                Go(Index - 1);
                e.Handled = true;
                break;
        }
    }

    // The lit part and the card next to it (below, above, right or left of it: where it fits; in the middle with no target).
    private void Place(bool animate)
    {
        if (!IsOpen || ActualWidth <= 0 || _steps.Count == 0)
        {
            return;
        }

        var size = new Rect(0, 0, ActualWidth, ActualHeight);
        var target = _steps[Index].Target?.Invoke();
        _hole = null;
        if (target is { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 })
        {
            var bounds = target.TransformToVisual(this).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            bounds.Inflate(Gap, Gap);
            bounds.Intersect(new Rect(2, 2, size.Width - 4, size.Height - 4));
            if (!bounds.IsEmpty)
            {
                _hole = bounds;
            }
        }

        var full = new RectangleGeometry(size);
        _dim.Data = _hole is { } hole
            ? new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(hole, 8, 8))
            : full;
        _ring.Visibility = _hole is null ? Visibility.Collapsed : Visibility.Visible;
        if (_hole is { } h)
        {
            _ring.Width = h.Width;
            _ring.Height = h.Height;
            _ring.CornerRadius = new CornerRadius(8);
            Canvas.SetLeft(_ring, h.Left);
            Canvas.SetTop(_ring, h.Top);
        }

        _card.Measure(new Size(CardWidth, double.PositiveInfinity));
        var card = _card.DesiredSize;
        var spot = CardSpot(_hole, card, size);
        if (animate)
        {
            _card.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(spot.X, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase() });
            _card.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(spot.Y, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase() });
        }
        else
        {
            _card.BeginAnimation(Canvas.LeftProperty, null);
            _card.BeginAnimation(Canvas.TopProperty, null);
            Canvas.SetLeft(_card, spot.X);
            Canvas.SetTop(_card, spot.Y);
        }
    }

    /// <summary>Where the card goes: next to the lit part where there's room (below, above, right, left), else over it.</summary>
    public static Point CardSpot(Rect? hole, Size card, Rect area)
    {
        const double margin = 14;
        if (hole is not { } h)
        {
            return new Point((area.Width - card.Width) / 2, (area.Height - card.Height) / 2);
        }

        double ClampX(double x) => Math.Clamp(x, margin, Math.Max(margin, area.Width - card.Width - margin));
        double ClampY(double y) => Math.Clamp(y, margin, Math.Max(margin, area.Height - card.Height - margin));
        if (area.Height - h.Bottom >= card.Height + 2 * margin)
        {
            return new Point(ClampX(h.Left), h.Bottom + margin);
        }

        if (h.Top >= card.Height + 2 * margin)
        {
            return new Point(ClampX(h.Left), h.Top - margin - card.Height);
        }

        if (area.Width - h.Right >= card.Width + 2 * margin)
        {
            return new Point(h.Right + margin, ClampY(h.Top));
        }

        if (h.Left >= card.Width + 2 * margin)
        {
            return new Point(h.Left - margin - card.Width, ClampY(h.Top));
        }

        // A big part (the page): the card sits inside it, near its top left.
        return new Point(ClampX(h.Left + 2 * margin), ClampY(h.Top + 2 * margin));
    }

    private static void AutomationPropertiesHelper(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);
}
