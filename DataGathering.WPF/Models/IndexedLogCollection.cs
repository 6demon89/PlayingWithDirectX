using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DataGathering.WPF.Models;

/// <summary>
/// High-throughput virtualized log collection backed by a contiguous array and optional index projection.
/// Implements non-generic <see cref="IList"/> so WPF <see cref="System.Windows.Controls.DataGrid"/>
/// performs O(1) indexed lookup without enumerating hundreds of thousands of rows.
/// </summary>
public sealed class IndexedLogCollection<T> : IReadOnlyList<T>, IList, INotifyCollectionChanged, INotifyPropertyChanged
{
    private const int DefaultCapacity = 1024;
    private static readonly PropertyChangedEventArgs CountChangedArgs = new(nameof(Count));
    private static readonly PropertyChangedEventArgs TotalCountChangedArgs = new(nameof(TotalCount));
    private static readonly PropertyChangedEventArgs IndexerChangedArgs = new("Item[]");
    private static readonly NotifyCollectionChangedEventArgs ResetArgs = new(NotifyCollectionChangedAction.Reset);

    private T[] _items = Array.Empty<T>();
    private int _count;
    private int[]? _filteredIndices;
    private int _filteredCount;

    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    public int TotalCount => _count;

    public int Count => _filteredIndices is not null ? _filteredCount : _count;

    public bool IsFiltered => _filteredIndices is not null;

    public T this[int index]
    {
        get
        {
            int count = Count;
            if ((uint)index >= (uint)count)
                throw new ArgumentOutOfRangeException(nameof(index));

            return _filteredIndices is not null
                ? _items[_filteredIndices[index]]
                : _items[index];
        }
    }

    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException("IndexedLogCollection is read-only through IList.");
    }

    public bool IsReadOnly => true;
    public bool IsFixedSize => false;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public void ReplaceAll(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        int newCount = items.Count;
        if (newCount > _items.Length)
        {
            _items = new T[Math.Max(DefaultCapacity, newCount)];
        }
        else if (newCount < _count)
        {
            Array.Clear(_items, newCount, _count - newCount);
        }

        if (items is T[] array)
        {
            Array.Copy(array, _items, newCount);
        }
        else
        {
            for (int i = 0; i < newCount; i++)
                _items[i] = items[i];
        }

        _count = newCount;
        _filteredIndices = null;
        _filteredCount = 0;
        RaiseResetNotifications();
    }

    public int AddRange(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        int incoming = items.Count;
        if (incoming == 0)
            return _count;

        int startIndex = _count;
        int required = startIndex + incoming;
        EnsureCapacity(required);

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
        if (_filteredIndices is null)
            RaiseResetNotifications();
        else
            PropertyChanged?.Invoke(this, TotalCountChangedArgs);

        return startIndex;
    }

    public void Clear()
    {
        if (_count == 0 && _filteredIndices is null)
            return;

        Array.Clear(_items, 0, _count);
        _count = 0;
        _filteredIndices = null;
        _filteredCount = 0;
        RaiseResetNotifications();
    }

    public (T[] Items, int Count) CaptureSnapshot() => (_items, _count);

    public void ApplyFilter(int[]? filteredIndices, int filteredCount)
    {
        if (filteredIndices is null)
        {
            if (_filteredIndices is null)
                return;

            _filteredIndices = null;
            _filteredCount = 0;
        }
        else
        {
            _filteredIndices = filteredIndices;
            _filteredCount = filteredCount;
        }

        RaiseResetNotifications();
    }

    public void AppendFilteredMatches(int startSourceIndex, Func<T, bool> predicate)
    {
        if (_filteredIndices is null)
        {
            RaiseResetNotifications();
            return;
        }

        int currentTotal = _count;
        if (startSourceIndex >= currentTotal)
            return;

        int added = 0;
        int[] indices = _filteredIndices;
        int matchedCount = _filteredCount;

        for (int i = startSourceIndex; i < currentTotal; i++)
        {
            if (!predicate(_items[i]))
                continue;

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
        if (added > 0)
            RaiseResetNotifications();
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _items.Length)
            return;

        int nextCapacity = _items.Length == 0 ? DefaultCapacity : _items.Length * 2;
        while (nextCapacity < required)
            nextCapacity *= 2;

        var grown = new T[nextCapacity];
        if (_count > 0)
            Array.Copy(_items, grown, _count);

        _items = grown;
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

