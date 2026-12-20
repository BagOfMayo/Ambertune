using System.Windows;
using System.Windows.Media;
using Ambertune.App.Infrastructure;

namespace Ambertune.App.Views;

/// <summary>Small dark dialog: ask for a name, or confirm an action. Enter accepts, Esc cancels.</summary>
public partial class DialogWindow : Window
{
    private Func<string, string?>? _check;

    private DialogWindow(Window? owner, string title, string message, string acceptText)
    {
        InitializeComponent();
        if (owner is { IsVisible: true })
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Title = title;
        Heading.Text = title;
        Message.Text = message;
        AcceptButton.Content = acceptText;
        SourceInitialized += (_, _) => Theme.ApplyTitleBar(this);
        DialogBackdrop.Blur(this);
    }

    /// <summary>Asks for text; returns it, or null if cancelled.</summary>
    public static string? Prompt(Window? owner, string title, string message, string initialText, string acceptText)
    {
        var dialog = new DialogWindow(owner, title, message, acceptText);
        dialog.Input.Text = initialText;
        dialog.Loaded += (_, _) =>
        {
            dialog.Input.Focus();
            dialog.Input.SelectAll();
        };
        return dialog.ShowDialog() == true ? dialog.Input.Text : null;
    }

    /// <summary>
    /// Asks for text that <paramref name="check"/> accepts: what it says is wrong shows under the box until the text is
    /// fixed. Returns the text, or null if cancelled.
    /// </summary>
    public static string? Prompt(Window? owner, string title, string message, string initialText, string acceptText,
        int maxLength, Func<string, string?> check)
    {
        var dialog = new DialogWindow(owner, title, message, acceptText) { _check = check };
        dialog.Input.MaxLength = maxLength;
        dialog.Input.Text = initialText;
        dialog.Input.TextChanged += (_, _) => dialog.ErrorText.Visibility = Visibility.Collapsed;
        dialog.Loaded += (_, _) =>
        {
            dialog.Input.Focus();
            dialog.Input.SelectAll();
        };
        return dialog.ShowDialog() == true ? dialog.Input.Text : null;
    }

    /// <summary>Asks to confirm a destructive action; Cancel has focus so Enter alone does nothing harmful.</summary>
    public static bool Confirm(Window? owner, string title, string message, string acceptText)
    {
        var dialog = new DialogWindow(owner, title, message, acceptText);
        dialog.Input.Visibility = Visibility.Collapsed;
        dialog.AcceptButton.Style = (Style)dialog.FindResource("DangerButtonStyle");
        dialog.AcceptButton.IsDefault = false;
        dialog.Loaded += (_, _) => dialog.CancelButton.Focus();
        return dialog.ShowDialog() == true;
    }

    /// <summary>Offers a choice where neither answer is harmful (like Try again or Quit); Enter picks the first.</summary>
    public static bool Choose(Window? owner, string title, string message, string acceptText, string cancelText)
    {
        var dialog = new DialogWindow(owner, title, message, acceptText);
        dialog.Input.Visibility = Visibility.Collapsed;
        dialog.CancelButton.Content = cancelText;
        dialog.Loaded += (_, _) => dialog.AcceptButton.Focus();
        return dialog.ShowDialog() == true;
    }

    /// <summary>Shows the current and the new cover side by side before replacing; Enter accepts.</summary>
    public static bool ConfirmCover(Window? owner, string title, string message, ImageSource? current, ImageSource next, string acceptText)
    {
        var dialog = new DialogWindow(owner, title, message, acceptText) { Width = 472 };
        dialog.Input.Visibility = Visibility.Collapsed;
        dialog.CoverPreview.Visibility = Visibility.Visible;
        if (current is not null)
        {
            dialog.CurrentCover.Background = new ImageBrush(current) { Stretch = Stretch.UniformToFill };
        }

        dialog.NewCover.Background = new ImageBrush(next) { Stretch = Stretch.UniformToFill };
        dialog.Loaded += (_, _) => dialog.AcceptButton.Focus();
        return dialog.ShowDialog() == true;
    }

    private void OnAccept(object sender, RoutedEventArgs e)
    {
        if (Input.Visibility == Visibility.Visible && string.IsNullOrWhiteSpace(Input.Text))
        {
            Input.Focus();
            return;
        }

        if (_check?.Invoke(Input.Text) is { } problem)
        {
            ErrorText.Text = problem;
            ErrorText.Visibility = Visibility.Visible;
            Input.Focus();
            Input.SelectAll();
            return;
        }

        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
