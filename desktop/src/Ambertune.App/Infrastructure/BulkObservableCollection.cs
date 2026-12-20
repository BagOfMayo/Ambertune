using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// ObservableCollection that adds or removes many items with a single Reset notification, so a scan that
/// finds 1,000 songs re-sorts the list once per batch instead of once per song.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        CheckReentrancy();
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        RaiseReset();
    }

    public void AddRange(IEnumerable<T> items)
    {
        CheckReentrancy();
        var added = false;
        foreach (var item in items)
        {
            Items.Add(item);
            added = true;
        }

        if (added)
        {
            RaiseReset();
        }
    }

    public void RemoveRange(IEnumerable<T> items)
    {
        CheckReentrancy();
        var toRemove = new HashSet<T>(items);
        if (toRemove.Count == 0)
        {
            return;
        }

        var kept = Items.Where(item => !toRemove.Contains(item)).ToList();
        if (kept.Count == Items.Count)
        {
            return;
        }

        Items.Clear();
        foreach (var item in kept)
        {
            Items.Add(item);
        }

        RaiseReset();
    }

    private void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
