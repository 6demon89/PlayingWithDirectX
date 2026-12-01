// BatchObservableCollection.cs: High-throughput observable list that can append or replace thousands of items
// in one batch without flooding WPF or chart renderers with thousands of individual change notifications.
// Think of it like loading a full pallet of bricks onto a delivery truck and ringing the dispatch bell once,
// instead of ringing the bell after every single brick.
// Fits in DataGathering.Charts as a drop-in `ObservableCollection<T>` replacement whose `BatchChanged` event lets
// GPU chart uploaders append only newly added points instead of re-uploading the entire buffer every time.
// C# keywords used: `public`, `class`, generics (`<T>`), `: ObservableCollection<T>` (inheritance),
// `static readonly` (shared constant-reference cache), `event`, `protected override`, and `try`/`finally`.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DataGathering.Charts;

/// <summary>
/// An <see cref="ObservableCollection{T}"/> extended with <see cref="AddRange"/>, <see cref="ReplaceAll"/>,
/// and a <see cref="BatchChanged"/> event so WPF bindings and high-throughput charts can process
/// bulk updates efficiently without per-item notification overhead.
/// </summary>
/// <remarks>
/// Standard <see cref="ObservableCollection{T}"/> raises <c>CollectionChanged</c> on every single <c>Add</c>.
/// This class temporarily suppresses per-item notifications during <see cref="AddRange"/> and <see cref="ReplaceAll"/>
/// and emits a single <see cref="BatchChanged"/> event (plus one WPF reset/add notification) when the batch completes.
/// </remarks>
/// <typeparam name="T">The type of items stored in the collection.</typeparam>
public class BatchObservableCollection<T> : ObservableCollection<T>
{
    /// <summary>
    /// Cached <see cref="PropertyChangedEventArgs"/> for the <c>Count</c> property so we do not allocate a new object on every batch.
    /// <c>static readonly</c> means one shared instance exists for the entire program lifetime.
    /// </summary>
    private static readonly PropertyChangedEventArgs CountPropertyChanged = new(nameof(Count));

    /// <summary>
    /// Cached <see cref="PropertyChangedEventArgs"/> for the indexer (<c>"Item[]"</c>) to tell WPF data bindings that elements changed.
    /// </summary>
    private static readonly PropertyChangedEventArgs IndexerPropertyChanged = new("Item[]");

    /// <summary>
    /// Cached <see cref="NotifyCollectionChangedEventArgs"/> representing a full collection reset, avoiding repeated allocations.
    /// </summary>
    private static readonly NotifyCollectionChangedEventArgs ResetCollectionChanged =
        new(NotifyCollectionChangedAction.Reset);

    /// <summary>
    /// Flag used internally during bulk operations to temporarily mute per-item change events until the whole batch is finished.
    /// </summary>
    private bool _suppressNotification;

    /// <summary>
    /// Raised whenever items are appended or the collection is reset, carrying batch details for fast incremental consumers.
    /// The <c>?</c> on <c>EventHandler&lt;...&gt;?</c> marks this event as nullable (it may have no subscribers yet).
    /// </summary>
    public event EventHandler<BatchCollectionChangedEventArgs<T>>? BatchChanged;

