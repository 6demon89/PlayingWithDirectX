using DataGathering.Charts.Models;
using System.Buffers.Binary;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;

namespace DataGathering.Charts.Ipc;

public sealed class SharedChartDataWriter : IDisposable
{
    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly Mutex _mutex;
    private readonly int _capacity;
    private long _generation;
    private int _disposed;

    public SharedChartDataWriter(string name, int capacity = 500_000)
    {
        SharedChartMemoryLayout.ValidateNameAndCapacity(name, capacity);
        _capacity = capacity;
        long mapSize = SharedChartMemoryLayout.GetMapSize(capacity);
        _mapping = MemoryMappedFile.CreateOrOpen(name, mapSize, MemoryMappedFileAccess.ReadWrite);
        _view = _mapping.CreateViewAccessor(0, mapSize, MemoryMappedFileAccess.ReadWrite);
        _mutex = new Mutex(false, SharedChartMemoryLayout.GetMutexName(name));

        try
        {
            SharedChartMemoryLayout.Acquire(_mutex);
            try
            {
                uint magic = _view.ReadUInt32(SharedChartMemoryLayout.MagicOffset);
                if (magic == 0)
                {
                    _view.Write(SharedChartMemoryLayout.VersionOffset, SharedChartMemoryLayout.Version);
                    _view.Write(SharedChartMemoryLayout.CapacityOffset, capacity);
                    _view.Write(SharedChartMemoryLayout.CountOffset, 0);
                    _view.Write(SharedChartMemoryLayout.GenerationOffset, 0L);
                    _view.Write(SharedChartMemoryLayout.MagicOffset, SharedChartMemoryLayout.Magic);
                    _view.Flush();
                }
                else
                {
                    SharedChartMemoryLayout.ValidateHeader(_view, capacity);
                }
                _generation = _view.ReadInt64(SharedChartMemoryLayout.GenerationOffset);
            }
            finally
            {
                _mutex.ReleaseMutex();
            }
        }
        catch
        {
            _view.Dispose();
            _mapping.Dispose();
            _mutex.Dispose();
            throw;
        }
    }

    public void Write(IEnumerable<ChartItem> items)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(items);

        var snapshot = items.Take(_capacity + 1).ToArray();
        if (snapshot.Length > _capacity)
            throw new ArgumentException($"The shared chart mapping can hold at most {_capacity} points.", nameof(items));

        byte[] records = new byte[checked(snapshot.Length * SharedChartMemoryLayout.RecordSize)];
        for (int i = 0; i < snapshot.Length; i++)
        {
            var item = snapshot[i];
            Span<byte> record = records.AsSpan(i * SharedChartMemoryLayout.RecordSize, SharedChartMemoryLayout.RecordSize);
            BinaryPrimitives.WriteInt64LittleEndian(record, BitConverter.DoubleToInt64Bits(item.XValue));
            BinaryPrimitives.WriteInt32LittleEndian(record[8..], BitConverter.SingleToInt32Bits(item.YValue));

            string senderId = item.SenderID ?? string.Empty;
            int senderLength = Encoding.UTF8.GetByteCount(senderId);
            if (senderLength > SharedChartMemoryLayout.SenderIdBytes)
                throw new ArgumentException($"Sender IDs must encode to at most {SharedChartMemoryLayout.SenderIdBytes} UTF-8 bytes.", nameof(items));
            BinaryPrimitives.WriteInt32LittleEndian(record[12..], senderLength);
            Encoding.UTF8.GetBytes(senderId.AsSpan(), record.Slice(16, SharedChartMemoryLayout.SenderIdBytes));

            string postfix = item.LabelXPostfix ?? string.Empty;
            int postfixLength = Encoding.UTF8.GetByteCount(postfix);
            if (postfixLength > SharedChartMemoryLayout.LabelPostfixBytes)
                throw new ArgumentException($"Label postfixes must encode to at most {SharedChartMemoryLayout.LabelPostfixBytes} UTF-8 bytes.", nameof(items));
            BinaryPrimitives.WriteInt32LittleEndian(record[80..], postfixLength);
            Encoding.UTF8.GetBytes(postfix.AsSpan(), record.Slice(84, SharedChartMemoryLayout.LabelPostfixBytes));
        }

        if (!SharedChartMemoryLayout.TryAcquire(_mutex, timeoutMs: 2000))
            throw new TimeoutException("Timed out acquiring shared chart memory mutex for write.");
        try
        {
            if (records.Length > 0)
                _view.WriteArray(SharedChartMemoryLayout.HeaderSize, records, 0, records.Length);
            _view.Write(SharedChartMemoryLayout.CountOffset, snapshot.Length);
            _view.Write(SharedChartMemoryLayout.GenerationOffset, ++_generation);
            _view.Flush();
        }
        finally
        {
            _mutex.ReleaseMutex();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _mutex.Dispose();
        _view.Dispose();
        _mapping.Dispose();
    }
}

