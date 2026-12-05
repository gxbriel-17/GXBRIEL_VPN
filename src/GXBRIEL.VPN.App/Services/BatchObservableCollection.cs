using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace GXBRIEL.VPN.App.Services;

/// <summary>
/// ObservableCollection supporting atomic batch replacement with a single Reset notification
/// so large catalog filters and reloads never stall WPF DataGrid layout passes.
/// </summary>
public sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
    public BatchObservableCollection()
    {
    }

    public BatchObservableCollection(IEnumerable<T> collection) : base(collection)
    {
    }

    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        // Mutate the backing collection directly. ClearItems/Add still raise Count and Item[]
        // property notifications for every element even when CollectionChanged is suppressed;
        // with several thousand nodes that floods the WPF Dispatcher and freezes navigation.
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
