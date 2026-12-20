using Ambertune.Core.Models;

namespace Ambertune.Core.Playback;

/// <summary>
/// A song taken out of the queue, for undo: it goes back after the item that came before it (<paramref name="After"/>;
/// null = it was first), or else before the one that came after it (<paramref name="Next"/>), in the play order and in
/// the order shuffle goes back to (<paramref name="UnshuffledAfter"/>). <paramref name="Index"/> is its old place, used
/// when both of its neighbours are gone too.
/// </summary>
public sealed record RemovedQueueItem(QueueItem Item, QueueItem? After, QueueItem? Next, int Index, QueueItem? UnshuffledAfter);

/// <summary>An entry in the play queue. The same track can be queued twice, so items have their own identity.</summary>
public sealed class QueueItem(Track track)
{
    public Track Track { get; } = track;

    public override string ToString() => Track.ToString();
}

/// <summary>
/// Play order with a current position, shuffle and repeat. Pure logic with no audio, so it is easy to test.
/// Items before <see cref="CurrentIndex"/> are history; items after it are "Up Next".
/// </summary>
public sealed class PlaybackQueue
{
    private readonly Random _random;
    private List<QueueItem> _items = [];
    private List<QueueItem>? _unshuffled; // original order while shuffle is on

    public PlaybackQueue(Random? random = null) => _random = random ?? Random.Shared;

    public event EventHandler? Changed;

    public IReadOnlyList<QueueItem> Items => _items;

    public int Count => _items.Count;

    public int CurrentIndex { get; private set; } = -1;

    public QueueItem? Current => CurrentIndex >= 0 && CurrentIndex < _items.Count ? _items[CurrentIndex] : null;

    public IEnumerable<QueueItem> UpNext => _items.Skip(CurrentIndex + 1);

    public bool Shuffle { get; private set; }

    public RepeatMode Repeat { get; set; }

    /// <summary>Replaces the queue (e.g. "play this song from this list"). With shuffle on, the start track plays first.</summary>
    public void SetContext(IEnumerable<Track> tracks, int startIndex)
    {
        var items = tracks.Select(t => new QueueItem(t)).ToList();
        if (items.Count == 0)
        {
            Clear();
            return;
        }

        startIndex = Math.Clamp(startIndex, 0, items.Count - 1);
        if (Shuffle)
        {
            _unshuffled = items;
            var first = items[startIndex];
            _items = [first, .. ShuffledExcept(items, first)];
            CurrentIndex = 0;
        }
        else
        {
            _unshuffled = null;
            _items = items;
            CurrentIndex = startIndex;
        }

        OnChanged();
    }

    /// <summary>
    /// Turning shuffle on keeps the current track and shuffles everything else after it;
    /// turning it off restores the original order and continues from the current track.
    /// </summary>
    public void SetShuffle(bool enabled)
    {
        if (Shuffle == enabled)
        {
            return;
        }

        Shuffle = enabled;
        var current = Current;
        if (enabled)
        {
            _unshuffled = [.. _items];
            if (current is null)
            {
                _items = Shuffled(_items);
                CurrentIndex = -1;
            }
            else
            {
                _items = [current, .. ShuffledExcept(_items, current)];
                CurrentIndex = 0;
            }
        }
        else if (_unshuffled is not null)
        {
            _items = _unshuffled;
            _unshuffled = null;
            CurrentIndex = current is null ? -1 : _items.IndexOf(current);
        }

        OnChanged();
    }

    /// <summary>
    /// Advances to the next item. <paramref name="userInitiated"/> is false when a track finished by itself
    /// (only then does "repeat one" replay it). Returns null at the end of the queue when repeat is off.
    /// </summary>
    public QueueItem? MoveNext(bool userInitiated)
    {
        if (_items.Count == 0)
        {
            return null;
        }

        if (!userInitiated && Repeat == RepeatMode.One && Current is not null)
        {
            return Current;
        }

        if (CurrentIndex + 1 < _items.Count)
        {
            CurrentIndex++;
            OnChanged();
            return Current;
        }

        if (Repeat == RepeatMode.Off)
        {
            return null;
        }

        if (Shuffle && _items.Count > 1)
        {
            Reshuffle(); // a fresh random order for the next round
        }

        CurrentIndex = 0;
        OnChanged();
        return Current;
    }