    /// <summary>
    /// Appends multiple items to the end of the collection while raising only one batch notification
    /// instead of one notification per item.
    /// </summary>
    /// <param name="items">The sequence of items to append.</param>
    public void AddRange(IEnumerable<T> items)
    {
        // Guard clause: fail immediately with a clear error if the caller passed null.
        ArgumentNullException.ThrowIfNull(items);

        // Reuse the input directly if it is already an indexable read-only list; otherwise copy it once with ToList().
        IReadOnlyList<T> added = items as IReadOnlyList<T> ?? items.ToList();
        // If there is nothing to add, exit early without raising any events.
        if (added.Count == 0)
            return;

        // Prevent re-entrant modifications while an existing change event is still being handled.
        CheckReentrancy();

        // Remember where the new items begin so single-item Add notifications can report the exact index.
        int startIndex = Count;
        // Mute per-item OnCollectionChanged/OnPropertyChanged calls during the bulk insert.
        _suppressNotification = true;
        try
        {
            // Fast path: ObservableCollection<T>.Items is normally backed by a List<T>, which can pre-grow and copy in bulk.
            if (Items is List<T> backingList)
            {
                // Reserve enough internal array capacity up front to avoid multiple internal array reallocations.
                backingList.EnsureCapacity(backingList.Count + added.Count);
                backingList.AddRange(added);
            }
            else
            {
                // Fallback path if a custom IList<T> wrapper backs Items: add each item one by one.
                for (int i = 0; i < added.Count; i++)
                    Items.Add(added[i]);
            }
        }
        finally
        {
            // Always restore notifications in a finally block, even if an exception occurred above.
            _suppressNotification = false;
        }

        // Notify WPF bindings once that both Count and indexed elements ("Item[]") have updated.
        OnPropertyChanged(CountPropertyChanged);
        OnPropertyChanged(IndexerPropertyChanged);
        // Notify high-speed chart listeners (using ?. in case no one subscribed) that new items were appended.
        BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Appended, added));

        // Standard WPF CollectionChanged requires either a single-item Add or a multi-item Reset.
        if (added.Count == 1)
        {
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(
                NotifyCollectionChangedAction.Add,
                added[0],
                startIndex));
        }
        else
        {
            OnCollectionChanged(ResetCollectionChanged);
        }
    }

    /// <summary>
    /// Clears all existing items and replaces them with <paramref name="items"/> in a single batched operation.
    /// </summary>
    /// <param name="items">The new items that will make up the entire collection.</param>
    public void ReplaceAll(IEnumerable<T> items)
    {
        // Guard clause: reject a null sequence.
        ArgumentNullException.ThrowIfNull(items);

        // Ensure no event handler is currently mid-notification.
        CheckReentrancy();

        // Silence intermediate notifications while clearing and refilling the backing list.
        _suppressNotification = true;
        try
        {
            // Fast path when backed by List<T>.
            if (Items is List<T> backingList)
            {
                backingList.Clear();
                // If we know the incoming count cheaply via ICollection<T>, pre-allocate capacity once.
                if (items is ICollection<T> collection)
                    backingList.EnsureCapacity(collection.Count);
                backingList.AddRange(items);
            }
            else
            {
                // Fallback path for non-List<T> backing stores.
                Items.Clear();
                foreach (var item in items)
                    Items.Add(item);
            }
        }
        finally
        {
            // Restore notifications regardless of success or failure.
            _suppressNotification = false;
        }

        // Emit one set of property, batch, and collection reset notifications for the entire replacement.
        OnPropertyChanged(CountPropertyChanged);
        OnPropertyChanged(IndexerPropertyChanged);
        BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
        OnCollectionChanged(ResetCollectionChanged);
    }

    /// <summary>
    /// Intercepts single-item insertions from base methods (such as <c>Add</c> or <c>Insert</c>)
    /// so <see cref="BatchChanged"/> still fires when callers do not use <see cref="AddRange"/>.
    /// </summary>
    /// <param name="index">Zero-based index where the item is inserted.</param>
    /// <param name="item">The item being inserted.</param>
    protected override void InsertItem(int index, T item)
    {
        // Perform the normal ObservableCollection insertion (which updates Count and fires CollectionChanged).
        base.InsertItem(index, item);
        // Only raise BatchChanged when not already inside a bulk AddRange/ReplaceAll block.
        if (!_suppressNotification)
        {
            // Inserting at the very end (Count - 1) is an Appended update; inserting earlier shifts indices so treat it as Reset.
            BatchChanged?.Invoke(
                this,
                index == Count - 1
                    ? new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Appended, [item])
                    : new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
        }
    }

    /// <summary>
    /// Intercepts <c>Clear()</c> calls and emits a <see cref="BatchCollectionChangeKind.Reset"/> batch event.
    /// </summary>
    protected override void ClearItems()
    {
        // Clear the underlying collection via base ObservableCollection<T>.
        base.ClearItems();
        // Forward a Reset batch notification unless bulk suppression is active.
        if (!_suppressNotification)
            BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
    }

    /// <summary>
    /// Intercepts item removal and emits a <see cref="BatchCollectionChangeKind.Reset"/> batch event
    /// because removing an element invalidates downstream indices.
    /// </summary>
    /// <param name="index">Zero-based index of the item to remove.</param>
    protected override void RemoveItem(int index)
    {
        // Remove the item through the base class.
        base.RemoveItem(index);
        // Notify batch consumers to rebuild their view if not suppressed.
        if (!_suppressNotification)
            BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
    }

    /// <summary>
    /// Intercepts indexer replacement (<c>collection[i] = value</c>) and notifies batch listeners with Reset.
    /// </summary>
    /// <param name="index">Zero-based index of the element being replaced.</param>
    /// <param name="item">The new item value.</param>
    protected override void SetItem(int index, T item)
    {
        // Replace the element in the base collection.
        base.SetItem(index, item);
        // Trigger a Reset batch event because an existing element changed in-place.
        if (!_suppressNotification)
            BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
    }

    /// <summary>
    /// Intercepts item moves and notifies batch listeners with Reset because element order changed.
    /// </summary>
    /// <param name="oldIndex">Original index of the item.</param>
    /// <param name="newIndex">Destination index of the item.</param>
    protected override void MoveItem(int oldIndex, int newIndex)
    {
        // Perform the move in the base collection.
        base.MoveItem(oldIndex, newIndex);
        // Emit Reset if notifications are active.
        if (!_suppressNotification)
            BatchChanged?.Invoke(this, new BatchCollectionChangedEventArgs<T>(BatchCollectionChangeKind.Reset, Array.Empty<T>()));
    }

    /// <summary>
    /// Raises <see cref="ObservableCollection{T}.CollectionChanged"/> unless bulk suppression is currently enabled.
    /// </summary>
    /// <param name="e">Details about the collection change.</param>
    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        // Skip firing base CollectionChanged while inside AddRange/ReplaceAll.
        if (!_suppressNotification)
            base.OnCollectionChanged(e);
    }

    /// <summary>
    /// Raises <see cref="ObservableCollection{T}.PropertyChanged"/> unless bulk suppression is currently enabled.
    /// </summary>
    /// <param name="e">Details about the changed property (such as Count or Item[]).</param>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        // Skip firing base PropertyChanged while inside AddRange/ReplaceAll.
        if (!_suppressNotification)
            base.OnPropertyChanged(e);
    }
}

