using System.Collections.ObjectModel;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>A song taken out of a playlist, and where it was (for undo).</summary>
public sealed record RemovedEntry(int Index, string FilePath);

/// <summary>
/// The user's playlists: create, rename, delete, add/remove/reorder songs. Every change is saved immediately.
/// Entries are kept linked to library songs as files come and go. Smart playlists (Playlist.Rules) are filled from the
/// library by their rules (<see cref="RefreshSmart()"/>, called whenever songs, likes, ratings or plays change); their
/// songs aren't stored, and adding, removing or moving songs doesn't apply to them. Use from the UI thread.
/// </summary>
public sealed class PlaylistService
{
    private const string DefaultName = "New playlist";
    private readonly PlaylistRepository _repository;
    private readonly LibraryService _library;

    private readonly CoverStore? _covers;
    private readonly Func<DateTime> _utcNow;

    public PlaylistService(PlaylistRepository repository, LibraryService library, CoverStore? covers = null, Func<DateTime>? utcNow = null)
    {
        _repository = repository;
        _library = library;
        _covers = covers;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _library.HiddenChanged += (_, _) => ShowHiddenChanges(); // before Changed: hidden songs leave, they don't go "missing"
        _library.Changed += (_, _) => RelinkEntries();
        _library.TrackRenamed += (_, e) => Repoint(e.OldPath, e.Track);
        _library.CoversChanged += (_, _) => RefreshCovers(); // a playlist without its own cover shows its first song's
    }

    /// <summary>
    /// All playlists, in the user's order (by name until a playlist is dragged elsewhere). While the list is in name
    /// order, new and renamed playlists take their place by name; otherwise a new one goes to the end and a renamed one
    /// stays where it is.
    /// </summary>
    public ObservableCollection<Playlist> Playlists { get; } = new();

    /// <summary>Raised after entries went missing or came back (their songs, durations and counts changed in place).</summary>
    public event EventHandler? EntriesRelinked;

    /// <summary>Raised after a playlist was liked or unliked.</summary>
    public event EventHandler<Playlist>? LikedChanged;

    /// <summary>The songs' plays (counts, last played) for smart playlists' rules; none until it's set.</summary>
    public Func<IReadOnlyDictionary<string, SongStats>>? PlayStats { get; set; }

    public async Task LoadAsync()
    {
        var records = await Task.Run(_repository.GetAll);
        Playlists.Clear();
        // Playlists without a place yet (from before playlists could be ordered, or restored) follow, by name.
        var ordered = records.OrderBy(r => r.SortOrder ?? long.MaxValue)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        foreach (var record in ordered)
        {
            var playlist = new Playlist(record.Id, record.Name)
            {
                LikedUtcTicks = record.LikedUtcTicks,
                OwnCoverId = record.CoverId,
                Rules = SmartRules.FromJson(record.Smart),
            };
            if (playlist.IsSmart)
            {
                Playlists.Add(playlist); // its songs come from its rules (below)
                continue;
            }

            // Each song once: copies saved by earlier versions are dropped (the first one keeps its place).
            playlist.StoredPaths = record.Paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            AddVisibleEntries(playlist);
            if (playlist.StoredPaths.Count < record.Paths.Count)
            {
                Log.Info($"Playlist '{record.Name}': removed {record.Paths.Count - playlist.StoredPaths.Count} repeated song(s).");
                Save(playlist);
            }

            Playlists.Add(playlist);
        }

        if (ordered.Select((r, i) => r.SortOrder != i).Any(changed => changed))
        {
            SaveOrder();
        }

        RefreshSmart();
    }

    /// <summary>True while the playlists are in name order (as they are until the user drags one elsewhere).</summary>
    public bool IsInNameOrder =>
        Playlists.Zip(Playlists.Skip(1)).All(pair => string.Compare(pair.First.Name, pair.Second.Name, StringComparison.CurrentCultureIgnoreCase) <= 0);

    public Playlist Create(string name)
    {
        name = CleanName(name);
        var byName = IsInNameOrder;
        var playlist = new Playlist(_repository.Create(name), name);
        Playlists.Insert(byName ? SortedIndex(playlist) : Playlists.Count, playlist);
        SaveOrder();
        return playlist;
    }

