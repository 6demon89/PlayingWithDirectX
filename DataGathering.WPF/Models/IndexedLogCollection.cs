// ============================================================================
// File: IndexedLogCollection.cs
// Purpose: A growable, array-backed log collection designed for large historical
//          BLE telegram logs (hundreds of thousands of rows). Uses an optional
//          filtered index array so searching/filtering never copies or reallocates
//          row objects, and exposes non-generic IList so WPF DataGrid virtualizes
//          scrolling in O(1) time.
// ============================================================================

using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DataGathering.WPF.Models;

/// <summary>
/// High-throughput virtualized log collection backed by a contiguous array and optional index projection.
/// Implements non-generic <see cref="IList"/> so WPF <see cref="System.Windows.Controls.DataGrid"/>
/// performs O(1) indexed lookup without enumerating hundreds of thousands of rows.
/// C# syntax note: <c>public sealed class IndexedLogCollection&lt;T&gt;</c> is a generic class
/// (parameterized by element type <c>T</c>) that cannot be inherited (<c>sealed</c>).
/// </summary>
/// <typeparam name="T">Type of log row stored in the collection.</typeparam>
public sealed class IndexedLogCollection<T> : IReadOnlyList<T>, IList, INotifyCollectionChanged, INotifyPropertyChanged
{
    /// <summary>Minimum initial array size allocated when growing from an empty array.</summary>
    private const int DefaultCapacity = 1024;

    /// <summary>Cached event-argument instance for <see cref="Count"/> change notifications.</summary>
    private static readonly PropertyChangedEventArgs CountChangedArgs = new(nameof(Count));

    /// <summary>Cached event-argument instance for <see cref="TotalCount"/> change notifications.</summary>
    private static readonly PropertyChangedEventArgs TotalCountChangedArgs = new(nameof(TotalCount));

    /// <summary>Cached event-argument instance telling WPF bindings that indexer entries changed.</summary>
    private static readonly PropertyChangedEventArgs IndexerChangedArgs = new("Item[]");

    /// <summary>Cached event-argument instance signaling a full collection reset to WPF.</summary>
    private static readonly NotifyCollectionChangedEventArgs ResetArgs = new(NotifyCollectionChangedAction.Reset);

    /// <summary>Contiguous backing array storing all unfiltered items from index 0 to <see cref="_count"/> - 1.</summary>
    private T[] _items = Array.Empty<T>();

    /// <summary>Number of active items stored in <see cref="_items"/>.</summary>
    private int _count;

    /// <summary>
    /// Optional lookup array mapping visible filtered row index -&gt; index in <see cref="_items"/>.
    /// <c>null</c> means no filter is active and all rows are visible.
    /// </summary>
    private int[]? _filteredIndices;

    /// <summary>Number of valid matching indices inside <see cref="_filteredIndices"/>.</summary>
    private int _filteredCount;

    /// <summary>Raised when rows are replaced, appended, cleared, or filtered so bound UI controls refresh.</summary>
    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    /// <summary>Raised when <see cref="Count"/>, <see cref="TotalCount"/>, or the indexer changes.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Gets the total number of unfiltered items stored in the backing array.</summary>
    public int TotalCount => _count;

    /// <summary>
    /// Gets the number of visible items (the filtered match count if a filter is applied,
    /// otherwise <see cref="TotalCount"/>).
    /// </summary>
    public int Count => _filteredIndices is not null ? _filteredCount : _count;

    /// <summary>Gets whether a filter index projection is currently active.</summary>
    public bool IsFiltered => _filteredIndices is not null;

    /// <summary>
    /// Gets the item at the specified visible <paramref name="index"/> in O(1) time.
    /// </summary>
    /// <param name="index">Zero-based visible row index.</param>
    /// <returns>The matching item from <see cref="_items"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="index"/> is negative or &gt;= <see cref="Count"/>.</exception>
    public T this[int index]
    {
        get
        {
            // Unsigned cast checks both "< 0" and ">= count" in a single comparison.
            int count = Count;
            if ((uint)index >= (uint)count)
                throw new ArgumentOutOfRangeException(nameof(index));

            // If filtered, look up the real source index via _filteredIndices; otherwise read directly.
            return _filteredIndices is not null
                ? _items[_filteredIndices[index]]
                : _items[index];
        }
    }

