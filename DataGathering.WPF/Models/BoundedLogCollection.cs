// ============================================================================
// File: BoundedLogCollection.cs
// Purpose: A fixed-capacity ring-buffer collection designed for live UI log
//          tables (like the EnOcean Live Feed). When the buffer reaches its
//          maximum capacity (default 5,000 rows), adding new rows automatically
//          overwrites the oldest rows in O(1) time without shifting array elements.
//          Also supports an optional filtered index table for fast search/filtering
//          and WPF DataGrid UI virtualization via IList & INotifyCollectionChanged.
// ============================================================================

using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DataGathering.WPF.Models;

/// <summary>
/// Fixed-capacity O(1) ring-buffer collection implementing non-generic <see cref="IList"/>
/// for virtualized WPF <see cref="System.Windows.Controls.DataGrid"/> binding without array-shift churn.
/// Supports optional filtered logical index projection.
/// C# syntax note: <c>public sealed class BoundedLogCollection&lt;T&gt;</c> is a generic class where
/// <c>T</c> is a placeholder for the item type stored in the buffer; <c>sealed</c> prevents subclassing.
/// </summary>
/// <typeparam name="T">Type of log entry stored in the ring buffer.</typeparam>
public sealed class BoundedLogCollection<T> : IReadOnlyList<T>, IList, INotifyCollectionChanged, INotifyPropertyChanged
{
    /// <summary>Cached event-argument object for notifying WPF when <see cref="Count"/> changes.</summary>
    private static readonly PropertyChangedEventArgs CountChangedArgs = new(nameof(Count));

    /// <summary>Cached event-argument object for notifying WPF when <see cref="TotalCount"/> changes.</summary>
    private static readonly PropertyChangedEventArgs TotalCountChangedArgs = new(nameof(TotalCount));

    /// <summary>Cached event-argument object telling WPF bindings that indexer items (<c>this[i]</c>) changed.</summary>
    private static readonly PropertyChangedEventArgs IndexerChangedArgs = new("Item[]");

    /// <summary>Cached event-argument object telling WPF's DataGrid to reset and re-read visible rows.</summary>
    private static readonly NotifyCollectionChangedEventArgs ResetArgs = new(NotifyCollectionChangedAction.Reset);

    /// <summary>Fixed-size circular backing array holding the stored items.</summary>
    private readonly T[] _ring;

    /// <summary>Maximum number of items the circular buffer can hold before overwriting oldest entries.</summary>
    private readonly int _capacity;

    /// <summary>Index in <see cref="_ring"/> where the oldest logical item currently sits.</summary>
    private int _head;

    /// <summary>Number of items currently stored in <see cref="_ring"/> (between 0 and <see cref="_capacity"/>).</summary>
    private int _count;

    /// <summary>
    /// Optional lookup array mapping filtered display position -&gt; logical ring index.
    /// When <c>null</c>, no filter is active and all <see cref="_count"/> items are visible.
    /// </summary>
    private int[]? _filteredLogicalIndices;

    /// <summary>Number of valid entries inside <see cref="_filteredLogicalIndices"/> when a filter is active.</summary>
    private int _filteredCount;

    /// <summary>
    /// Raised when items are added, cleared, or re-filtered so WPF UI controls refresh their rows.
    /// </summary>
    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    /// <summary>
    /// Raised when <see cref="Count"/>, <see cref="TotalCount"/>, or the indexer changes.
    /// </summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Initializes a new bounded ring-buffer collection with the given maximum capacity.
    /// </summary>
    /// <param name="capacity">Maximum number of items retained before oldest items are evicted (default 5000).</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="capacity"/> is zero or negative.</exception>
    public BoundedLogCollection(int capacity = 5000)
    {
        // Reject invalid non-positive capacities right away before allocating the array.
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        // Save the fixed capacity and allocate the single backing array once.
        _capacity = capacity;
        _ring = new T[capacity];
    }

    /// <summary>Gets the maximum number of items this ring buffer can retain.</summary>
    public int Capacity => _capacity;

    /// <summary>Gets the total number of unfiltered items currently stored in the ring buffer.</summary>
    public int TotalCount => _count;

    /// <summary>
    /// Gets the number of currently visible items (the filtered match count if a filter is active,
    /// otherwise <see cref="TotalCount"/>).
    /// </summary>
    public int Count => _filteredLogicalIndices is not null ? _filteredCount : _count;

    /// <summary>Gets whether a filter projection is currently active on this collection.</summary>
    public bool IsFiltered => _filteredLogicalIndices is not null;

