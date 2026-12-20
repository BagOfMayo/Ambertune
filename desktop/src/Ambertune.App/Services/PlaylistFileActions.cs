using System.IO;
using System.Windows;
using Microsoft.Win32;
using Ambertune.Core;
using Ambertune.Core.Import;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.Services;

/// <summary>
/// Playlists as .m3u files, to use them in other players or bring theirs in. Export writes a playlist's songs (by their
/// file paths) into an .m3u file. Import makes a new playlist from an .m3u file: songs in the library are found by
/// path, else by file name or "Artist - Title" (a playlist from another PC); files elsewhere on this PC join the library
/// first, like dropped files.
/// </summary>
public sealed class PlaylistFileActions
{
    private readonly PlaylistService _playlists;
    private readonly LibraryService _library;
    private readonly FileImporter _importer;
    private readonly NotificationService _notifications;
    private readonly NavigationService _navigation;

    public PlaylistFileActions(PlaylistService playlists, LibraryService library, FileImporter importer, NotificationService notifications,
        NavigationService navigation)
    {
        _playlists = playlists;
        _library = library;
        _importer = importer;
        _notifications = notifications;
        _navigation = navigation;
        PickSaveFile = AskWhereToSave;
        PickPlaylistFiles = AskForPlaylists;
    }

    /// <summary>Asks where to save (suggested file name) and returns the path, or null. Replaceable for tests.</summary>
    public Func<string, string?> PickSaveFile { get; set; }

    /// <summary>Asks for playlist files to import and returns their paths (none: cancelled). Replaceable for tests.</summary>
    public Func<IReadOnlyList<string>> PickPlaylistFiles { get; set; }

