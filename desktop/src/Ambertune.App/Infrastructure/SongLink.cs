using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.Infrastructure;

/// <summary>What a song list's linked text opens.</summary>
public enum SongLinkKind
{
    None,

    /// <summary>The song's own page.</summary>
    Song,

    /// <summary>The artist's page.</summary>
    Artist,

    /// <summary>The album's page, scrolled to the song.</summary>
    Album,
}

/// <summary>
/// Makes a song row's title, artist or album text a link (underlined under the mouse): a single click opens the song's page or
/// the artist's page after a moment (the double-click time), so double-clicking the title still plays the song instead
/// of jumping away; a click with Ctrl or Shift (selecting), or one that turned into a drag, opens nothing. The row is
/// selected as usual.
/// The row's item is a Track, or has one (a queue item, a playlist entry).
/// </summary>
public static class SongLink
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind", typeof(SongLinkKind), typeof(SongLink), new PropertyMetadata(SongLinkKind.None, OnKindChanged));

    private static (TextBlock Text, Point At)? _press;

    /// <summary>A single click's opening, waiting to see whether a second click (a double-click: play) comes.</summary>
    private static DispatcherTimer? _waiting;

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    /// <summary>Forgets a single click's waiting opening (a double-click came, or another click).</summary>
    private static void CancelWaiting()
    {
        _waiting?.Stop();
        _waiting = null;
    }

    /// <summary>Opens the pages; set once at startup.</summary>
    public static NavigationService? Navigation { get; set; }

    /// <summary>Finds a song's album (for album links); set once at startup.</summary>
    public static SongActions? Actions { get; set; }

    public static SongLinkKind GetKind(TextBlock text) => (SongLinkKind)text.GetValue(KindProperty);

    public static void SetKind(TextBlock text, SongLinkKind value) => text.SetValue(KindProperty, value);

    /// <summary>Opens what <paramref name="text"/> links to now (as a click on it does, after the double-click time).</summary>
    public static bool Open(TextBlock text)
    {
        if (Navigation is not { } navigation || TrackOf(text.DataContext) is not { } track)
        {
            return false;
        }

        switch (GetKind(text))
        {
            case SongLinkKind.Song:
                navigation.ShowSong(track);
                return true;
            case SongLinkKind.Artist:
                navigation.ShowArtist(LibraryIndex.MainArtist(track));
                return true;
            case SongLinkKind.Album when Actions is { } actions:
                actions.GoToAlbum(track);
                return true;
            default:
                return false;
        }
    }

    private static Track? TrackOf(object? item) => item switch
    {
        Track track => track,
        QueueItem queued => queued.Track,
        PlaylistEntry entry => entry.Track,
        // Other rows that carry a song (the Stats page's): their Track.
        { } other => other.GetType().GetProperty("Track")?.GetValue(other) as Track,
        _ => null,
    };

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text)
        {
            return;
        }

        text.MouseEnter -= OnEnter;
        text.MouseLeave -= OnLeave;
        text.MouseLeftButtonDown -= OnDown;
        if (e.NewValue is SongLinkKind.None)
        {
            return;
        }

        text.Cursor = Cursors.Hand;
        text.MouseEnter += OnEnter;
        text.MouseLeave += OnLeave;
        text.MouseLeftButtonDown += OnDown;
    }

    private static void OnEnter(object sender, MouseEventArgs e) => ((TextBlock)sender).TextDecorations = TextDecorations.Underline;

    private static void OnLeave(object sender, MouseEventArgs e) => ((TextBlock)sender).TextDecorations = null;

    private static void OnDown(object sender, MouseButtonEventArgs e)
    {
        var text = (TextBlock)sender;
        CancelWaiting(); // a double-click (the row plays the song), or a new click
        if (e.ClickCount > 1 || Keyboard.Modifiers != ModifierKeys.None)
        {
            return; // Ctrl/Shift select
        }

        _press = (text, e.GetPosition(text));
        // The row may take the mouse (selecting, a drag that may start): listen to the window for the button coming up.
        if (Window.GetWindow(text) is { } window)
        {
            window.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnUp), true);
        }
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        ((Window)sender).RemoveHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnUp));
        if (_press is not { } press)
        {
            return;
        }

        _press = null;
        var at = e.GetPosition(press.Text);
        var moved = Math.Abs(at.X - press.At.X) > SystemParameters.MinimumHorizontalDragDistance
                    || Math.Abs(at.Y - press.At.Y) > SystemParameters.MinimumVerticalDragDistance;
        var inside = at.X >= 0 && at.Y >= 0 && at.X <= press.Text.ActualWidth && at.Y <= press.Text.ActualHeight;
        if (moved || !inside)
        {
            return;
        }

        // After the double-click time, unless a second click came meanwhile (then the row plays the song).
        var text = press.Text;
        var timer = new DispatcherTimer(DispatcherPriority.Input, text.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(GetDoubleClickTime(), 200, 900)),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_waiting != timer)
            {
                return;
            }

            _waiting = null;
            if (text.IsVisible)
            {
                Open(text);
            }
        };
        _waiting = timer;
        timer.Start();
    }

}
