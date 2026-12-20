using System.IO;
using System.Windows;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Import;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Drop targets for songs. <c>infra:SongDrop.Playlist="{Binding}"</c> makes an element take songs dragged inside
/// Ambertune and music files from File Explorer, adding them to that playlist; <c>infra:SongDrop.NewPlaylist="True"</c>
/// adds them to a new playlist (named first). <see cref="HookWindow"/> makes the rest of the window take music files
/// and folders, adding them to the library. The target under the pointer is outlined while dragging.
/// </summary>
public static class SongDrop
{
    public static readonly DependencyProperty PlaylistProperty = DependencyProperty.RegisterAttached(
        "Playlist", typeof(Playlist), typeof(SongDrop), new PropertyMetadata(null, OnTargetChanged));

    public static readonly DependencyProperty NewPlaylistProperty = DependencyProperty.RegisterAttached(
        "NewPlaylist", typeof(bool), typeof(SongDrop), new PropertyMetadata(false, OnTargetChanged));

    private static readonly DependencyProperty IsHookedProperty = DependencyProperty.RegisterAttached(
        "IsHooked", typeof(bool), typeof(SongDrop), new PropertyMetadata(false));

    // What the files of the drag in progress hold (worked out once per drag: looking at folders takes a moment).
    private static IDataObject? _lastData;
    private static DropKind _lastKind;

    private enum DropKind
    {
        Nothing,
        Songs,
        Videos,
        Playlists, // .m3u files
    }

    /// <summary>Handles the drops; set once at startup.</summary>
    public static DropActions? Actions { get; set; }

    public static Playlist? GetPlaylist(DependencyObject element) => (Playlist?)element.GetValue(PlaylistProperty);

    public static void SetPlaylist(DependencyObject element, Playlist? value) => element.SetValue(PlaylistProperty, value);

    public static bool GetNewPlaylist(DependencyObject element) => (bool)element.GetValue(NewPlaylistProperty);

    public static void SetNewPlaylist(DependencyObject element, bool value) => element.SetValue(NewPlaylistProperty, value);

    private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element || (bool)element.GetValue(IsHookedProperty))
        {
            return;
        }

        element.SetValue(IsHookedProperty, true);
        element.AllowDrop = true;
        element.DragEnter += OnDragOver;
        element.DragOver += OnDragOver;
        element.DragLeave += OnDragLeave;
        element.Drop += OnDrop;
    }

    // ----- Playlists -----

    private static bool IsNew(DependencyObject element) => GetNewPlaylist(element);

    // Songs for this target: dragged from anywhere but this same playlist (that's reordering, or nothing).
    private static DraggedSongs? SongsFor(DependencyObject element, IDataObject data) =>
        SongDrag.SongsIn(data) is { Songs.Count: > 0 } songs && (IsNew(element) || songs.FromPlaylist != GetPlaylist(element)) ? songs : null;

    // A smart playlist takes no songs: its rules choose them.
    private static bool Takes(DependencyObject element, IDataObject data) =>
        (IsNew(element) || GetPlaylist(element) is { IsSmart: false }) && (SongsFor(element, data) is not null || KindOf(data) == DropKind.Songs);

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        var element = (UIElement)sender;
        if (Actions is null || !Takes(element, e.Data))
        {
            DropOutline.Hide(element); // not for a playlist: a cover, a reorder or the window may still want it
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        DropOutline.Show(element, IsNew(element) ? "Drop to make a new playlist" : $"Drop to add to \"{GetPlaylist(element)!.Name}\"");
    }

    private static void OnDragLeave(object sender, DragEventArgs e) => DropOutline.Hide((UIElement)sender);

    private static void OnDrop(object sender, DragEventArgs e)
    {
        var element = (UIElement)sender;
        DropOutline.Hide(element);
        if (Actions is not { } actions || !Takes(element, e.Data))
        {
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        var playlist = IsNew(element) ? null : GetPlaylist(element);
        var songs = SongsFor(element, e.Data)?.Songs;
        var files = songs is null ? SongDrag.FilesIn(e.Data) : [];

        // Finish after the drop has returned, so File Explorer (or the list the songs came from) isn't kept waiting
        // while a name is asked for.
        _ = element.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (songs is not null)
                {
                    actions.AddSongs(songs, playlist);
                }
                else
                {
                    await actions.ImportAsync(files, playlist, newPlaylist: playlist is null);
                }
            }
            catch (Exception ex)
            {
                Log.Error("A drop on a playlist failed.", ex);
            }
        });
    }

    // ----- The window -----

    /// <summary>
    /// Makes the whole window take music files and folders from File Explorer (they join the library) and videos (they
    /// open in Video to MP3), outlining <paramref name="area"/> meanwhile. Targets inside take what's for them first:
    /// a playlist, a cover, the Video to MP3 page.
    /// </summary>
    public static void HookWindow(Window window, UIElement area)
    {
        window.AllowDrop = true;
        // Also when a child marked the drag handled: a text box, say, refuses files but still marks it.
        window.AddHandler(UIElement.DragEnterEvent, new DragEventHandler((_, e) => OnWindowDragOver(area, e)), handledEventsToo: true);
        window.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) => OnWindowDragOver(area, e)), handledEventsToo: true);
        window.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler((_, _) => DropOutline.Hide(area)), handledEventsToo: true);
        window.AddHandler(UIElement.DropEvent, new DragEventHandler((_, e) => OnWindowDrop(window, area, e)), handledEventsToo: true);
    }

    // A child took the drag (a playlist, a cover, a list reordering) when it marked it handled with an effect.
    private static bool TakenInside(DragEventArgs e) => e.Handled && e.Effects != DragDropEffects.None;

    private static void OnWindowDragOver(UIElement area, DragEventArgs e)
    {
        if (TakenInside(e))
        {
            DropOutline.Hide(area);
            return;
        }

        var kind = Actions is null ? DropKind.Nothing : KindOf(e.Data);
        e.Handled = true;
        if (kind == DropKind.Nothing)
        {
            e.Effects = DragDropEffects.None; // songs dragged off a playlist, text...: nothing happens here
            DropOutline.Hide(area);
            return;
        }

        e.Effects = DragDropEffects.Copy;
        DropOutline.Show(area, kind switch
        {
            DropKind.Videos => "Drop to turn the videos into MP3s",
            DropKind.Playlists => "Drop to import the playlists",
            _ => "Drop to add to your library",
        });
    }

    private static void OnWindowDrop(Window window, UIElement area, DragEventArgs e)
    {
        DropOutline.Hide(area);
        if (TakenInside(e) || Actions is not { } actions || KindOf(e.Data) == DropKind.Nothing)
        {
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        var files = SongDrag.FilesIn(e.Data);
        _ = window.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await actions.ImportAsync(files);
            }
            catch (Exception ex)
            {
                Log.Error("Adding dropped files failed.", ex);
            }
        });
    }

    // Songs when the files hold a song or a folder (searched when dropped), videos when they hold only videos.
    private static DropKind KindOf(IDataObject data)
    {
        if (ReferenceEquals(data, _lastData))
        {
            return _lastKind;
        }

        var files = SongDrag.FilesIn(data);
        _lastData = data;
        _lastKind = files.Any(f => AudioFormats.IsSupported(f) || Directory.Exists(f)) ? DropKind.Songs
            : files.Any(M3uPlaylist.IsPlaylistFile) ? DropKind.Playlists
            : files.Any(VideoFormats.IsVideo) ? DropKind.Videos
            : DropKind.Nothing;
        return _lastKind;
    }
}