public sealed class SharedChartDataReader : IDisposable
{
    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly Mutex _mutex;
    private readonly int _capacity;
    private long _lastGeneration = -1;
    private int _disposed;

    private SharedChartDataReader(string name)
    {
        _mapping = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
        _view = _mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        _mutex = new Mutex(false, SharedChartMemoryLayout.GetMutexName(name));

        try
        {
            SharedChartMemoryLayout.Acquire(_mutex);
            try
            {
                _capacity = SharedChartMemoryLayout.ValidateHeader(_view, null);
            }
            finally
            {
                _mutex.ReleaseMutex();
            }
        }
        catch
        {
            _view.Dispose();
            _mapping.Dispose();
            _mutex.Dispose();
            throw;
        }
    }

    public static SharedChartDataReader Open(string name)
    {
        SharedChartMemoryLayout.ValidateNameAndCapacity(name, 1);
        return new SharedChartDataReader(name);
    }

    public bool TryReadSnapshot(out ChartItem[] items, int mutexTimeoutMs = 5)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!SharedChartMemoryLayout.TryAcquire(_mutex, mutexTimeoutMs))
        {
            items = Array.Empty<ChartItem>();
            return false;
        }
        try
        {
            SharedChartMemoryLayout.ValidateHeader(_view, _capacity);
            long generation = _view.ReadInt64(SharedChartMemoryLayout.GenerationOffset);
            if (generation == _lastGeneration)
            {
                items = Array.Empty<ChartItem>();
                return false;
            }

            int count = _view.ReadInt32(SharedChartMemoryLayout.CountOffset);
            if (count < 0 || count > _capacity)
                throw new InvalidDataException("The shared chart mapping contains an invalid point count.");

            byte[] records = new byte[checked(count * SharedChartMemoryLayout.RecordSize)];
            if (records.Length > 0)
                _view.ReadArray(SharedChartMemoryLayout.HeaderSize, records, 0, records.Length);

            items = new ChartItem[count];
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> record = records.AsSpan(i * SharedChartMemoryLayout.RecordSize, SharedChartMemoryLayout.RecordSize);
                int senderLength = BinaryPrimitives.ReadInt32LittleEndian(record[12..]);
                int postfixLength = BinaryPrimitives.ReadInt32LittleEndian(record[80..]);
                if (senderLength < 0 || senderLength > SharedChartMemoryLayout.SenderIdBytes ||
                    postfixLength < 0 || postfixLength > SharedChartMemoryLayout.LabelPostfixBytes)
                    throw new InvalidDataException("The shared chart mapping contains an invalid string length.");

                double x = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(record));
                float y = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(record[8..]));
                string senderId = Encoding.UTF8.GetString(record.Slice(16, senderLength));
                string postfix = Encoding.UTF8.GetString(record.Slice(84, postfixLength));
                items[i] = new ChartItem(x, y, senderId, postfix);
            }

            _lastGeneration = generation;
            return true;
        }
        finally
        {
            _mutex.ReleaseMutex();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _mutex.Dispose();
        _view.Dispose();
        _mapping.Dispose();
    }
}

internal static class SharedChartMemoryLayout
{
    internal const uint Magic = 0x44534348;
    internal const int Version = 2;
    internal const int MagicOffset = 0;
    internal const int VersionOffset = 4;
    internal const int CapacityOffset = 8;
    internal const int CountOffset = 12;
    internal const int GenerationOffset = 16;
    internal const int HeaderSize = 24;
    internal const int SenderIdBytes = 64;
    internal const int LabelPostfixBytes = 32;
    internal const int RecordSize = 116;

    internal static void ValidateNameAndCapacity(string name, int capacity)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A named shared-memory mapping is required.", nameof(name));
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");
    }

    internal static long GetMapSize(int capacity) => checked(HeaderSize + (long)capacity * RecordSize);

    internal static string GetMutexName(string mappingName)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(mappingName));
        return $"Local\\DataGatheringChart-{Convert.ToHexString(hash)}";
    }

    internal static bool TryAcquire(Mutex mutex, int timeoutMs)
    {
        try
        {
            return mutex.WaitOne(timeoutMs);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    internal static void Acquire(Mutex mutex) => TryAcquire(mutex, 2000);

    internal static int ValidateHeader(MemoryMappedViewAccessor view, int? expectedCapacity)
    {
        if (view.ReadUInt32(MagicOffset) != Magic || view.ReadInt32(VersionOffset) != Version)
            throw new InvalidDataException("The shared-memory mapping is not a supported chart data mapping.");

        int capacity = view.ReadInt32(CapacityOffset);
        if (capacity <= 0 || (expectedCapacity.HasValue && capacity != expectedCapacity.Value))
            throw new InvalidDataException("The shared chart mapping capacity does not match the requested capacity.");
        return capacity;
    }
}

