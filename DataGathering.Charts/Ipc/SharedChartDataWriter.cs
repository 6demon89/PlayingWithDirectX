// SharedChartDataWriter.cs: Producer-side Inter-Process Communication (IPC) writer that publishes `ChartItem`
// snapshots into a named Windows shared-memory region (`MemoryMappedFile`) protected by a system `Mutex`.
// Think of it like a loading dock putting neatly packed 116-byte crates onto a shared RAM conveyor belt and
// stamping a new generation number on top so another running program can pick them up without network or disk I/O.
// Fits in DataGathering.Charts.Ipc alongside `SharedChartDataReader` and `SharedChartMemoryLayout` to enable
// zero-socket, high-throughput streaming from an external telemetry collector process into a WPF chart viewer.
// C# keywords used: `public`, `sealed` (non-inheritable `class`), `IDisposable` (releases OS handles cleanly),
// `private readonly`, `Span<byte>` (zero-allocation memory slice), `checked` (overflow-safe math), and `try`/`finally`.

using DataGathering.Charts.Models;
using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace DataGathering.Charts.Ipc;

/// <summary>
/// Producer-side IPC writer that creates or opens a named Windows shared-memory region
/// (<see cref="MemoryMappedFile"/>) and writes snapshots of <see cref="ChartItem"/> points
/// synchronized by a cross-process <see cref="Mutex"/>.
/// </summary>
/// <remarks>
/// Implements <see cref="IDisposable"/> so OS memory handles and mutexes are released cleanly when done.
/// Uses the binary protocol defined in <see cref="SharedChartMemoryLayout"/>.
/// </remarks>
public sealed class SharedChartDataWriter : IDisposable
{
    /// <summary>OS handle to the named shared-memory mapping.</summary>
    private readonly MemoryMappedFile _mapping;

    /// <summary>Direct byte-level read/write window into the shared-memory block.</summary>
    private readonly MemoryMappedViewAccessor _view;

    /// <summary>Cross-process mutual-exclusion lock ensuring writer and reader never access bytes simultaneously.</summary>
    private readonly Mutex _mutex;

    /// <summary>Maximum number of <see cref="ChartItem"/> records this shared-memory buffer can hold.</summary>
    private readonly int _capacity;

    /// <summary>Monotonically increasing snapshot counter so readers know when new data has been written.</summary>
    private long _generation;

    /// <summary>Atomic flag (<c>0</c> = active, <c>1</c> = disposed) preventing double-disposal.</summary>
    private int _disposed;