    /// <summary>
    /// Non-generic <see cref="IList"/> indexer used by WPF <c>DataGrid</c> UI virtualization.
    /// Writing is disallowed; callers must use <see cref="ReplaceAll"/> or <see cref="AddRange"/>.
    /// </summary>
    /// <param name="index">Zero-based visible index.</param>
    /// <returns>The item at <paramref name="index"/>.</returns>
    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException("IndexedLogCollection is read-only through IList.");
    }

    /// <summary>Gets <c>true</c> so WPF treats the <see cref="IList"/> binding interface as read-only.</summary>
    public bool IsReadOnly => true;

    /// <summary>Gets <c>false</c> because items can be added or replaced dynamically.</summary>
    public bool IsFixedSize => false;

    /// <summary>Gets <c>false</c> because mutations must happen on the UI thread.</summary>
    public bool IsSynchronized => false;

    /// <summary>Gets the synchronization object required by <see cref="ICollection"/>.</summary>
    public object SyncRoot => this;

    /// <summary>
    /// Replaces the entire contents of the collection with <paramref name="items"/>,
    /// clears any active filter, and fires one UI reset notification.
    /// </summary>
    /// <param name="items">New items to load into the collection.</param>
    public void ReplaceAll(IReadOnlyList<T> items)
    {
        // Reject null input immediately.
        ArgumentNullException.ThrowIfNull(items);

        int newCount = items.Count;

        // Reallocate _items if the new batch is larger; otherwise clear leftover tail references if it shrank.
        if (newCount > _items.Length)
        {
            _items = new T[Math.Max(DefaultCapacity, newCount)];
        }
        else if (newCount < _count)
        {
            Array.Clear(_items, newCount, _count - newCount);
        }

        // Fast-path block copy when the source is already an array; otherwise copy item by item.
        if (items is T[] array)
        {
            Array.Copy(array, _items, newCount);
        }
        else
        {
            for (int i = 0; i < newCount; i++)
                _items[i] = items[i];
        }

        // Update count, drop any previous filter projection, and notify the UI once.
        _count = newCount;
        _filteredIndices = null;
        _filteredCount = 0;
        RaiseResetNotifications();
    }

    /// <summary>
    /// Appends a batch of new items to the end of the backing array without clearing existing items.
    /// </summary>
    /// <param name="items">Items to append.</param>
    /// <returns>
    /// The source starting index where the newly appended items begin (useful for passing to
    /// <see cref="AppendFilteredMatches"/> when a filter is active).
    /// </returns>
    public int AddRange(IReadOnlyList<T> items)
    {
        // Validate non-null input and exit early if there is nothing to append.
        ArgumentNullException.ThrowIfNull(items);

        int incoming = items.Count;
        if (incoming == 0)
            return _count;

        // Remember where the new slice starts and grow the backing array if needed.
        int startIndex = _count;
        int required = startIndex + incoming;
        EnsureCapacity(required);

        // Copy incoming items into _items starting at startIndex.
        if (items is T[] array)
        {
            Array.Copy(array, 0, _items, startIndex, incoming);
        }
        else
        {
            for (int i = 0; i < incoming; i++)
                _items[startIndex + i] = items[i];
        }

        _count = required;

        // If unfiltered, tell the DataGrid to refresh immediately; if filtered, only TotalCount changed
        // for now until AppendFilteredMatches processes the newly added slice.
        if (_filteredIndices is null)
            RaiseResetNotifications();
        else
            PropertyChanged?.Invoke(this, TotalCountChangedArgs);

        return startIndex;
    }

    /// <summary>
    /// Clears all stored items and any active filter, releasing references for garbage collection.
    /// </summary>
    public void Clear()
    {
        // Avoid redundant work and UI events if already empty and unfiltered.
        if (_count == 0 && _filteredIndices is null)
            return;

        // Clear populated array slots, reset counters and filter projection, and notify the UI.
        Array.Clear(_items, 0, _count);
        _count = 0;
        _filteredIndices = null;
        _filteredCount = 0;
        RaiseResetNotifications();
    }

    /// <summary>
    /// Returns a direct reference to the current backing array and active element count so a
    /// background task can scan items for filtering.
    /// C# syntax note: <c>(T[] Items, int Count)</c> is a value tuple returning two named fields at once.
    /// </summary>
    /// <returns>A tuple containing the internal array and the number of valid items in it.</returns>
    public (T[] Items, int Count) CaptureSnapshot() => (_items, _count);

    /// <summary>
    /// Applies a pre-computed array of matching source indices (or <c>null</c> to remove the filter)
    /// and notifies the UI to refresh.
    /// </summary>
    /// <param name="filteredIndices">Array of matching indices into <see cref="_items"/>, or <c>null</c> to unfilter.</param>
    /// <param name="filteredCount">Number of valid entries in <paramref name="filteredIndices"/>.</param>
    public void ApplyFilter(int[]? filteredIndices, int filteredCount)
    {
        // Passing null clears filtering; skip notification if already unfiltered.
        if (filteredIndices is null)
        {
            if (_filteredIndices is null)
                return;

            _filteredIndices = null;
            _filteredCount = 0;
        }
        else
        {
            // Store the new index lookup array and match count.
            _filteredIndices = filteredIndices;
            _filteredCount = filteredCount;
        }

        // Notify WPF bindings that visible rows and counts changed.
        RaiseResetNotifications();
    }

    /// <summary>
    /// Incrementally tests newly appended items starting at <paramref name="startSourceIndex"/>
    /// against <paramref name="predicate"/> and appends matching indices to the active filter.
    /// </summary>
    /// <param name="startSourceIndex">Source index returned by <see cref="AddRange"/> where new items start.</param>
    /// <param name="predicate">Filter predicate (<c>Func&lt;T, bool&gt;</c>) returning <c>true</c> for rows to display.</param>
    public void AppendFilteredMatches(int startSourceIndex, Func<T, bool> predicate)
    {
        // If no filter is active anymore, simply notify the UI so the new rows appear.
        if (_filteredIndices is null)
        {
            RaiseResetNotifications();
            return;
        }

        // Nothing to scan if startSourceIndex is already at or past the end.
        int currentTotal = _count;
        if (startSourceIndex >= currentTotal)
            return;

        int added = 0;
        int[] indices = _filteredIndices;
        int matchedCount = _filteredCount;

        // Scan only the newly added tail range [startSourceIndex .. currentTotal - 1].
        for (int i = startSourceIndex; i < currentTotal; i++)
        {
            if (!predicate(_items[i]))
                continue;

            // Expand the filtered index buffer by doubling when full.
            if (matchedCount >= indices.Length)
            {
                int newLength = indices.Length == 0 ? DefaultCapacity : indices.Length * 2;
                Array.Resize(ref indices, newLength);
                _filteredIndices = indices;
            }

            indices[matchedCount++] = i;
            added++;
        }

        _filteredCount = matchedCount;

        // Only force a UI DataGrid reset if at least one new row actually matched the active filter.
        if (added > 0)
            RaiseResetNotifications();
    }

    /// <summary>
    /// Ensures the internal backing array <see cref="_items"/> can hold at least <paramref name="required"/> elements,
    /// growing by powers of two to keep amortized append cost O(1).
    /// </summary>
    /// <param name="required">Minimum capacity needed.</param>
    private void EnsureCapacity(int required)
    {
        // Already large enough; nothing to allocate.
        if (required <= _items.Length)
            return;

        // Start at DefaultCapacity (1024) or double the current length until it fits.
        int nextCapacity = _items.Length == 0 ? DefaultCapacity : _items.Length * 2;
        while (nextCapacity < required)
            nextCapacity *= 2;

        // Allocate the larger array and copy existing elements into it.
        var grown = new T[nextCapacity];
        if (_count > 0)
            Array.Copy(_items, grown, _count);

        _items = grown;
    }

    /// <summary>
    /// Fires property and collection reset events using cached event-arg instances.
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
    /// C# syntax note: <c>yield return</c> lazily returns one element at a time for <c>foreach</c> loops.
    /// </summary>
    /// <returns>An enumerator over visible items.</returns>
    public IEnumerator<T> GetEnumerator()
    {
        // Yield every visible element sequentially using the indexer.
        int count = Count;
        for (int i = 0; i < count; i++)
            yield return this[i];
    }

    /// <summary>Non-generic <see cref="IEnumerable"/> entry point forwarding to <see cref="GetEnumerator"/>.</summary>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Determines whether <paramref name="value"/> exists in the currently visible view.</summary>
    /// <param name="value">Object to search for.</param>
    /// <returns><c>true</c> if found; otherwise <c>false</c>.</returns>
    public bool Contains(object? value) => IndexOf(value) >= 0;

    /// <summary>
    /// Searches the visible items for <paramref name="value"/> using <see cref="EqualityComparer{T}.Default"/>.
    /// </summary>
    /// <param name="value">Object to locate.</param>
    /// <returns>Zero-based visible index if found, or <c>-1</c> if not found or incompatible type.</returns>
    public int IndexOf(object? value)
    {
        // Reject values that are not of type T immediately.
        if (value is not T typed)
            return -1;

        // Scan visible elements sequentially until a match is found.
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
    /// Copies all currently visible items into <paramref name="array"/> starting at <paramref name="index"/>.
    /// </summary>
    /// <param name="array">Target array.</param>
    /// <param name="index">Starting offset in <paramref name="array"/>.</param>
    public void CopyTo(Array array, int index)
    {
        // Validate target array, then copy each visible item sequentially.
        ArgumentNullException.ThrowIfNull(array);
        int count = Count;
        for (int i = 0; i < count; i++)
            array.SetValue(this[i], index + i);
    }

    /// <summary>Explicit <see cref="IList.Add"/> implementation (unsupported; use <see cref="AddRange"/>).</summary>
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

