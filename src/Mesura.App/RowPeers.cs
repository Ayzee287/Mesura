using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Mesura.App;

/// <summary>
/// Keeps a filtered list whole for assistive technology (S3-06). WPF remembers a row's children by the item, not by the element it was drawn with: a row the filter took out and put back is
/// drawn again, but its old, empty answer stays, and a screen reader finds a card with no check box and no button in it. <c>l:RowPeers.Refresh="True"</c> on an
/// <see cref="ItemsControl"/> makes the rows answer again after each change of the list. It does nothing while no assistive technology asks.
/// </summary>
public static class RowPeers
{
    public static readonly DependencyProperty RefreshProperty =
        DependencyProperty.RegisterAttached("Refresh", typeof(bool), typeof(RowPeers), new PropertyMetadata(false, OnRefreshChanged));

    public static bool GetRefresh(DependencyObject list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return (bool)list.GetValue(RefreshProperty);
    }

    public static void SetRefresh(DependencyObject list, bool value)
    {
        ArgumentNullException.ThrowIfNull(list);
        list.SetValue(RefreshProperty, value);
    }

    private static void OnRefreshChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ItemsControl list && e.NewValue is true)
        {
            // Loaded comes after layout: the new rows exist by then.
            ((INotifyCollectionChanged)list.Items).CollectionChanged += (_, _) => list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Reset(UIElementAutomationPeer.FromElement(list)));
        }
    }

    private static void Reset(AutomationPeer? peer)
    {
        if (peer is null)
        {
            return;
        }

        peer.ResetChildrenCache();
        foreach (var row in peer.GetChildren() ?? [])
        {
            row.ResetChildrenCache();
        }
    }
}
