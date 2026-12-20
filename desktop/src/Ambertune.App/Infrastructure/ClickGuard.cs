using System.Windows;
using System.Windows.Input;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// After a link opens a page (a song's title, an artist, an album), mouse clicks are ignored for a moment, so the second
/// click of a double-click doesn't land on whatever the new page shows under the mouse (another song, a button).
/// </summary>
public static class ClickGuard
{
    /// <summary>How long clicks are ignored.</summary>
    public const int PauseMs = 300;

    private static long _untilTicks;
    private static bool _started;

    /// <summary>Starts listening to every window's clicks; once, at startup.</summary>
    public static void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        var handler = new MouseButtonEventHandler(OnMouseButton);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseDownEvent, handler, true);
        EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewMouseUpEvent, handler, true);
    }

    /// <summary>Ignores clicks for <see cref="PauseMs"/> from now.</summary>
    public static void Hold() => _untilTicks = Environment.TickCount64 + PauseMs;

    /// <summary>Clicks are being ignored now.</summary>
    public static bool IsHolding => Environment.TickCount64 < _untilTicks;

    private static void OnMouseButton(object sender, MouseButtonEventArgs e)
    {
        if (IsHolding)
        {
            e.Handled = true;
        }
    }
}
