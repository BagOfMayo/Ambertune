using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Ambertune.Core;
using Ambertune.Core.Models;

namespace Ambertune.App.Infrastructure;

/// <summary>Copying song, album and artist names as text (Ctrl+C in lists, "Copy ▸" in menus).</summary>
public static class SongClipboard
{
    /// <summary>"Artist - Title", or just the title when the artist is unknown.</summary>
    public static string Line(Track track) =>
        string.IsNullOrWhiteSpace(track.Artist) || track.Artist == Track.UnknownArtist ? track.Title : $"{track.Artist} - {track.Title}";

    /// <summary>One line per song.</summary>
    public static string Lines(IEnumerable<Track> tracks) => string.Join(Environment.NewLine, tracks.Select(Line));

    /// <summary>Puts text on the clipboard. Returns false if another program is holding the clipboard.</summary>
    public static bool Copy(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (COMException) when (attempt < 4)
            {
                Thread.Sleep(50); // another program has the clipboard open for a moment
            }
            catch (COMException ex)
            {
                Log.Warn("Could not copy to the clipboard.", ex);
            }
        }

        return false;
    }

    /// <summary>"Copy ▸ Artist - Title / Title / Artist / Album" for the given songs (the clicked one first).</summary>
    public static MenuItem CopyMenu(IReadOnlyList<Track> tracks)
    {
        var menu = Menus.Submenu("Copy", "");
        AddCopyItems(menu.Items, tracks);
        return menu;
    }

    /// <summary>The copy choices themselves (for a menu that is only about copying).</summary>
    public static void AddCopyItems(ItemCollection items, IReadOnlyList<Track> tracks, string prefix = "")
    {
        var several = tracks.Count > 1;
        items.Add(Menus.Item(prefix + (several ? "Artist - Title (each song)" : "Artist - Title"), "", () => Copy(Lines(tracks))));
        items.Add(Menus.Item(prefix + (several ? "Titles" : "Title"), "", () => Copy(Join(tracks.Select(t => t.Title)))));
        items.Add(Menus.Item(prefix + (several ? "Artists" : "Artist"), "", () => Copy(Join(tracks.Select(t => t.Artist)))));
        items.Add(Menus.Item(prefix + (several ? "Albums" : "Album"), "", () => Copy(Join(tracks.Select(t => t.Album)))));
    }

    // Each distinct value once, in order.
    private static string Join(IEnumerable<string> values) =>
        string.Join(Environment.NewLine, values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.Ordinal));
}
