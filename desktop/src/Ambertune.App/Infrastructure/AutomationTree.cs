using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Ambertune.App.Infrastructure;

/// <summary>
/// WPF caches its UI Automation tree. When a list re-filters or re-sorts (or a hidden page becomes visible), its item
/// containers are regenerated but the cache keeps the old entries, so screen readers see stale items. This resets
/// the cache. It only does work while an automation client (screen reader, UI test) is connected.
/// </summary>
public static class AutomationTree
{
    public static readonly DependencyProperty RefreshOnItemsChangedProperty = DependencyProperty.RegisterAttached(
        "RefreshOnItemsChanged", typeof(bool), typeof(AutomationTree), new PropertyMetadata(false, OnRefreshOnItemsChangedChanged));

    public static bool GetRefreshOnItemsChanged(DependencyObject element) => (bool)element.GetValue(RefreshOnItemsChangedProperty);

    public static void SetRefreshOnItemsChanged(DependencyObject element, bool value) => element.SetValue(RefreshOnItemsChangedProperty, value);

    /// <summary>Rebuilds the cached automation children of <paramref name="element"/> down to <paramref name="depth"/> levels.</summary>
    public static void Reset(UIElement element, int depth)
    {
        if (UIElementAutomationPeer.FromElement(element) is { } peer) // null unless a client has asked for it
        {
            Reset(peer, depth);
        }
    }

    /// <summary>Resets after the current layout pass, when the new containers exist.</summary>
    public static void ScheduleReset(UIElement element, int depth) =>
        element.Dispatcher.BeginInvoke(() => Reset(element, depth), DispatcherPriority.Loaded);

    private static void Reset(AutomationPeer peer, int depth)
    {
        peer.ResetChildrenCache();
        if (depth <= 0)
        {
            return;
        }

        foreach (var child in peer.GetChildren() ?? [])
        {
            Reset(child, depth - 1);
        }
    }

    private static void OnRefreshOnItemsChangedChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is ItemsControl control && e.NewValue is true)
        {
            ((INotifyCollectionChanged)control.Items).CollectionChanged += (_, _) => ScheduleReset(control, depth: 3);
        }
    }
}
