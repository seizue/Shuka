using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace Shuka.Android.Services;

/// <summary>
/// An ObservableCollection that supports suppressing notifications during bulk operations.
/// </summary>
public class ObservableCollectionEx<T> : ObservableCollection<T>
{
    private bool _suppressNotification = false;

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (!_suppressNotification)
            base.OnCollectionChanged(e);
    }

    /// <summary>
    /// Adds a range of items to the collection and fires a single Add notification at the end
    /// so CollectionView inserts only the newly appended rows instead of resetting all cells.
    /// </summary>
    public void AddRange(IEnumerable<T> items)
    {
        if (items == null) return;

        var added = items as List<T> ?? items.ToList();
        if (added.Count == 0) return;

        int startIndex = Count;
        _suppressNotification = true;
        try
        {
            foreach (var item in added)
            {
                Add(item);
            }
        }
        finally
        {
            _suppressNotification = false;
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Add, (System.Collections.IList)added, startIndex));
        }
    }

    /// <summary>
    /// Removes a range of items from the collection and fires a single Reset notification at the end.
    /// </summary>
    public void RemoveRange(IEnumerable<T> items)
    {
        if (items == null) return;

        var toRemove = items.ToList();
        if (toRemove.Count == 0) return;

        _suppressNotification = true;
        try
        {
            foreach (var item in toRemove)
            {
                Remove(item);
            }
        }
        finally
        {
            _suppressNotification = false;
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    /// <summary>
    /// Replaces all items in the collection and fires a single Reset notification.
    /// </summary>
    public void Reset(IEnumerable<T> items)
    {
        _suppressNotification = true;
        try
        {
            Clear();
            if (items != null)
            {
                foreach (var item in items)
                {
                    Add(item);
                }
            }
        }
        finally
        {
            _suppressNotification = false;
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
