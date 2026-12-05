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
    private bool _suppressNotification;

    public BatchObservableCollection()
    {
    }

    public BatchObservableCollection(IEnumerable<T> collection) : base(collection)
    {
    }

    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        _suppressNotification = true;
        try
        {
            ClearItems();
            foreach (var item in items)
            {
                Add(item);
            }
        }
        finally
        {
            _suppressNotification = false;
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (!_suppressNotification)
        {
            base.OnCollectionChanged(e);
        }
    }
}
