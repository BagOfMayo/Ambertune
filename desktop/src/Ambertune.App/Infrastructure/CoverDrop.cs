using System.Windows;
using System.Windows.Controls;
using Ambertune.App.Controls;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// Lets an element take a dropped picture. <c>infra:CoverDrop.Target</c> says what it is for: a song, queue item or
/// playlist entry (the song's cover; a song row that is part of a multi-selection gives it to every selected song), an
/// album (the album's own cover; its songs keep theirs), an artist (the artist's own picture) or a playlist (its own
/// cover). While a picture is dragged over a target, the target is outlined.
/// </summary>
public static class CoverDrop
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.RegisterAttached(
        "Target", typeof(object), typeof(CoverDrop), new PropertyMetadata(null, OnTargetChanged));

    private static readonly DependencyProperty IsHookedProperty = DependencyProperty.RegisterAttached(
        "IsHooked", typeof(bool), typeof(CoverDrop), new PropertyMetadata(false));

    /// <summary>Handles the drops; set once at startup.</summary>
    public static CoverActions? Actions { get; set; }

    public static object? GetTarget(DependencyObject element) => element.GetValue(TargetProperty);

    public static void SetTarget(DependencyObject element, object? value) => element.SetValue(TargetProperty, value);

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

    private static void OnDragOver(object sender, DragEventArgs e)
    {
        var element = (UIElement)sender;
        if (Actions is null || !CoverImages.ContainsImage(e.Data) || Resolve(element) is not { } target)
        {
            // Not a picture for us. Leave the event unhandled: a list's own drag-to-reorder may still want it.
            e.Effects = DragDropEffects.None;
            DropOutline.Hide(element);
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        DropOutline.Show(element, target switch
        {
            AlbumCoverTarget => "Drop to set the album cover",
            ArtistPictureTarget => "Drop to set the artist picture",
            PlaylistCoverTarget => "Drop to set the playlist cover",
            TagGroupCoverTarget tag => $"Drop to set the {tag.Group.KindName} cover",
            _ => "Drop to set the cover",
        });
    }

    // Moving onto one of the target's own children raises DragLeave too, but the DragEnter that follows (in the same
    // input event, before anything is drawn) shows the outline again, so hiding here never flickers.
    private static void OnDragLeave(object sender, DragEventArgs e) => DropOutline.Hide((UIElement)sender);

    private static void OnDrop(object sender, DragEventArgs e)
    {
        var element = (UIElement)sender;
        DropOutline.Hide(element);
        if (Actions is not { } actions || !CoverImages.ContainsImage(e.Data))
        {
            return;
        }

        if (Resolve(element) is not { } target)
        {
            return;
        }

        e.Effects = DragDropEffects.Copy;
        e.Handled = true;

        // Take the picture now (dragged data is only valid during the drop; a file is just named and read later), and
        // finish after the drop has returned, so the program it came from isn't kept waiting while a preview is open.
        if (CoverImages.ReadPicture(e.Data) is not { } picture)
        {
            actions.ReportUnreadableDrop();
            return;
        }

        _ = element.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await actions.ApplyAsync(target, picture);
            }
            catch (Exception ex)
            {
                Log.Error("Setting a dropped cover failed.", ex);
                actions.ReportUnreadableDrop($"Couldn't set the cover: {ex.Message}");
            }
        });
    }

    /// <summary>What a picture dropped on <paramref name="element"/> is for, or null if it can't take one.</summary>
    private static CoverTarget? Resolve(DependencyObject element) => GetTarget(element) switch
    {
        Track when element is DataGridRow { IsSelected: true } row
                   && ItemsControl.ItemsControlFromItemContainer(row) is TrackDataGrid { SelectedItems.Count: > 1 } grid
            => new SongsCoverTarget(grid.SelectedTracksInListOrder()),
        Track track => new SongsCoverTarget([track]),
        QueueItem item => new SongsCoverTarget([item.Track]),
        PlaylistEntry { IsMissing: false } entry => new SongsCoverTarget([entry.Track]),
        AlbumGroup album => new AlbumCoverTarget(album),
        ArtistGroup artist => new ArtistPictureTarget(artist),
        Playlist playlist => new PlaylistCoverTarget(playlist),
        TagGroup group => new TagGroupCoverTarget(group),
        CoverTarget target => target, // given as it is (Tidy up's missing covers: the songs without one)
        _ => null,
    };
}