    /// <summary>
    /// The item <see cref="MoveNext"/> goes to when the current song ends by itself, when that's known already: null
    /// at the end of the queue, and when a shuffled queue starts its next round (in an order not chosen yet).
    /// </summary>
    public QueueItem? PeekNext()
    {
        if (Current is null)
        {
            return null;
        }

        if (Repeat == RepeatMode.One)
        {
            return Current;
        }

        if (CurrentIndex + 1 < _items.Count)
        {
            return _items[CurrentIndex + 1];
        }

        return Repeat == RepeatMode.Off || (Shuffle && _items.Count > 1) ? null : _items[0];
    }

    /// <summary>Goes back one item; from the first item it goes round to the last one (whatever the repeat mode).</summary>
    public QueueItem? MovePrevious()
    {
        if (_items.Count == 0)
        {
            return null;
        }

        CurrentIndex = CurrentIndex > 0 ? CurrentIndex - 1 : _items.Count - 1;

        OnChanged();
        return Current;
    }

    /// <summary>Points back at the first item (used when the queue finished playing).</summary>
    public void ResetToStart()
    {
        CurrentIndex = _items.Count > 0 ? 0 : -1;
        OnChanged();
    }

    /// <summary>"Play next": inserts right after the current item, keeping the given order.</summary>
    public void PlayNext(IEnumerable<Track> tracks)
    {
        var items = tracks.Select(t => new QueueItem(t)).ToList();
        if (items.Count == 0)
        {
            return;
        }

        _items.InsertRange(CurrentIndex + 1, items);
        if (_unshuffled is not null)
        {
            var at = Current is null ? 0 : _unshuffled.IndexOf(Current) + 1;
            _unshuffled.InsertRange(at, items);
        }

        OnChanged();
    }

    /// <summary>
    /// Songs dropped on the queue: they go in at <paramref name="upNextIndex"/> among the upcoming songs (0: right after
    /// the current one; past the end: at the end), in the given order. With shuffle on, turning it off later puts them
    /// after the song they followed.
    /// </summary>
    public void InsertUpNext(IEnumerable<Track> tracks, int upNextIndex)
    {
        var items = tracks.Select(t => new QueueItem(t)).ToList();
        if (items.Count == 0)
        {
            return;
        }

        var at = (int)Math.Clamp(CurrentIndex + 1L + Math.Max(0, upNextIndex), 0, _items.Count);
        var before = at > 0 ? _items[at - 1] : null;
        _items.InsertRange(at, items);
        if (_unshuffled is not null)
        {
            var after = before is null ? -1 : _unshuffled.IndexOf(before);
            _unshuffled.InsertRange(after + 1, items);
        }

        OnChanged();
    }

    /// <summary>"Add to queue": appends to the end.</summary>
    public void Enqueue(IEnumerable<Track> tracks)
    {
        var items = tracks.Select(t => new QueueItem(t)).ToList();
        if (items.Count == 0)
        {
            return;
        }

        _items.AddRange(items);
        _unshuffled?.AddRange(items);
        OnChanged();
    }

    /// <summary>"Mix in": each song goes to its own random spot among the upcoming songs (anywhere after the current one).</summary>
    public void InsertRandomly(IEnumerable<Track> tracks)
    {
        var items = tracks.Select(t => new QueueItem(t)).ToList();
        if (items.Count == 0)
        {
            return;
        }

        foreach (var item in items)
        {
            _items.Insert(_random.Next(CurrentIndex + 1, _items.Count + 1), item);
        }

        // If shuffle is turned off later, these songs come after the original order.
        _unshuffled?.AddRange(items);
        OnChanged();
    }

    /// <summary>Removes a queued item. The current item can't be removed.</summary>
    public bool Remove(QueueItem item) => RemoveItems([item]).Count > 0;

    /// <summary>
    /// Removes queued items (not the current one). Returns what's needed to put them back (<see cref="PutBack"/>), in
    /// queue order.
    /// </summary>
    public IReadOnlyList<RemovedQueueItem> RemoveItems(IEnumerable<QueueItem> items)
    {
        var current = Current;
        var going = items.Where(i => !ReferenceEquals(i, current)).ToHashSet();
        var removed = Describe(going);
        if (removed.Count == 0)
        {
            return removed;
        }

        _items.RemoveAll(going.Contains);
        _unshuffled?.RemoveAll(going.Contains);
        CurrentIndex = current is null ? (_items.Count == 0 ? -1 : Math.Min(CurrentIndex, _items.Count - 1)) : _items.IndexOf(current);
        OnChanged();
        return removed;
    }