    /// <summary>
    /// Creates or opens a named shared-memory chart buffer with space for <paramref name="capacity"/> points,
    /// initializing the 24-byte binary header if this process is the first to open it.
    /// </summary>
    /// <param name="name">Unique OS-wide name of the memory-mapped file.</param>
    /// <param name="capacity">Maximum number of points the shared buffer can store (default 500,000).</param>
    public SharedChartDataWriter(string name, int capacity = 500_000)
    {
        // Validate that name is non-empty and capacity is positive before allocating OS objects.
        SharedChartMemoryLayout.ValidateNameAndCapacity(name, capacity);
        _capacity = capacity;
        // Calculate total byte size: 24-byte header + (capacity * 116 bytes per point).
        long mapSize = SharedChartMemoryLayout.GetMapSize(capacity);
        // Create a new OS pagefile-backed shared memory region, or attach to an existing one with the same name.
        _mapping = MemoryMappedFile.CreateOrOpen(name, mapSize, MemoryMappedFileAccess.ReadWrite);
        // Map the full byte range into this process's address space for read/write access.
        _view = _mapping.CreateViewAccessor(0, mapSize, MemoryMappedFileAccess.ReadWrite);
        // Create/open a matching named Mutex derived from a SHA-256 hash of the mapping name.
        _mutex = new Mutex(false, SharedChartMemoryLayout.GetMutexName(name));

        try
        {
            // Lock the shared memory while inspecting or initializing the header.
            SharedChartMemoryLayout.Acquire(_mutex);
            try
            {
                // Magic == 0 means the mapping was freshly zero-initialized by the OS and needs its header written.
                uint magic = _view.ReadUInt32(SharedChartMemoryLayout.MagicOffset);
                if (magic == 0)
                {
                    _view.Write(SharedChartMemoryLayout.VersionOffset, SharedChartMemoryLayout.Version);
                    _view.Write(SharedChartMemoryLayout.CapacityOffset, capacity);
                    _view.Write(SharedChartMemoryLayout.CountOffset, 0);
                    _view.Write(SharedChartMemoryLayout.GenerationOffset, 0L);
                    // Write the Magic signature last so readers never observe a half-written header.
                    _view.Write(SharedChartMemoryLayout.MagicOffset, SharedChartMemoryLayout.Magic);
                    _view.Flush();
                }
                else
                {
                    // Mapping already existed: verify its magic, format version, and capacity match expectations.
                    SharedChartMemoryLayout.ValidateHeader(_view, capacity);
                }
                // Resume from whatever generation number is already in shared memory.
                _generation = _view.ReadInt64(SharedChartMemoryLayout.GenerationOffset);
            }
            finally
            {
                // Always release the OS mutex even if header validation throws.
                _mutex.ReleaseMutex();
            }
        }
        catch
        {
            // Clean up all OS handles if initialization fails so nothing leaks.
            _view.Dispose();
            _mapping.Dispose();
            _mutex.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Serializes a full snapshot of <see cref="ChartItem"/> records into shared memory and increments
    /// the generation counter so any connected <see cref="SharedChartDataReader"/> sees the update.
    /// </summary>
    /// <param name="items">The points to publish (must not exceed the writer's configured capacity).</param>
    public void Write(IEnumerable<ChartItem> items)
    {
        // Guard clauses: reject calls after Dispose() or with null input.
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(items);

        // Materialize at most capacity + 1 items so we can detect overflow without enumerating an infinite sequence.
        var snapshot = items.Take(_capacity + 1).ToArray();
        if (snapshot.Length > _capacity)
            throw new ArgumentException($"The shared chart mapping can hold at most {_capacity} points.", nameof(items));

        // Pack all records into one contiguous byte[] outside the mutex lock so the lock is held only for the raw memcpy.
        // Checked arithmetic ensures integer multiplication overflow throws instead of silently wrapping.
        byte[] records = new byte[checked(snapshot.Length * SharedChartMemoryLayout.RecordSize)];
        for (int i = 0; i < snapshot.Length; i++)
        {
            var item = snapshot[i];
            // Span<byte> slices the 116-byte slot for item i with zero extra allocations.
            Span<byte> record = records.AsSpan(i * SharedChartMemoryLayout.RecordSize, SharedChartMemoryLayout.RecordSize);
            // Bytes [0..7]: 64-bit IEEE double XValue stored as little-endian 64-bit integer bits.
            BinaryPrimitives.WriteInt64LittleEndian(record, BitConverter.DoubleToInt64Bits(item.XValue));
            // Bytes [8..11]: 32-bit IEEE float YValue stored as little-endian 32-bit integer bits.
            BinaryPrimitives.WriteInt32LittleEndian(record[8..], BitConverter.SingleToInt32Bits(item.YValue));

            // Bytes [12..15]: UTF-8 byte length of SenderID; Bytes [16..79]: up to 64 UTF-8 bytes of SenderID.
            string senderId = item.SenderID ?? string.Empty;
            int senderLength = Encoding.UTF8.GetByteCount(senderId);
            if (senderLength > SharedChartMemoryLayout.SenderIdBytes)
                throw new ArgumentException($"Sender IDs must encode to at most {SharedChartMemoryLayout.SenderIdBytes} UTF-8 bytes.", nameof(items));
            BinaryPrimitives.WriteInt32LittleEndian(record[12..], senderLength);
            Encoding.UTF8.GetBytes(senderId.AsSpan(), record.Slice(16, SharedChartMemoryLayout.SenderIdBytes));

            // Bytes [80..83]: UTF-8 byte length of LabelXPostfix; Bytes [84..115]: up to 32 UTF-8 bytes of LabelXPostfix.
            string postfix = item.LabelXPostfix ?? string.Empty;
            int postfixLength = Encoding.UTF8.GetByteCount(postfix);
            if (postfixLength > SharedChartMemoryLayout.LabelPostfixBytes)
                throw new ArgumentException($"Label postfixes must encode to at most {SharedChartMemoryLayout.LabelPostfixBytes} UTF-8 bytes.", nameof(items));
            BinaryPrimitives.WriteInt32LittleEndian(record[80..], postfixLength);
            Encoding.UTF8.GetBytes(postfix.AsSpan(), record.Slice(84, SharedChartMemoryLayout.LabelPostfixBytes));
        }

        // Acquire the cross-process mutex (waiting up to 2 seconds) before mutating shared memory.
        if (!SharedChartMemoryLayout.TryAcquire(_mutex, timeoutMs: 2000))
            throw new TimeoutException("Timed out acquiring shared chart memory mutex for write.");
        try
        {
            // Copy the packed binary records directly after the 24-byte header, then update Count and Generation.
            if (records.Length > 0)
                _view.WriteArray(SharedChartMemoryLayout.HeaderSize, records, 0, records.Length);
            _view.Write(SharedChartMemoryLayout.CountOffset, snapshot.Length);
            _view.Write(SharedChartMemoryLayout.GenerationOffset, ++_generation);
            _view.Flush();
        }
        finally
        {
            // Always release the mutex so readers are never deadlocked.
            _mutex.ReleaseMutex();
        }
    }

    /// <summary>
    /// Thread-safely releases the OS mutex, memory-mapped view, and mapping handle exactly once.
    /// </summary>
    public void Dispose()
    {
        // Interlocked.Exchange atomically swaps _disposed to 1 and returns the previous value (0 on first call).
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _mutex.Dispose();
        _view.Dispose();
        _mapping.Dispose();
    }
}
