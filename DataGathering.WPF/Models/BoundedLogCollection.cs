using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DataGathering.WPF.Models;

/// <summary>
/// Fixed-capacity O(1) ring-buffer collection implementing non-generic <see cref="IList"/>
/// for virtualized WPF <see cref="System.Windows.Controls.DataGrid"/> binding without array-shift churn.
/// Supports optional filtered logical index projection.
/// </summary>
public sealed class BoundedLogCollection<T> : IReadOnlyList<T>, IList, INotifyCollectionChanged, INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs CountChangedArgs = new(nameof(Count));
    private static readonly PropertyChangedEventArgs TotalCountChangedArgs = new(nameof(TotalCount));
    private static readonly PropertyChangedEventArgs IndexerChangedArgs = new("Item[]");
    private static readonly NotifyCollectionChangedEventArgs ResetArgs = new(NotifyCollectionChangedAction.Reset);

    private readonly T[] _ring;
    private readonly int _capacity;
    private int _head;
    private int _count;
    private int[]? _filteredLogicalIndices;
    private int _filteredCount;

    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    public BoundedLogCollection(int capacity = 5000)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));

        _capacity = capacity;
        _ring = new T[capacity];
    }

    public int Capacity => _capacity;
    public int TotalCount => _count;
    public int Count => _filteredLogicalIndices is not null ? _filteredCount : _count;
    public bool IsFiltered => _filteredLogicalIndices is not null;

    public T this[int index]
    {
        get
        {
            int count = Count;
            if ((uint)index >= (uint)count)
                throw new ArgumentOutOfRangeException(nameof(index));

            int logical = _filteredLogicalIndices is not null ? _filteredLogicalIndices[index] : index;
            return GetLogicalItem(logical);
        }
    }

    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException("BoundedLogCollection is read-only through IList.");
    }

    public bool IsReadOnly => true;
    public bool IsFixedSize => false;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public T GetLogicalItem(int logicalIndex)
    {
        if ((uint)logicalIndex >= (uint)_count)
            throw new ArgumentOutOfRangeException(nameof(logicalIndex));

        int physical = (_head + logicalIndex) % _capacity;
        return _ring[physical];
    }

    public T[] CaptureSnapshot()
    {
        if (_count == 0)
            return Array.Empty<T>();

        var copy = new T[_count];
        int firstPart = Math.Min(_count, _capacity - _head);
        Array.Copy(_ring, _head, copy, 0, firstPart);
        if (firstPart < _count)
            Array.Copy(_ring, 0, copy, firstPart, _count - firstPart);

        return copy;
    }

    public IReadOnlyList<T> CaptureDisplayedSnapshot()
    {
        int count = Count;
        if (count == 0)
            return Array.Empty<T>();

        var copy = new T[count];
        for (int i = 0; i < count; i++)
            copy[i] = this[i];
        return copy;
    }

    public void AppendBatch(IReadOnlyList<T> items, Func<T, bool>? activeFilterPredicate = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        int incoming = items.Count;
        if (incoming == 0)
            return;

        int startOffset = incoming > _capacity ? incoming - _capacity : 0;
        bool evicted = false;

        for (int i = startOffset; i < incoming; i++)
        {
            if (_count < _capacity)
            {
                int tail = (_head + _count) % _capacity;
                _ring[tail] = items[i];
                _count++;
            }
            else
            {
                _ring[_head] = items[i];
                _head = (_head + 1) % _capacity;
                evicted = true;
            }
        }

        if (_filteredLogicalIndices is not null)
        {
            if (evicted || activeFilterPredicate is null)
            {
                RebuildFilterState(activeFilterPredicate);
            }
            else
            {
                int addedStart = _count - (incoming - startOffset);
                int[] indices = _filteredLogicalIndices;
                int matchedCount = _filteredCount;

                for (int logical = addedStart; logical < _count; logical++)
                {
                    if (!activeFilterPredicate(GetLogicalItem(logical)))
                        continue;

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

        RaiseResetNotifications();
    }

    public void ApplyFilter(int[]? filteredLogicalIndices, int filteredCount)
    {
        if (filteredLogicalIndices is null)
        {
            if (_filteredLogicalIndices is null)
                return;

            _filteredLogicalIndices = null;
            _filteredCount = 0;
        }
        else
        {
            _filteredLogicalIndices = filteredLogicalIndices;
            _filteredCount = Math.Min(filteredCount, _count);
        }

        RaiseResetNotifications();
    }

    public void RebuildFilterSynchronously(Func<T, bool>? predicate)
    {
        RebuildFilterState(predicate);
        RaiseResetNotifications();
    }

    private void RebuildFilterState(Func<T, bool>? predicate)
    {
        if (predicate is null)
        {
            _filteredLogicalIndices = null;
            _filteredCount = 0;
            return;
        }

        var matched = new List<int>(Math.Min(_count, 512));
        for (int i = 0; i < _count; i++)
        {
            if (predicate(GetLogicalItem(i)))
                matched.Add(i);
        }

        _filteredLogicalIndices = matched.ToArray();
        _filteredCount = matched.Count;
    }

    public void Clear()
    {
        if (_count == 0 && _filteredLogicalIndices is null)
            return;

        Array.Clear(_ring, 0, _ring.Length);
        _head = 0;
        _count = 0;
        _filteredLogicalIndices = null;
        _filteredCount = 0;
        RaiseResetNotifications();
    }

    private void RaiseResetNotifications()
    {
        PropertyChanged?.Invoke(this, TotalCountChangedArgs);
        PropertyChanged?.Invoke(this, CountChangedArgs);
        PropertyChanged?.Invoke(this, IndexerChangedArgs);
        CollectionChanged?.Invoke(this, ResetArgs);
    }

    public IEnumerator<T> GetEnumerator()
    {
        int count = Count;
        for (int i = 0; i < count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Contains(object? value) => IndexOf(value) >= 0;

    public int IndexOf(object? value)
    {
        if (value is not T typed)
            return -1;

        var comparer = EqualityComparer<T>.Default;
        int count = Count;
        for (int i = 0; i < count; i++)
        {
            if (comparer.Equals(this[i], typed))
                return i;
        }
        return -1;
    }

    public void CopyTo(Array array, int index)
    {
        ArgumentNullException.ThrowIfNull(array);
        int count = Count;
        for (int i = 0; i < count; i++)
            array.SetValue(this[i], index + i);
    }

    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
}