    /// <summary>
    /// Puts removed songs back (undo): each after the song that was before it, if that's still in the queue (so they
    /// come up next again even if the queue moved on), else at its old place. Items already back are skipped. Returns
    /// how many came back.
    /// </summary>
    public int PutBack(IReadOnlyList<RemovedQueueItem> removed)
    {
        var count = 0;
        foreach (var entry in removed.OrderBy(r => r.Index))
        {
            if (_items.Contains(entry.Item))
            {
                continue;
            }

            var at = entry.After is null ? 0 : _items.IndexOf(entry.After) + 1;
            if (entry.After is not null && at == 0)
            {
                // The song before it is gone: before the song after it, or else at an upcoming spot.
                var next = entry.Next is null ? -1 : _items.IndexOf(entry.Next);
                at = next >= 0 ? next : Math.Clamp(entry.Index, CurrentIndex + 1, _items.Count);
            }

            _items.Insert(at, entry.Item);
            if (at <= CurrentIndex)
            {
                CurrentIndex++;
            }

            if (_unshuffled is not null)
            {
                var original = entry.UnshuffledAfter is null ? 0 : _unshuffled.IndexOf(entry.UnshuffledAfter) + 1;
                _unshuffled.Insert(entry.UnshuffledAfter is not null && original == 0 ? _unshuffled.Count : original, entry.Item);
            }

            count++;
        }

        if (count > 0)
        {
            OnChanged();
        }

        return count;
    }

    // Where each of these items is now (queue order), for putting them back later.
    private List<RemovedQueueItem> Describe(HashSet<QueueItem> going)
    {
        var removed = new List<RemovedQueueItem>();
        for (var i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (going.Contains(item))
            {
                var unshuffledIndex = _unshuffled?.IndexOf(item) ?? -1;
                removed.Add(new RemovedQueueItem(item, i > 0 ? _items[i - 1] : null, i + 1 < _items.Count ? _items[i + 1] : null, i,
                    unshuffledIndex > 0 ? _unshuffled![unshuffledIndex - 1] : null));
            }
        }

        return removed;
    }

    /// <summary>Moves an upcoming item to another upcoming position (an index into <see cref="Items"/>).</summary>
    public bool Move(QueueItem item, int newIndex)
    {
        var oldIndex = _items.IndexOf(item);
        if (oldIndex <= CurrentIndex)
        {
            return false;
        }

        newIndex = Math.Clamp(newIndex, CurrentIndex + 1, _items.Count - 1);
        if (newIndex == oldIndex)
        {
            return false;
        }

        _items.RemoveAt(oldIndex);
        _items.Insert(newIndex, item);
        OnChanged();
        return true;
    }

    /// <summary>
    /// Moves several songs after the current one together (in the queue's order) to <paramref name="insertAt"/>, an
    /// index in the queue as it is; they stay after the current song. False when nothing changed.
    /// </summary>
    public bool MoveMany(IReadOnlyList<QueueItem> items, int insertAt)
    {
        var upNext = _items.Skip(CurrentIndex + 1).ToList();
        var moving = items.Where(i => upNext.Contains(i)).ToList();
        if (moving.Count == 0)
        {
            return false;
        }

        var wanted = ListOrder.WithMoved(upNext, moving, insertAt - (CurrentIndex + 1));
        if (wanted.SequenceEqual(upNext))
        {
            return false;
        }

        _items.RemoveRange(CurrentIndex + 1, upNext.Count);
        _items.AddRange(wanted);
        OnChanged();
        return true;
    }

    /// <summary>Makes <paramref name="item"/> the current item (e.g. double-clicking a song in the queue).</summary>
    public QueueItem? JumpTo(QueueItem item)
    {
        var index = _items.IndexOf(item);
        if (index < 0)
        {
            return null;
        }

        CurrentIndex = index;
        OnChanged();
        return Current;
    }

    public void ClearUpNext()
    {
        if (CurrentIndex + 1 >= _items.Count)
        {
            return;
        }

        var removed = _items.Skip(CurrentIndex + 1).ToList();
        _items.RemoveRange(CurrentIndex + 1, removed.Count);
        if (_unshuffled is not null)
        {
            foreach (var item in removed)
            {
                _unshuffled.Remove(item);
            }
        }

        OnChanged();
    }