    /// <summary>Saves the playlist as an .m3u file (asking where).</summary>
    public void Export(Playlist playlist)
    {
        if (PickSaveFile(SafeFileName(playlist.Name) + ".m3u") is not { } path)
        {
            return;
        }

        try
        {
            M3uPlaylist.Save(path, playlist.Name, playlist.Entries.Select(e => (e.FilePath, e.IsMissing ? null : e.Track)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Exporting playlist '{playlist.Name}' failed.", ex);
            _notifications.Show($"Couldn't save the playlist: {ex.Message}", isError: true);
            return;
        }

        var songs = playlist.Entries.Count == 1 ? "1 song" : $"{playlist.Entries.Count} songs";
        _notifications.Show($"Saved \"{playlist.Name}\" ({songs}) as {Path.GetFileName(path)}");
    }

    /// <summary>Asks for .m3u files and makes a playlist of each.</summary>
    public async Task ImportAsync()
    {
        var files = PickPlaylistFiles();
        if (files.Count > 0)
        {
            await ImportFilesAsync(files);
        }
    }

    /// <summary>
    /// Makes a playlist of each .m3u file (named after it; "Name (2)" if that name is taken). One playlist is opened
    /// afterwards. Returns the playlists made.
    /// </summary>
    public async Task<IReadOnlyList<Playlist>> ImportFilesAsync(IReadOnlyList<string> files)
    {
        var made = new List<Playlist>();
        var messages = new List<string>();
        var failed = false;
        foreach (var file in files.Where(M3uPlaylist.IsPlaylistFile))
        {
            M3uFile m3u;
            try
            {
                m3u = await Task.Run(() => M3uPlaylist.Read(file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Reading playlist file '{file}' failed.", ex);
                messages.Add($"Couldn't read {Path.GetFileName(file)}: {ex.Message}");
                failed = true;
                continue;
            }

            var (songs, notFound, added) = await FindSongsAsync(m3u);
            var playlist = _playlists.Create(UniqueName(m3u.Name));
            _playlists.Add(playlist, songs);
            made.Add(playlist);
            messages.Add(Describe(playlist, songs.Count, notFound + m3u.Skipped, added));
        }

        if (made.Count == 1)
        {
            _navigation.ShowPlaylist(made[0]);
        }

        if (messages.Count > 0)
        {
            _notifications.Show(string.Join("  ·  ", messages), isError: failed && made.Count == 0);
        }

        return made;
    }

    /// <summary>"Imported "Road trip" with 12 songs · 3 weren't found in your library".</summary>
    internal static string Describe(Playlist playlist, int songs, int notFound, int added)
    {
        var message = $"Imported \"{playlist.Name}\" with {(songs == 1 ? "1 song" : $"{songs} songs")}";
        if (added > 0)
        {
            message += $" · {(added == 1 ? "1 song" : $"{added} songs")} new in your library";
        }

        if (notFound > 0)
        {
            message += notFound == 1 ? " · 1 wasn't found in your library" : $" · {notFound} weren't found in your library";
        }

        return message;
    }

    // The library's songs for the file's entries, in order; files elsewhere on this PC are added to the library first.
    private async Task<(List<Track> Songs, int NotFound, int Added)> FindSongsAsync(M3uFile m3u)
    {
        var found = new Track?[m3u.Entries.Count];
        // Songs that aren't in the library but whose files are on this PC (looked for off the UI thread).
        var unknown = m3u.Entries.Select((entry, index) => (Index: index, entry.Path))
            .Where(e => _library.FindTrack(e.Path) is null && AudioFormats.IsSupported(e.Path))
            .ToList();
        var outside = await Task.Run(() => unknown.Where(e => File.Exists(e.Path)).ToList());

        for (var i = 0; i < m3u.Entries.Count; i++)
        {
            if (!outside.Any(o => o.Index == i))
            {
                found[i] = M3uPlaylist.Match(m3u.Entries[i], _library);
            }
        }

        var added = 0;
        if (outside.Count > 0)
        {
            try
            {
                var plan = FileImporter.MakePlan(outside.Select(o => o.Path));
                var result = await _importer.ImportAsync(plan);
                added = result.Added;

                // The songs come back in the order given, without the ones that failed.
                var failed = result.Failed.ToHashSet(StringComparer.OrdinalIgnoreCase);
                using var songs = result.Songs.GetEnumerator();
                foreach (var (index, path) in outside)
                {
                    if (!failed.Contains(path) && songs.MoveNext())
                    {
                        found[index] = songs.Current;
                    }
                }
            }
            catch (Exception ex) when (ex is ImportException or IOException or UnauthorizedAccessException)
            {
                Log.Warn("Adding a playlist's songs to the library failed.", ex);
                foreach (var (index, _) in outside)
                {
                    found[index] = M3uPlaylist.Match(m3u.Entries[index], _library);
                }
            }
        }

        var list = found.OfType<Track>().ToList();
        return (list, found.Count(t => t is null), added);
    }

    private string UniqueName(string name)
    {
        name = PlaylistService.CleanName(name);
        var taken = _playlists.Playlists.Select(p => p.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (!taken.Contains(name))
        {
            return name;
        }

        for (var n = 2; ; n++)
        {
            if (!taken.Contains($"{name} ({n})"))
            {
                return $"{name} ({n})";
            }
        }
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return safe.Length == 0 ? "Playlist" : safe;
    }

    private static Window? Owner => Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    private static string? AskWhereToSave(string fileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export the playlist",
            FileName = fileName,
            DefaultExt = ".m3u",
            AddExtension = true,
            OverwritePrompt = true,
            Filter = "Playlist file (*.m3u)|*.m3u|UTF-8 playlist file (*.m3u8)|*.m3u8",
        };
        return (Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true ? dialog.FileName : null;
    }

    private static IReadOnlyList<string> AskForPlaylists()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import playlists",
            Multiselect = true,
            Filter = "Playlist files (*.m3u, *.m3u8)|*.m3u;*.m3u8|All files|*.*",
        };
        return (Owner is { } owner ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true ? dialog.FileNames : [];
    }
}
