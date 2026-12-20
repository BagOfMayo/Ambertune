using System.Windows;
using Ambertune.Core.Models;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Songs dragged inside Ambertune: from a song list, a playlist (<paramref name="FromPlaylist"/>) or the queue
/// (<paramref name="FromQueue"/>: the queue doesn't take its own songs again).
/// </summary>
public sealed record DraggedSongs(IReadOnlyList<Track> Songs, Playlist? FromPlaylist = null, bool FromQueue = false);

/// <summary>
/// Dragging songs around Ambertune (onto a playlist to add them), and reading what was dropped. Songs carry no file
/// list, so dropping them anywhere else (on the window, on File Explorer) does nothing.
/// </summary>
public static class SongDrag
{
    public const string Format = "Ambertune.Songs";

    public static void Add(DataObject data, DraggedSongs songs) => data.SetData(Format, songs);

    /// <summary>Starts dragging the songs; returns when they're dropped (or the drag is cancelled).</summary>
    public static void Start(DependencyObject source, IReadOnlyList<Track> songs)
    {
        var data = new DataObject();
        Add(data, new DraggedSongs(songs));
        DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
    }

    /// <summary>The songs being dragged, or null when the drag isn't songs from Ambertune.</summary>
    public static DraggedSongs? SongsIn(IDataObject data) =>
        data.GetDataPresent(Format) ? data.GetData(Format) as DraggedSongs : null;

    /// <summary>The files and folders dragged from File Explorer (none for anything else).</summary>
    public static string[] FilesIn(IDataObject data)
    {
        try
        {
            return data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files ? files : [];
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return []; // a program offered files it can't hand over
        }
    }
}