    /// <summary>
    /// Empties the queue except the song playing now: the songs coming up and the ones played before it, so Next
    /// doesn't bring old songs back. Returns the songs removed, for <see cref="PutBack"/>.
    /// </summary>
    public IReadOnlyList<RemovedQueueItem> ClearAllButCurrent()
    {
        if (Current is not { } current)
        {
            var all = Describe(_items.ToHashSet());
            if (all.Count > 0)
            {
                _items = [];
                CurrentIndex = -1;
                if (_unshuffled is not null)
                {
                    _unshuffled = [];
                }

                OnChanged();
            }

            return all;
        }

        var removed = Describe(_items.Where(i => !ReferenceEquals(i, current)).ToHashSet());
        if (removed.Count == 0)
        {
            return removed;
        }

        _items = [current];
        CurrentIndex = 0;
        if (_unshuffled is not null)
        {
            _unshuffled = [current];
        }

        OnChanged();
        return removed;
    }

    public void Clear()
    {
        _items = [];
        _unshuffled = null;
        CurrentIndex = -1;
        OnChanged();
    }

    /// <summary>The queue as it is now, for saving it between sessions (see <see cref="Restore"/>).</summary>
    public (IReadOnlyList<Track> Order, int CurrentIndex, IReadOnlyList<int>? OriginalOrder) Snapshot()
    {
        IReadOnlyList<int>? original = null;
        if (_unshuffled is not null)
        {
            var indexes = new Dictionary<QueueItem, int>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < _items.Count; i++)
            {
                indexes[_items[i]] = i;
            }

            original = [.. _unshuffled.Select(item => indexes.GetValueOrDefault(item, -1)).Where(i => i >= 0)];
        }

        return ([.. _items.Select(i => i.Track)], CurrentIndex, original);
    }

    /// <summary>
    /// Puts back a saved queue. Songs that are gone come in as null and are left out; if the current one is gone, the
    /// next one that's still there becomes current. <paramref name="originalOrder"/> (indexes into
    /// <paramref name="order"/>) is the order shuffle goes back to; without a usable one, the play order is used.
    /// </summary>
    public void Restore(IReadOnlyList<Track?> order, int currentIndex, bool shuffle, IReadOnlyList<int>? originalOrder)
    {
        var items = new List<QueueItem>();
        var byOldIndex = new QueueItem?[order.Count];
        var current = -1;
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i] is not { } track)
            {
                continue;
            }

            var item = new QueueItem(track);
            byOldIndex[i] = item;
            if (currentIndex >= 0 && current < 0 && i >= currentIndex)
            {
                current = items.Count; // the saved current song, or the next one still there
            }

            items.Add(item);
        }

        if (current < 0 && currentIndex >= 0)
        {
            current = items.Count - 1; // everything from the current song on is gone: the last one left
        }

        _items = items;
        CurrentIndex = items.Count == 0 ? -1 : current;
        Shuffle = shuffle;
        _unshuffled = null;
        if (shuffle)
        {
            var seen = new HashSet<QueueItem>(ReferenceEqualityComparer.Instance);
            var original = new List<QueueItem>();
            foreach (var index in originalOrder ?? [])
            {
                if (index >= 0 && index < byOldIndex.Length && byOldIndex[index] is { } item && seen.Add(item))
                {
                    original.Add(item);
                }
            }

            // Anything the saved order missed goes at the end, so turning shuffle off never loses a song.
            original.AddRange(items.Where(seen.Add));
            _unshuffled = original;
        }

        OnChanged();
    }

    private void Reshuffle()
    {
        var last = Current;
        _items = Shuffled(_items);

        // Don't play the same song twice in a row across the wrap-around.
        if (last is not null && _items.Count > 1 && ReferenceEquals(_items[0], last))
        {
            (_items[0], _items[^1]) = (_items[^1], _items[0]);
        }
    }

    private List<QueueItem> ShuffledExcept(IEnumerable<QueueItem> items, QueueItem except) =>
        Shuffled(items.Where(i => !ReferenceEquals(i, except)));

    private List<QueueItem> Shuffled(IEnumerable<QueueItem> items)
    {
        var list = items.ToList();
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = _random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