    /// <summary>Creates a smart playlist: it fills itself with the songs that match <paramref name="rules"/> right away.</summary>
    public Playlist CreateSmart(string name, SmartRules rules)
    {
        name = CleanName(name);
        rules = rules.Clone();
        var byName = IsInNameOrder;
        var playlist = new Playlist(_repository.Create(name, rules.ToJson()), name) { Rules = rules };
        Playlists.Insert(byName ? SortedIndex(playlist) : Playlists.Count, playlist);
        SaveOrder();
        RefreshSmart(playlist);
        return playlist;
    }

    /// <summary>A smart playlist's new rules (saved; its songs follow right away).</summary>
    public void SetRules(Playlist playlist, SmartRules rules)
    {
        if (!playlist.IsSmart)
        {
            return;
        }

        rules = rules.Clone();
        _repository.SetSmart(playlist.Id, rules.ToJson());
        playlist.Rules = rules;
        RefreshSmart(playlist);
    }

    /// <summary>The songs <paramref name="rules"/> pick now, in order (to show how many match while they're being edited).</summary>
    public IReadOnlyList<Track> Match(SmartRules rules) =>
        SmartPlaylistEngine.Select(rules, _library.Tracks, PlayStats?.Invoke() ?? new Dictionary<string, SongStats>(), _utcNow());

    /// <summary>Fills every smart playlist again from its rules (songs, likes, ratings or plays changed).</summary>
    public void RefreshSmart()
    {
        var smart = Playlists.Where(p => p.IsSmart).ToList();
        if (smart.Count == 0)
        {
            return;
        }

        var stats = PlayStats?.Invoke() ?? new Dictionary<string, SongStats>();
        var now = _utcNow();
        foreach (var playlist in smart)
        {
            Fill(playlist, SmartPlaylistEngine.Select(playlist.Rules!, _library.Tracks, stats, now));
        }
    }

    /// <summary>Fills one smart playlist again from its rules.</summary>
    public void RefreshSmart(Playlist playlist)
    {
        if (playlist.Rules is { } rules)
        {
            Fill(playlist, Match(rules));
        }
    }

    /// <summary>
    /// Moves the playlist to <paramref name="newIndex"/> in the list (the sidebar and the Playlists page show this
    /// order). Returns false when nothing changed.
    /// </summary>
    public bool Move(Playlist playlist, int newIndex)
    {
        var from = Playlists.IndexOf(playlist);
        newIndex = Math.Clamp(newIndex, 0, Playlists.Count - 1);
        if (from < 0 || from == newIndex)
        {
            return false;
        }

        Playlists.Move(from, newIndex);
        SaveOrder();
        return true;
    }

    /// <summary>Puts the playlists back in name order.</summary>
    public void SortByName()
    {
        var sorted = Playlists.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        for (var i = 0; i < sorted.Count; i++)
        {
            var from = Playlists.IndexOf(sorted[i]);
            if (from != i)
            {
                Playlists.Move(from, i); // moves keep the sidebar's selection
            }
        }

        SaveOrder();
    }

    public void Rename(Playlist playlist, string name)
    {
        name = CleanName(name);
        if (name == playlist.Name)
        {
            return;
        }

        var byName = IsInNameOrder;
        _repository.Rename(playlist.Id, name);
        playlist.Name = name;
        if (!byName)
        {
            return; // the user's own order: it stays where it is
        }

        // Re-sort with a move (not remove + insert), so a playlist selected in the sidebar stays selected.
        var from = Playlists.IndexOf(playlist);
        var to = Playlists.Count(p => !ReferenceEquals(p, playlist)
                                      && string.Compare(p.Name, name, StringComparison.CurrentCultureIgnoreCase) <= 0);
        if (from >= 0 && from != to)
        {
            Playlists.Move(from, to);
            SaveOrder();
        }
    }

    /// <summary>Adds the playlist to the user's Liked (remembering when), or takes it out.</summary>
    public void SetLiked(Playlist playlist, bool liked)
    {
        if (playlist.IsLiked != liked)
        {
            SetLikedTime(playlist, liked ? DateTime.UtcNow.Ticks : null);
        }
    }

    /// <summary>Sets when the playlist was liked (null: not liked); undo uses it to bring back the old time.</summary>
    public void SetLikedTime(Playlist playlist, long? ticks)
    {
        if (playlist.LikedUtcTicks == ticks)
        {
            return;
        }

        _repository.SetLiked(playlist.Id, ticks);
        playlist.LikedUtcTicks = ticks;
        LikedChanged?.Invoke(this, playlist);
    }

