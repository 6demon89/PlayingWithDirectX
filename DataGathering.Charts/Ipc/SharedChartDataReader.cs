// SharedChartDataReader.cs: Consumer-side Inter-Process Communication (IPC) reader that attaches to an existing
// named Windows shared-memory region (`MemoryMappedFile`) and polls for new `ChartItem` snapshots.
// Think of it like a receiving clerk checking the generation stamp on a shared RAM bulletin board: if the stamp
// hasn't changed or the lock is briefly busy, the clerk walks away immediately so the UI thread never freezes.
// Fits in DataGathering.Charts.Ipc alongside `SharedChartDataWriter` and `SharedChartMemoryLayout`, allowing chart
// controls to ingest live snapshots published by external processes.
// C# keywords used: `public`, `sealed`, `class`, `IDisposable`, `private` constructor + `static Open` factory method,
// `out` parameter, `ReadOnlySpan<byte>`, and `Interlocked` atomic disposal guard.

using DataGathering.Charts.Models;
using System.Buffers.Binary;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace DataGathering.Charts.Ipc;

/// <summary>
/// Consumer-side IPC reader that attaches to an existing named <see cref="MemoryMappedFile"/>
/// and polls for updated snapshots of <see cref="ChartItem"/> points without blocking the UI thread.
/// </summary>
/// <remarks>
/// Created via the <see cref="Open"/> factory method. Implements <see cref="IDisposable"/> to release OS
/// memory-mapping and mutex handles cleanly.
/// </remarks>
public sealed class SharedChartDataReader : IDisposable
{
    /// <summary>Read-only OS handle to the existing shared-memory mapping.</summary>
    private readonly MemoryMappedFile _mapping;

    /// <summary>Read-only accessor over the mapped memory region.</summary>
    private readonly MemoryMappedViewAccessor _view;

    /// <summary>Cross-process mutex matching the writer's lock.</summary>
    private readonly Mutex _mutex;

    /// <summary>Maximum number of points advertised in the shared header.</summary>
    private readonly int _capacity;

    /// <summary>Tracks the last generation number read so unchanged snapshots can be skipped immediately.</summary>
    private long _lastGeneration = -1;

    /// <summary>Atomic disposal guard (<c>0</c> = active, <c>1</c> = disposed).</summary>
    private int _disposed;

    /// <summary>
    /// Private constructor invoked by <see cref="Open"/>; opens the shared-memory mapping,
    /// binds the mutex, and validates the binary header.
    /// </summary>
    /// <param name="name">Name of the existing shared-memory mapping created by a writer.</param>
    private SharedChartDataReader(string name)
    {
        // Open the existing memory-mapped file in read-only mode.
        _mapping = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
        _view = _mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        _mutex = new Mutex(false, SharedChartMemoryLayout.GetMutexName(name));

        try
        {
            // Acquire the mutex briefly to validate the header and read the mapping's capacity.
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
            // Dispose handles if opening or validation fails.
            _view.Dispose();
            _mapping.Dispose();
            _mutex.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Opens an existing shared-memory chart mapping for reading.
    /// </summary>
    /// <param name="name">Exact OS name used by the <see cref="SharedChartDataWriter"/>.</param>
    /// <returns>A connected <see cref="SharedChartDataReader"/> ready to poll snapshots.</returns>
    public static SharedChartDataReader Open(string name)
    {
        // Validate that the name is not blank before attempting to open the OS mapping.
        SharedChartMemoryLayout.ValidateNameAndCapacity(name, 1);
        return new SharedChartDataReader(name);
    }

    /// <summary>
    /// Attempts to read a new snapshot of points if the mutex can be acquired within <paramref name="mutexTimeoutMs"/>
    /// and the writer has published a newer generation than the last read.
    /// </summary>
    /// <param name="items">Receives the decoded <see cref="ChartItem"/> array, or an empty array when nothing changed or the lock timed out.</param>
    /// <param name="mutexTimeoutMs">Maximum milliseconds to wait for the mutex (kept short, e.g. 5 ms, to avoid stalling UI rendering).</param>
    /// <returns><c>true</c> if a new snapshot was read; <c>false</c> if the lock was busy or the generation has not changed.</returns>
    public bool TryReadSnapshot(out ChartItem[] items, int mutexTimeoutMs = 5)
    {
        // Reject calls after Dispose().
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        // Non-blocking / short-timeout lock attempt so the UI render loop never stalls waiting on a writer.
        if (!SharedChartMemoryLayout.TryAcquire(_mutex, mutexTimeoutMs))
        {
            items = Array.Empty<ChartItem>();
            return false;
        }
        try
        {
            // Re-verify header integrity and check whether the generation counter advanced.
            SharedChartMemoryLayout.ValidateHeader(_view, _capacity);
            long generation = _view.ReadInt64(SharedChartMemoryLayout.GenerationOffset);
            if (generation == _lastGeneration)
            {
                // Data has not changed since the previous read; skip copying/decoding.
                items = Array.Empty<ChartItem>();
                return false;
            }

            // Read and sanity-check the active record count against capacity.
            int count = _view.ReadInt32(SharedChartMemoryLayout.CountOffset);
            if (count < 0 || count > _capacity)
                throw new InvalidDataException("The shared chart mapping contains an invalid point count.");

            // Copy all raw record bytes out of shared memory in one bulk read.
            byte[] records = new byte[checked(count * SharedChartMemoryLayout.RecordSize)];
            if (records.Length > 0)
                _view.ReadArray(SharedChartMemoryLayout.HeaderSize, records, 0, records.Length);

            // Decode each 116-byte fixed record back into a ChartItem struct.
            items = new ChartItem[count];
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> record = records.AsSpan(i * SharedChartMemoryLayout.RecordSize, SharedChartMemoryLayout.RecordSize);
                int senderLength = BinaryPrimitives.ReadInt32LittleEndian(record[12..]);
                int postfixLength = BinaryPrimitives.ReadInt32LittleEndian(record[80..]);
                // Guard against corrupted or out-of-bounds UTF-8 string lengths.
                if (senderLength < 0 || senderLength > SharedChartMemoryLayout.SenderIdBytes ||
                    postfixLength < 0 || postfixLength > SharedChartMemoryLayout.LabelPostfixBytes)
                    throw new InvalidDataException("The shared chart mapping contains an invalid string length.");

                // Reconstruct double X, float Y, and UTF-8 strings from their exact byte offsets.
                double x = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(record));
                float y = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(record[8..]));
                string senderId = Encoding.UTF8.GetString(record.Slice(16, senderLength));
                string postfix = Encoding.UTF8.GetString(record.Slice(84, postfixLength));
                items[i] = new ChartItem(x, y, senderId, postfix);
            }

            // Record the generation we just consumed so the next poll knows whether data is stale.
            _lastGeneration = generation;
            return true;
        }
        finally
        {
            // Release the OS mutex for other processes.
            _mutex.ReleaseMutex();
        }
    }

    /// <summary>
    /// Thread-safely disposes the OS mutex, memory-mapped view, and mapping handle.
    /// </summary>
    public void Dispose()
    {
        // Ensure Dispose() runs cleanup at most once even if called concurrently.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _mutex.Dispose();
        _view.Dispose();
        _mapping.Dispose();
    }
}
