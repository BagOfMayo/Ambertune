using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// For the pop-up windows (Settings, Edit song info, the dialogs…) drawn with <c>RoundedDialogStyle</c>: rounded corners
/// and a title bar of their own, as Windows 10 can't round a window's frame. The title bar moves the window; its ✕
/// closes it (as Cancel would: no result).
/// </summary>
public static class RoundedWindow
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(RoundedWindow), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not Window window || e.NewValue is not true)
        {
            return;
        }

        window.Loaded += (_, _) => Hook(window);
    }

    private static void Hook(Window window)
    {
        if (window.Template?.FindName("PART_TitleBar", window) is UIElement bar)
        {
            bar.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not Button)
                {
                    try
                    {
                        window.DragMove();
                    }
                    catch (InvalidOperationException)
                    {
                        // the button was let go already
                    }
                }
            };
        }

        if (window.Template?.FindName("PART_CloseButton", window) is Button close)
        {
            close.Click += (_, _) => window.Close();
        }
    }
}