    /// <summary>The playlist with that id, if it exists (a playlist brought back by undo is a new object).</summary>
    public Playlist? Find(long id) => Playlists.FirstOrDefault(p => p.Id == id);

    /// <summary>
    /// Shows <paramref name="coverId"/> (a picture already in the cover store) for the playlist itself, or its first
    /// song's cover again when null. The songs and their files are not changed.
    /// </summary>
    public void SetCover(Playlist playlist, string? coverId)
    {
        _repository.SetCover(playlist.Id, coverId);
        playlist.OwnCoverId = coverId;
    }

    /// <summary>Deletes the playlist. Returns it as it was stored, so undo can bring it back (<see cref="Restore"/>).</summary>
    public PlaylistRecord? Delete(Playlist playlist)
    {
        var record = _repository.Get(playlist.Id);
        _repository.Delete(playlist.Id);
        Playlists.Remove(playlist);
        SaveOrder();
        return record;
    }

    /// <summary>
    /// Brings back a deleted playlist with its id, songs, like and cover (a cover picture cleaned up meanwhile is left
    /// out). Returns the playlist, or the one that has that id already.
    /// </summary>
    public Playlist Restore(PlaylistRecord record)
    {
        if (Find(record.Id) is { } existing)
        {
            return existing;
        }

        if (record.CoverId is not null && _covers is not null && !_covers.Exists(record.CoverId))
        {
            record = record with { CoverId = null };
        }

        var rules = SmartRules.FromJson(record.Smart);
        var paths = rules is null ? record.Paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList() : [];
        _repository.Restore(record with { Paths = paths });
        var playlist = new Playlist(record.Id, record.Name) { LikedUtcTicks = record.LikedUtcTicks, OwnCoverId = record.CoverId, StoredPaths = paths, Rules = rules };
        if (rules is null)
        {
            AddVisibleEntries(playlist);
        }
        else
        {
            RefreshSmart(playlist);
        }

        // Back in its place: by name while the list is in name order, else where it was.
        var index = IsInNameOrder ? SortedIndex(playlist) : (int)Math.Clamp(record.SortOrder ?? Playlists.Count, 0, Playlists.Count);
        Playlists.Insert(index, playlist);
        SaveOrder();
        return playlist;
    }

