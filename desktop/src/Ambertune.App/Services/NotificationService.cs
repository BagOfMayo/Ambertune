using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ambertune.App.Services;

/// <summary>
/// Small toast at the bottom of the window for non-blocking messages (e.g. "couldn't play file"), optionally with one
/// button (Undo).
/// </summary>
public sealed partial class NotificationService : ObservableObject
{
    private static readonly TimeSpan ShowTime = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ShowTimeWithAction = TimeSpan.FromSeconds(9); // time to reach the button
    private readonly DispatcherTimer _hideTimer;
    private Func<Task>? _action;

    [ObservableProperty]
    private string _message = "";

    [ObservableProperty]
    private bool _isError;

    [ObservableProperty]
    private bool _isVisible;

    /// <summary>The button's text ("Undo"); null = no button.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAction))]
    private string? _actionText;

    public NotificationService()
    {
        _hideTimer = new DispatcherTimer { Interval = ShowTime };
        _hideTimer.Tick += (_, _) => Dismiss();
    }

    public bool HasAction => ActionText is not null;

    /// <param name="actionText">A button on the toast ("Undo"), which runs <paramref name="action"/> and closes the toast.</param>
    /// <param name="stay">It stays until it's closed or answered (an update to install), instead of going after a few seconds.</param>
    public void Show(string message, bool isError = false, string? actionText = null, Func<Task>? action = null, bool stay = false)
    {
        Message = message;
        IsError = isError;
        _action = actionText is null ? null : action;
        ActionText = _action is null ? null : actionText;
        IsVisible = true;
        _hideTimer.Stop();
        _hideTimer.Interval = HasAction ? ShowTimeWithAction : ShowTime;
        if (!stay)
        {
            _hideTimer.Start();
        }
    }

    [RelayCommand]
    private void Dismiss()
    {
        _hideTimer.Stop();
        IsVisible = false;
        _action = null;
        ActionText = null;
    }

    [RelayCommand]
    private async Task RunActionAsync()
    {
        var action = _action;
        Dismiss();
        if (action is not null)
        {
            await action();
        }
    }
}
