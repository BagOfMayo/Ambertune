using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Ambertune.App.Controls;

/// <summary>
/// Slider for seek and volume bars. Clicking jumps to the clicked point and keeps dragging from there,
/// <see cref="IsDragging"/> reports an active drag (bind it OneWayToSource), and the final value is
/// passed to <see cref="CommitCommand"/> when the user lets go.
/// </summary>
public class MediaSlider : Slider
{
    public static readonly DependencyProperty IsDraggingProperty = DependencyProperty.Register(
        nameof(IsDragging), typeof(bool), typeof(MediaSlider), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty CommitCommandProperty = DependencyProperty.Register(
        nameof(CommitCommand), typeof(ICommand), typeof(MediaSlider));

    /// <summary>Amount the mouse wheel changes the value per notch (0 disables the wheel).</summary>
    public static readonly DependencyProperty WheelStepProperty = DependencyProperty.Register(
        nameof(WheelStep), typeof(double), typeof(MediaSlider), new PropertyMetadata(0d));

    private static readonly DependencyPropertyKey FillWidthPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(FillWidth), typeof(double), typeof(MediaSlider), new PropertyMetadata(0d));

    /// <summary>
    /// How wide the filled part of the bar is: the value's share of the whole width, so the end of a song (or full
    /// volume) fills it completely. The template draws the bar from this; the track's own parts only take the mouse.
    /// </summary>
    public static readonly DependencyProperty FillWidthProperty = FillWidthPropertyKey.DependencyProperty;

    private Track? _track;

    public bool IsDragging
    {
        get => (bool)GetValue(IsDraggingProperty);
        set => SetValue(IsDraggingProperty, value);
    }

    public ICommand? CommitCommand
    {
        get => (ICommand?)GetValue(CommitCommandProperty);
        set => SetValue(CommitCommandProperty, value);
    }

    public double WheelStep
    {
        get => (double)GetValue(WheelStepProperty);
        set => SetValue(WheelStepProperty, value);
    }

    public double FillWidth => (double)GetValue(FillWidthProperty);

    /// <summary>The value's share of the range, from 0 to 1.</summary>
    public static double Fraction(double value, double minimum, double maximum) =>
        maximum > minimum && double.IsFinite(value) ? Math.Clamp((value - minimum) / (maximum - minimum), 0, 1) : 0;

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        UpdateFill();
    }

    protected override void OnMinimumChanged(double oldMinimum, double newMinimum)
    {
        base.OnMinimumChanged(oldMinimum, newMinimum);
        UpdateFill();
    }

    protected override void OnMaximumChanged(double oldMaximum, double newMaximum)
    {
        base.OnMaximumChanged(oldMaximum, newMaximum);
        UpdateFill();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateFill();
    }

    private void UpdateFill() => SetValue(FillWidthPropertyKey, ActualWidth * Fraction(Value, Minimum, Maximum));

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _track = GetTemplateChild("PART_Track") as Track;
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_track?.Thumb is { } thumb && !thumb.IsMouseOver)
        {
            var value = _track.ValueFromPoint(e.GetPosition(_track));
            if (double.IsFinite(value))
            {
                SetCurrentValue(ValueProperty, Math.Clamp(value, Minimum, Maximum));

                // Hand the press to the thumb so the user can keep dragging from the clicked point.
                _track.UpdateLayout();
                thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
                {
                    RoutedEvent = MouseLeftButtonDownEvent,
                    Source = thumb,
                });
            }

            e.Handled = true;
            return;
        }

        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnThumbDragStarted(DragStartedEventArgs e)
    {
        base.OnThumbDragStarted(e);
        SetCurrentValue(IsDraggingProperty, true);
    }

    protected override void OnThumbDragCompleted(DragCompletedEventArgs e)
    {
        base.OnThumbDragCompleted(e);
        var command = CommitCommand;
        if (command?.CanExecute(Value) == true)
        {
            command.Execute(Value);
        }

        SetCurrentValue(IsDraggingProperty, false);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (WheelStep > 0)
        {
            SetCurrentValue(ValueProperty, Math.Clamp(Value + (Math.Sign(e.Delta) * WheelStep), Minimum, Maximum));
            e.Handled = true;
            return;
        }

        base.OnMouseWheel(e);
    }
}