    /// <summary>
    /// Appends songs to the end of the playlist. A playlist holds each song once: songs already in it (and repeats
    /// within <paramref name="tracks"/>) are skipped. Returns the songs that were added.
    /// </summary>
    public IReadOnlyList<Track> Add(Playlist playlist, IReadOnlyList<Track> tracks)
    {
        if (playlist.IsSmart)
        {
            return []; // it chooses its songs itself
        }

        // A hidden song in it counts as there (each song once).
        var present = playlist.Entries.Select(e => e.FilePath).Concat(playlist.StoredPaths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<Track>();
        var hiddenAdded = false;
        foreach (var track in tracks)
        {
            if (!present.Add(track.FilePath))
            {
                continue;
            }

            if (_library.IsHidden(track.FilePath))
            {
                // A hidden song (from a .m3u file): it goes in, out of sight like the others, for when it comes back.
                playlist.StoredPaths.Add(track.FilePath);
                hiddenAdded = true;
                continue;
            }

            // Always link to the library's own instance (or "missing" if the file isn't in the library).
            playlist.Entries.Add(new PlaylistEntry(track.FilePath, _library.FindTrack(track.FilePath)));
            added.Add(track);
        }

        if (added.Count > 0 || hiddenAdded)
        {
            Save(playlist);
        }

        return added;
    }

    public void Remove(Playlist playlist, PlaylistEntry entry) => Remove(playlist, [entry]);

    /// <summary>Takes songs out of the playlist. Returns where each one was, in playlist order, for <see cref="PutBack"/>.</summary>
    public IReadOnlyList<RemovedEntry> Remove(Playlist playlist, IReadOnlyCollection<PlaylistEntry> entries)
    {
        if (playlist.IsSmart)
        {
            return [];
        }

        var removed = new List<RemovedEntry>();
        for (var i = 0; i < playlist.Entries.Count; i++)
        {
            if (entries.Contains(playlist.Entries[i]))
            {
                removed.Add(new RemovedEntry(i, playlist.Entries[i].FilePath));
            }
        }

        for (var i = removed.Count - 1; i >= 0; i--)
        {
            playlist.Entries.RemoveAt(removed[i].Index);
        }

        if (removed.Count > 0)
        {
            Save(playlist);
        }

        return removed;
    }

    /// <summary>
    /// Takes these songs (by file path) out of the playlist, wherever they are, hidden ones too: undoing an "Add to
    /// playlist", or songs forgotten after being gone a long time.
    /// </summary>
    public IReadOnlyList<RemovedEntry> RemoveSongs(Playlist playlist, IReadOnlyCollection<string> paths)
    {
        if (playlist.IsSmart)
        {
            return [];
        }

        var set = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hiddenRemoved = playlist.StoredPaths.RemoveAll(p => set.Contains(p) && _library.IsHidden(p)) > 0;
        var removed = Remove(playlist, playlist.Entries.Where(e => set.Contains(e.FilePath)).ToList());
        if (hiddenRemoved && removed.Count == 0)
        {
            Save(playlist);
        }

        return removed;
    }

    /// <summary>
    /// Puts removed songs back where they were (undo). A song that is in the playlist again meanwhile isn't added twice.
    /// Returns how many came back.
    /// </summary>
    public int PutBack(Playlist playlist, IReadOnlyList<RemovedEntry> removed)
    {
        if (playlist.IsSmart)
        {
            return 0;
        }

        var present = playlist.Entries.Select(e => e.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var entry in removed.OrderBy(r => r.Index))
        {
            if (present.Add(entry.FilePath))
            {
                playlist.Entries.Insert(Math.Min(entry.Index, playlist.Entries.Count), new PlaylistEntry(entry.FilePath, _library.FindTrack(entry.FilePath)));
                count++;
            }
        }

        if (count > 0)
        {
            Save(playlist);
        }

        return count;
    }

    /// <summary>
    /// A copy of a song is going away (a duplicate): in every playlist it's in, the copy that stays takes its place, or
    /// it's just removed where that copy is in the playlist already (each song once). Returns how many playlists changed.
    /// </summary>
    public int ReplaceSong(Track from, Track to)
    {
        var changed = 0;
        foreach (var playlist in Playlists.Where(p => !p.IsSmart)) // a smart one follows its rules
        {
            var index = -1;
            var hasTarget = false;
            for (var i = 0; i < playlist.Entries.Count; i++)
            {
                var path = playlist.Entries[i].FilePath;
                if (index < 0 && string.Equals(path, from.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                }
                else if (string.Equals(path, to.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    hasTarget = true;
                }
            }

            if (index < 0)
            {
                continue;
            }

            if (hasTarget)
            {
                playlist.Entries.RemoveAt(index);
            }
            else
            {
                playlist.Entries[index] = new PlaylistEntry(to.FilePath, _library.FindTrack(to.FilePath) ?? to);
            }

            Save(playlist);
            changed++;
        }

        return changed;
    }

    /// <summary>How many playlists each song was put in (by file path; smart playlists, which pick songs themselves, don't count).</summary>
    public Dictionary<string, int> PlaylistCounts()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var playlist in Playlists.Where(p => !p.IsSmart))
        {
            foreach (var path in playlist.Entries.Select(e => e.FilePath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                counts[path] = counts.GetValueOrDefault(path) + 1;
            }
        }

        return counts;
    }

    /// <summary>
    /// Moves several entries together (in the playlist's order) to <paramref name="insertAt"/>, an index in the playlist
    /// as it is (0: the top; Count: the end). Saved once; false when nothing changed.
    /// </summary>
    public bool MoveMany(Playlist playlist, IReadOnlyList<PlaylistEntry> entries, int insertAt)
    {
        if (playlist.IsSmart)
        {
            return false; // its rules decide the order
        }

        var wanted = ListOrder.WithMoved(playlist.Entries, entries, insertAt);
        var changed = false;
        for (var i = 0; i < wanted.Count; i++)
        {
            var from = playlist.Entries.IndexOf(wanted[i]);
            if (from != i)
            {
                playlist.Entries.Move(from, i);
                changed = true;
            }
        }

        if (changed)
        {
            Save(playlist);
        }

        return changed;
    }

    public bool Move(Playlist playlist, PlaylistEntry entry, int newIndex)
    {
        if (playlist.IsSmart)
        {
            return false;
        }

        var oldIndex = playlist.Entries.IndexOf(entry);
        newIndex = Math.Clamp(newIndex, 0, playlist.Entries.Count - 1);
        if (oldIndex < 0 || oldIndex == newIndex)
        {
            return false;
        }

        playlist.Entries.Move(oldIndex, newIndex);
        Save(playlist);
        return true;
    }

    /// <summary>"New playlist", or "New playlist 2", "New playlist 3"... if that name is taken.</summary>
    public string SuggestName()
    {
        var taken = Playlists.Select(p => p.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        if (!taken.Contains(DefaultName))
        {
            return DefaultName;
        }

        var number = 2;
        while (taken.Contains($"{DefaultName} {number}"))
        {
            number++;
        }

        return $"{DefaultName} {number}";
    }

    public static string CleanName(string name)
    {
        var cleaned = name.Trim();
        return cleaned.Length == 0 ? DefaultName : cleaned.Length > 100 ? cleaned[..100] : cleaned;
    }

    private void SaveOrder() => _repository.SaveOrder(Playlists.Select(p => p.Id).ToList());

    private int SortedIndex(Playlist playlist)
    {
        var index = 0;
        while (index < Playlists.Count
               && string.Compare(Playlists[index].Name, playlist.Name, StringComparison.CurrentCultureIgnoreCase) <= 0)
        {
            index++;
        }

        return index;
    }

    private void Save(Playlist playlist)
    {
        playlist.StoredPaths = WithHiddenSongs(playlist);
        _repository.SaveEntries(playlist.Id, playlist.StoredPaths);
    }

    // The songs shown, in their order now, with each hidden song back after the song it came after (or the nearest one
    // before that that's still in the playlist), or at the start.
    private List<string> WithHiddenSongs(Playlist playlist)
    {
        var shown = playlist.Entries.Select(e => e.FilePath).ToList();
        var present = shown.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var atStart = new List<string>();
        var after = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string? previous = null;
        foreach (var path in playlist.StoredPaths)
        {
            if (present.Contains(path))
            {
                previous = path;
            }
            else if (_library.IsHidden(path))
            {
                if (previous is null)
                {
                    atStart.Add(path);
                }
                else if (after.TryGetValue(previous, out var list))
                {
                    list.Add(path);
                }
                else
                {
                    after[previous] = [path];
                }
            }

            // Anything else was taken out of the playlist.
        }

        if (atStart.Count == 0 && after.Count == 0)
        {
            return shown;
        }

        var stored = new List<string>(atStart);
        foreach (var path in shown)
        {
            stored.Add(path);
            if (after.TryGetValue(path, out var hidden))
            {
                stored.AddRange(hidden);
            }
        }

        return stored;
    }

    // The entries of the songs that aren't hidden, in the stored order.
    private void AddVisibleEntries(Playlist playlist)
    {
        foreach (var path in playlist.StoredPaths.Where(p => !_library.IsHidden(p)))
        {
            playlist.Entries.Add(new PlaylistEntry(path, _library.FindTrack(path)));
        }
    }

    // Songs were hidden or brought back: hidden ones leave the playlists' entries (they stay stored, in their place), and
    // ones brought back return to where they were.
    private void ShowHiddenChanges()
    {
        var changed = false;
        foreach (var playlist in Playlists.Where(p => !p.IsSmart))
        {
            for (var i = playlist.Entries.Count - 1; i >= 0; i--)
            {
                if (_library.IsHidden(playlist.Entries[i].FilePath))
                {
                    playlist.Entries.RemoveAt(i);
                    changed = true;
                }
            }

            var shown = playlist.Entries.ToDictionary(e => e.FilePath, StringComparer.OrdinalIgnoreCase);
            var index = 0;
            foreach (var path in playlist.StoredPaths.Where(p => !_library.IsHidden(p)))
            {
                if (shown.TryGetValue(path, out var entry))
                {
                    index = playlist.Entries.IndexOf(entry) + 1;
                }
                else
                {
                    playlist.Entries.Insert(Math.Min(index, playlist.Entries.Count), new PlaylistEntry(path, _library.FindTrack(path)));
                    index++;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            RefreshCovers();
            EntriesRelinked?.Invoke(this, EventArgs.Empty);
        }
    }

    // A song's file was renamed: its entries follow (the database was updated along with the rename).
    private void Repoint(string oldPath, Track track)
    {
        var changed = false;
        foreach (var playlist in Playlists)
        {
            // Where it's stored (a hidden song is only there): the new name, once.
            var at = playlist.StoredPaths.FindIndex(p => string.Equals(p, oldPath, StringComparison.OrdinalIgnoreCase));
            if (at >= 0)
            {
                // Other copies of the new name go. (Not the old name's own place: when only the letter case changed,
                // "chase.mp3" to "Chase.mp3", the two names are the same and removing every match took that too.)
                for (var i = playlist.StoredPaths.Count - 1; i >= 0; i--)
                {
                    if (i != at && string.Equals(playlist.StoredPaths[i], track.FilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        playlist.StoredPaths.RemoveAt(i);
                        if (i < at)
                        {
                            at--;
                        }
                    }
                }

                playlist.StoredPaths[at] = track.FilePath;
            }

            var moved = playlist.Entries.Where(e => string.Equals(e.FilePath, oldPath, StringComparison.OrdinalIgnoreCase)).ToList();
            if (moved.Count == 0)
            {
                continue;
            }

            foreach (var entry in moved)
            {
                entry.Repoint(track.FilePath, track);
            }

            // The new name may already have been in the playlist (a missing entry): keep only the first copy.
            var copies = playlist.Entries.Where(e => string.Equals(e.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            foreach (var copy in copies)
            {
                playlist.Entries.Remove(copy);
            }

            if (copies.Count > 0)
            {
                Save(playlist);
            }

            changed = true;
        }

        if (changed)
        {
            RefreshCovers();
            EntriesRelinked?.Invoke(this, EventArgs.Empty);
        }
    }

    // A smart playlist's songs are now these (in this order). Small changes (songs coming or going) change the entries one
    // by one, so a list showing the playlist keeps its place; a new order fills it again.
    private static void Fill(Playlist playlist, IReadOnlyList<Track> tracks)
    {
        var entries = playlist.Entries;
        if (entries.Count == tracks.Count && entries.Zip(tracks).All(pair => string.Equals(pair.First.FilePath, pair.Second.FilePath, StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var (entry, track) in entries.Zip(tracks))
            {
                if (entry.IsMissing || !ReferenceEquals(entry.Track, track))
                {
                    entry.Resolve(track);
                }
            }

            return;
        }

        var wanted = tracks.Select(t => t.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var present = entries.Select(e => e.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keptHere = entries.Where(e => wanted.Contains(e.FilePath)).Select(e => e.FilePath).ToList();
        var keptThere = tracks.Where(t => present.Contains(t.FilePath)).Select(t => t.FilePath).ToList();
        var changes = (entries.Count - keptHere.Count) + (tracks.Count - keptThere.Count);
        if (changes <= 300 && keptHere.SequenceEqual(keptThere, StringComparer.OrdinalIgnoreCase))
        {
            for (var i = entries.Count - 1; i >= 0; i--)
            {
                if (!wanted.Contains(entries[i].FilePath))
                {
                    entries.RemoveAt(i);
                }
            }

            for (var i = 0; i < tracks.Count; i++)
            {
                if (i < entries.Count && string.Equals(entries[i].FilePath, tracks[i].FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    if (entries[i].IsMissing || !ReferenceEquals(entries[i].Track, tracks[i]))
                    {
                        entries[i].Resolve(tracks[i]);
                    }

                    continue;
                }

                entries.Insert(i, new PlaylistEntry(tracks[i].FilePath, tracks[i]));
            }

            return;
        }

        entries.Clear();
        foreach (var track in tracks)
        {
            entries.Add(new PlaylistEntry(track.FilePath, track));
        }
    }

    private void RefreshCovers()
    {
        foreach (var playlist in Playlists)
        {
            playlist.RefreshCover();
        }
    }

    // Files that disappeared become "missing"; files that came back get their song again.
    private void RelinkEntries()
    {
        var changed = false;
        foreach (var entry in Playlists.Where(p => !p.IsSmart).SelectMany(p => p.Entries))
        {
            var track = _library.FindTrack(entry.FilePath);
            if (!ReferenceEquals(track, entry.IsMissing ? null : entry.Track))
            {
                entry.Resolve(track);
                changed = true;
            }
        }

        if (changed)
        {
            RefreshCovers();
            EntriesRelinked?.Invoke(this, EventArgs.Empty);
        }
    }
}
