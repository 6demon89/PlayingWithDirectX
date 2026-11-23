using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DataGathering.WPF;

public enum BatchCollectionChangeKind
{
    Appended,
    Reset
}

public readonly record struct BatchCollectionChangedEventArgs<T>(
    BatchCollectionChangeKind Kind,
    IReadOnlyList<T> AddedItems);

public class BatchObservableCollection<T> : ObservableCollection<T>
{
    private static readonly PropertyChangedEventArgs CountPropertyChanged = new(nameof(Count));
    private static readonly PropertyChangedEventArgs IndexerPropertyChanged = new("Item[]");
    private static readonly NotifyCollectionChangedEventArgs ResetCollectionChanged =
        new(NotifyCollectionChangedAction.Reset);

    private bool _suppressNotification;

    public event EventHandler<BatchCollectionChangedEventArgs<T>>? BatchChanged;

    public void AddRange(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        IReadOnlyList<T> added = items as IReadOnlyList<T> ?? items.ToList();
        if (added.Count == 0)
            return;

        CheckReentrancy();

        int startIndex = Count;
        _suppressNotification = true;
        try
        {
            if (Items is List<T> backingList)
            {
                backingList.EnsureCapacity(backingList.Count + added.Count);
                backingList.AddRange(added);
            }
            else
            {
                for (int i = 0; i < added.Count; i++)
                    Items.Add(added[i]);
            }
        }
        finally
        {
            _suppressNotification = false;
        }

        OnPropertyChanged(CountPropertyChanged);
        OnPropertyChanged(IndexerPropertyChanged);
        BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Appended, added));

        if (added.Count == 1)
        {
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Add,
                added[0],
                startIndex));
        }
        else
        {
            // WPF's ListCollectionView (DataGrid) does not support multi-item Add actions,
            // so emit Reset on INotifyCollectionChanged while BatchChanged carries the exact delta.
            OnCollectionChanged(ResetCollectionChanged);
        }
    }

    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        CheckReentrancy();

        _suppressNotification = true;
        try
        {
            if (Items is List<T> backingList)
            {
                backingList.Clear();
                if (items is ICollection<T> collection)
                    backingList.EnsureCapacity(collection.Count);
                backingList.AddRange(items);
            }
            else
            {
                Items.Clear();
                foreach (var item in items)
                    Items.Add(item);
            }
        }
        finally
        {
            _suppressNotification = false;
        }

        OnPropertyChanged(CountPropertyChanged);
        OnPropertyChanged(IndexerPropertyChanged);
        BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
        OnCollectionChanged(ResetCollectionChanged);
    }

    protected override void InsertItem(int index, T item)
    {
        base.InsertItem(index, item);
        if (!_suppressNotification)
        {
            BatchChanged?.Invoke(
                this,
                index == Count - 1
                    ? new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Appended, [item])
                    : new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
        }
    }

    protected override void ClearItems()
    {
        base.ClearItems();
        if (!_suppressNotification)
            BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
    }

    protected override void RemoveItem(int index)
    {
        base.RemoveItem(index);
        if (!_suppressNotification)
            BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
    }

    protected override void SetItem(int index, T item)
    {
        base.SetItem(index, item);
        if (!_suppressNotification)
            BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
    }

    protected override void MoveItem(int oldIndex, int newIndex)
    {
        base.MoveItem(oldIndex, newIndex);
        if (!_suppressNotification)
            BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
    }

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (!_suppressNotification)
            base.OnCollectionChanged(e);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        if (!_suppressNotification)
            base.OnPropertyChanged(e);
    }
}