    /// <summary>
    /// Gets the item at the specified visible <paramref name="index"/> (taking any active filter into account).
    /// C# syntax note: <c>this[int index]</c> defines an indexer so callers can write <c>collection[i]</c>.
    /// </summary>
    /// <param name="index">Zero-based visible row index.</param>
    /// <returns>The item at that visible index.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="index"/> is negative or &gt;= <see cref="Count"/>.</exception>
    public T this[int index]
    {
        get
        {
            // Capture Count once; casting to (uint) checks both "< 0" and ">= count" in a single comparison.
            int count = Count;
            if ((uint)index >= (uint)count)
                throw new ArgumentOutOfRangeException(nameof(index));

            // If filtered, translate the visible row index to its logical ring position; otherwise use index directly.
            int logical = _filteredLogicalIndices is not null ? _filteredLogicalIndices[index] : index;
            return GetLogicalItem(logical);
        }
    }

    /// <summary>
    /// Non-generic <see cref="IList"/> indexer required by WPF <c>DataGrid</c> virtualization.
    /// Reading returns the typed item; writing throws because modifications must go through batch methods.
    /// </summary>
    /// <param name="index">Zero-based visible index.</param>
    /// <returns>The boxed item at <paramref name="index"/>.</returns>
    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException("BoundedLogCollection is read-only through IList.");
    }

    /// <summary>Gets <c>true</c> because WPF should treat the <see cref="IList"/> view as read-only.</summary>
    public bool IsReadOnly => true;

    /// <summary>Gets <c>false</c> because the logical count grows/changes up to <see cref="Capacity"/>.</summary>
    public bool IsFixedSize => false;

    /// <summary>Gets <c>false</c> because this collection is not thread-safe (must be updated on the UI thread).</summary>
    public bool IsSynchronized => false;

    /// <summary>Gets the synchronization object required by the legacy <see cref="ICollection"/> interface.</summary>
    public object SyncRoot => this;

    /// <summary>
    /// Retrieves an item by its unfiltered chronological index (0 = oldest retained item, <see cref="TotalCount"/> - 1 = newest).
    /// </summary>
    /// <param name="logicalIndex">Zero-based chronological index in the unfiltered ring buffer.</param>
    /// <returns>The stored item at <paramref name="logicalIndex"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="logicalIndex"/> is outside [0, <see cref="TotalCount"/>).</exception>
    public T GetLogicalItem(int logicalIndex)
    {
        // Unsigned cast catches both negative indices and indices >= _count in one check.
        if ((uint)logicalIndex >= (uint)_count)
            throw new ArgumentOutOfRangeException(nameof(logicalIndex));

        // Wrap around the end of _ring using modulo (%) to convert logical age into physical array slot.
        int physical = (_head + logicalIndex) % _capacity;
        return _ring[physical];
    }

    /// <summary>
    /// Copies all stored (unfiltered) items in chronological order into a new array,
    /// safe for background filtering without touching the UI-bound collection.
    /// </summary>
    /// <returns>A newly allocated array containing all current items from oldest to newest.</returns>
    public T[] CaptureSnapshot()
    {
        // Return a shared empty array immediately if nothing is stored yet.
        if (_count == 0)
            return Array.Empty<T>();

        // Allocate the destination array, then copy in 1 or 2 contiguous slices depending on ring wrap-around.
        var copy = new T[_count];
        int firstPart = Math.Min(_count, _capacity - _head);
        Array.Copy(_ring, _head, copy, 0, firstPart);

        // If the ring wrapped past the end of _ring, copy the remaining prefix starting at index 0.
        if (firstPart < _count)
            Array.Copy(_ring, 0, copy, firstPart, _count - firstPart);

        return copy;
    }

    /// <summary>
    /// Copies only the currently visible (possibly filtered) items into a new snapshot list.
    /// </summary>
    /// <returns>A read-only list of the currently displayed items in visible order.</returns>
    public IReadOnlyList<T> CaptureDisplayedSnapshot()
    {
        // Return an empty array quickly when no visible rows exist.
        int count = Count;
        if (count == 0)
            return Array.Empty<T>();

        // Copy each visible item through the indexer so active filtering is respected.
        var copy = new T[count];
        for (int i = 0; i < count; i++)
            copy[i] = this[i];
        return copy;
    }

    /// <summary>
    /// Appends a batch of new items to the ring buffer, evicting oldest entries when full,
    /// and updates or rebuilds any active filter before notifying the UI once.
    /// </summary>
    /// <param name="items">Chronological list of new items to append.</param>
    /// <param name="activeFilterPredicate">
    /// Optional filter predicate (<c>Func&lt;T, bool&gt;</c> lambda) used to incrementally test newly appended items
    /// when no eviction happened, or to rebuild the filter when items were evicted.
    /// </param>
    public void AppendBatch(IReadOnlyList<T> items, Func<T, bool>? activeFilterPredicate = null)
    {
        // Ensure the caller didn't pass a null list; exit early if the batch is empty.
        ArgumentNullException.ThrowIfNull(items);
        int incoming = items.Count;
        if (incoming == 0)
            return;

        // If the incoming batch itself exceeds capacity, skip earlier items that would be evicted anyway.
        int startOffset = incoming > _capacity ? incoming - _capacity : 0;
        bool evicted = false;

        // Append each retained item into the ring buffer.
        for (int i = startOffset; i < incoming; i++)
        {
            if (_count < _capacity)
            {
                // Buffer still has free slots: write at the tail position and grow _count.
                int tail = (_head + _count) % _capacity;
                _ring[tail] = items[i];
                _count++;
            }
            else
            {
                // Buffer is full: overwrite the oldest slot at _head and advance _head forward by 1.
                _ring[_head] = items[i];
                _head = (_head + 1) % _capacity;
                evicted = true;
            }
        }

        // If a filter is currently active, keep _filteredLogicalIndices synchronized with the updated ring.
        if (_filteredLogicalIndices is not null)
        {
            // If old items were evicted (shifting all logical indices) or no predicate was supplied,
            // we must recompute the filter across the buffer; otherwise we can test only the newly added tail.
            if (evicted || activeFilterPredicate is null)
            {
                RebuildFilterState(activeFilterPredicate);
            }
            else
            {
                int addedStart = _count - (incoming - startOffset);
                int[] indices = _filteredLogicalIndices;
                int matchedCount = _filteredCount;

                // Test only the newly appended logical indices and append matching indices to the lookup array.
                for (int logical = addedStart; logical < _count; logical++)
                {
                    if (!activeFilterPredicate(GetLogicalItem(logical)))
                        continue;

                    // Grow the filtered index array dynamically if we ran out of room.
                    if (matchedCount >= indices.Length)
                    {
                        int nextLen = indices.Length == 0 ? 256 : Math.Min(_capacity, indices.Length * 2);
                        if (nextLen <= matchedCount)
                            nextLen = matchedCount + 64;
                        Array.Resize(ref indices, nextLen);
                        _filteredLogicalIndices = indices;
                    }

                    indices[matchedCount++] = logical;
                }

                _filteredCount = matchedCount;
            }
        }

        // Fire a single Reset notification for the whole batch so the DataGrid refreshes once instead of per item.
        RaiseResetNotifications();
    }

    /// <summary>
    /// Installs pre-computed filter match indices (typically computed on a background thread),
    /// or passes <c>null</c> to clear filtering and show all items.
    /// </summary>
    /// <param name="filteredLogicalIndices">Array of logical ring indices matching the filter, or <c>null</c> to unfilter.</param>
    /// <param name="filteredCount">Number of valid entries in <paramref name="filteredLogicalIndices"/>.</param>
    public void ApplyFilter(int[]? filteredLogicalIndices, int filteredCount)
    {
        // Passing null clears any active filter; if already unfiltered, skip raising redundant UI events.
        if (filteredLogicalIndices is null)
        {
            if (_filteredLogicalIndices is null)
                return;

            _filteredLogicalIndices = null;
            _filteredCount = 0;
        }
        else
        {
            // Store the new index array and clamp the match count so it cannot exceed _count.
            _filteredLogicalIndices = filteredLogicalIndices;
            _filteredCount = Math.Min(filteredCount, _count);
        }

        // Notify WPF bindings that visible rows and counts changed.
        RaiseResetNotifications();
    }

    /// <summary>
    /// Re-evaluates a filter predicate synchronously on the calling thread and notifies the UI.
    /// </summary>
    /// <param name="predicate">Predicate returning <c>true</c> for rows to keep, or <c>null</c> to clear the filter.</param>
    public void RebuildFilterSynchronously(Func<T, bool>? predicate)
    {
        // Recompute _filteredLogicalIndices and _filteredCount, then notify the UI.
        RebuildFilterState(predicate);
        RaiseResetNotifications();
    }

    /// <summary>
    /// Recomputes <see cref="_filteredLogicalIndices"/> and <see cref="_filteredCount"/> without raising UI events.
    /// </summary>
    /// <param name="predicate">Filter predicate, or <c>null</c> to clear filtering.</param>
    private void RebuildFilterState(Func<T, bool>? predicate)
    {
        // A null predicate disables filtering altogether.
        if (predicate is null)
        {
            _filteredLogicalIndices = null;
            _filteredCount = 0;
            return;
        }

        // Scan every logical item from oldest (0) to newest (_count - 1) and collect matching indices.
        var matched = new List<int>(Math.Min(_count, 512));
        for (int i = 0; i < _count; i++)
        {
            if (predicate(GetLogicalItem(i)))
                matched.Add(i);
        }

        // Save the resulting index array and count.
        _filteredLogicalIndices = matched.ToArray();
        _filteredCount = matched.Count;
    }

    /// <summary>
    /// Removes all items and clears any active filter, releasing object references in the ring array.
    /// </summary>
    public void Clear()
    {
        // Skip work and notifications if the buffer is already empty and unfiltered.
        if (_count == 0 && _filteredLogicalIndices is null)
            return;

        // Zero out slots so GC can reclaim item memory, reset head/count/filter state, and refresh UI.
        Array.Clear(_ring, 0, _ring.Length);
        _head = 0;
        _count = 0;
        _filteredLogicalIndices = null;
        _filteredCount = 0;
        RaiseResetNotifications();
    }

    /// <summary>
    /// Fires property and collection reset events using cached event-arg instances (zero allocations).
    /// </summary>
    private void RaiseResetNotifications()
    {
        // Notify WPF bindings for TotalCount, Count, indexer ("Item[]"), and CollectionChanged Reset.
        PropertyChanged?.Invoke(this, TotalCountChangedArgs);
        PropertyChanged?.Invoke(this, CountChangedArgs);
        PropertyChanged?.Invoke(this, IndexerChangedArgs);
        CollectionChanged?.Invoke(this, ResetArgs);
    }

    /// <summary>
    /// Returns a generic enumerator that yields each currently visible item in order.
    /// C# syntax note: <c>yield return</c> lazily produces one item per iteration in <c>foreach</c> loops.
    /// </summary>
    /// <returns>An enumerator over visible items.</returns>
    public IEnumerator<T> GetEnumerator()
    {
        // Snapshot Count at start and yield each visible element sequentially.
        int count = Count;
        for (int i = 0; i < count; i++)
            yield return this[i];
    }

    /// <summary>Non-generic <see cref="IEnumerable"/> entry point forwarding to <see cref="GetEnumerator"/>.</summary>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Determines whether <paramref name="value"/> is present in the currently visible view.</summary>
    /// <param name="value">Object to search for.</param>
    /// <returns><c>true</c> if found; otherwise <c>false</c>.</returns>
    public bool Contains(object? value) => IndexOf(value) >= 0;

    /// <summary>
    /// Finds the visible index of <paramref name="value"/> using <see cref="EqualityComparer{T}.Default"/>.
    /// </summary>
    /// <param name="value">Object to locate.</param>
    /// <returns>Zero-based visible index if found, or <c>-1</c> if absent or wrong type.</returns>
    public int IndexOf(object? value)
    {
        // Return -1 immediately if the passed object is not of type T.
        if (value is not T typed)
            return -1;

        // Scan visible items sequentially until an equal item is found.
        var comparer = EqualityComparer<T>.Default;
        int count = Count;
        for (int i = 0; i < count; i++)
        {
            if (comparer.Equals(this[i], typed))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Copies all currently visible items into a target <see cref="Array"/> starting at <paramref name="index"/>.
    /// Required by <see cref="ICollection"/>.
    /// </summary>
    /// <param name="array">Destination array.</param>
    /// <param name="index">Starting index in <paramref name="array"/>.</param>
    public void CopyTo(Array array, int index)
    {
        // Validate non-null target array, then copy each visible element.
        ArgumentNullException.ThrowIfNull(array);
        int count = Count;
        for (int i = 0; i < count; i++)
            array.SetValue(this[i], index + i);
    }

    /// <summary>Explicit <see cref="IList.Add"/> implementation (unsupported; use <see cref="AppendBatch"/>).</summary>
    int IList.Add(object? value) => throw new NotSupportedException();

    /// <summary>Explicit <see cref="IList.Clear"/> implementation (unsupported; use <see cref="Clear"/>).</summary>
    void IList.Clear() => throw new NotSupportedException();

    /// <summary>Explicit <see cref="IList.Insert"/> implementation (unsupported on read-only <see cref="IList"/> view).</summary>
    void IList.Insert(int index, object? value) => throw new NotSupportedException();

    /// <summary>Explicit <see cref="IList.Remove"/> implementation (unsupported on read-only <see cref="IList"/> view).</summary>
    void IList.Remove(object? value) => throw new NotSupportedException();

    /// <summary>Explicit <see cref="IList.RemoveAt"/> implementation (unsupported on read-only <see cref="IList"/> view).</summary>
    void IList.RemoveAt(int index) => throw new NotSupportedException();
}

