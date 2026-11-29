// ============================================================================
// File: UartDataPersistenceService.cs
// Role in DataGathering.CoreService:
//   Provides a fast, non-blocking, batched SQLite writer for raw UART bytes
//   arriving from one or more FTDI USB dongles, plus query helpers for stored
//   UART and BLE history.
//   Instead of opening SQLite on every packet (which would stall serial reads),
//   incoming packets are placed in a thread-safe bounded Channel (an in-memory
//   producer/consumer queue), and a single background task flushes them in
//   batches (e.g., 100 items or every 200 ms) with retry handling.
// ============================================================================

using System.Collections.Concurrent;
using System.Threading.Channels;
using DataGathering.DataContext;
using DataGathering.Pipes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UARTLib;

namespace DataGathering.CoreService;

/// <summary>
/// High-throughput, non-blocking batched SQLite persistence layer for multi-dongle UART traffic.
/// Implements <see cref="IAsyncDisposable"/> so shutdown can asynchronously flush remaining buffered
/// writes before closing resources.
/// </summary>
public sealed class UartDataPersistenceService : IAsyncDisposable
{
    // A "private readonly record struct" is a tiny, immutable value-type container stored directly on the stack/array
    // without extra heap object allocations for every queued UART packet.
    private readonly record struct PendingUartWrite(string SerialNumber, byte[] RawData, DateTime ReceivedAtUtc);

    private readonly ILogger<UartDataPersistenceService> _logger;
    private readonly CoreServiceOptions _options;
    // Factory delegate that creates a new DataStorage (EF Core SQLite context) whenever we access the database.
    private readonly Func<DataStorage> _storageFactory;
    // Channel<T> is .NET's modern lock-free async queue: multiple FTDI RX threads write to it, one worker reads from it.
    private readonly Channel<PendingUartWrite> _channel;
    // Thread-safe dictionary caching FTDI serial number -> database primary key ID so we avoid repeated DB lookups.
    private readonly ConcurrentDictionary<string, int> _deviceIdCache = new(StringComparer.OrdinalIgnoreCase);
    // SemaphoreSlim(1, 1) serializes all SQLite access in this class (1 writer/reader at a time) without blocking threads.
    private readonly SemaphoreSlim _dbLock = new(1, 1);

    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private long _pendingCount;
    private long _totalPersistedCount;
    private bool _disposed;

    /// <summary>
    /// Gets the approximate number of UART payloads currently waiting in memory to be written to SQLite.
    /// Uses the channel's built-in <c>Count</c> if supported, otherwise falls back to an atomic <see cref="Interlocked.Read"/> counter.
    /// </summary>
    public long PendingWrites => _channel.Reader.CanCount
        ? _channel.Reader.Count
        : Math.Max(0, Interlocked.Read(ref _pendingCount));

    /// <summary>
    /// Gets the total number of UART records successfully inserted into SQLite since service startup.
    /// <see cref="Interlocked.Read"/> reads the 64-bit <see langword="long"/> safely across threads.
    /// </summary>
    public long TotalPersistedRecords => Interlocked.Read(ref _totalPersistedCount);

    /// <summary>
    /// Initializes a new instance of <see cref="UartDataPersistenceService"/> and creates its bounded write queue.
    /// </summary>
    /// <param name="options">Service configuration specifying batch size, flush interval, queue capacity, and DB path.</param>
    /// <param name="logger">Logger for transient SQLite retries and fatal worker errors.</param>
    /// <param name="storageFactory">Optional custom factory for <see cref="DataStorage"/> (used in unit tests).</param>
    public UartDataPersistenceService(
        IOptions<CoreServiceOptions> options,
        ILogger<UartDataPersistenceService> logger,
        Func<DataStorage>? storageFactory = null)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _storageFactory = storageFactory ?? (() => new DataStorage(_options.DatabasePath));

        // Ensure queue capacity is at least 100 items, then configure a bounded channel:
        // DropOldest keeps memory capped under extreme traffic; SingleReader lets .NET optimize the single consumer loop.
        int capacity = Math.Max(100, _options.StorageChannelCapacity);
        _channel = Channel.CreateBounded<PendingUartWrite>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
    }

    /// <summary>
    /// Starts the background batch-flushing task if it has not already been started.
    /// </summary>
    public void Start()
    {
        // Guard clause: fail immediately if this service has already been disposed.
        ObjectDisposedException.ThrowIf(_disposed, this);
        // If already running, do nothing.
        if (_workerTask is not null) return;

        // Create a CancellationTokenSource to signal shutdown later and launch ProcessQueueAsync on the thread pool.
        _cts = new CancellationTokenSource();
        _workerTask = Task.Run(() => ProcessQueueAsync(_cts.Token));
    }

    /// <summary>
    /// Inserts or updates an FTDI dongle's metadata row in SQLite and caches its database ID for fast batch writes.
    /// </summary>
    /// <param name="device">Discovered FTDI dongle containing serial number and firmware metadata.</param>
    /// <param name="cancellationToken">Token to cancel the database operation.</param>
    /// <returns>The SQLite primary key ID assigned to this FTDI device.</returns>
    public async Task<int> EnsureDeviceRegisteredAsync(EnOceanDongleDevice device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        // Acquire exclusive SQLite access while registering/updating the device row.
        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var storage = _storageFactory();
            int id = await storage.AddFTDIDevice(
                device.SerialNumber,
                device.AppName,
                device.AppVersion,
                device.Frequency,
                device.EurID,
                cancellationToken).ConfigureAwait(false);

            // Remember serial -> ID in memory so future UART batches do not need to look it up again.
            _deviceIdCache[device.SerialNumber] = id;
            return id;
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>
    /// Enqueues a UART payload for asynchronous batched SQLite persistence without blocking FTDI RX threads.
    /// </summary>
    /// <param name="serialNumber">FTDI dongle serial number that received the bytes.</param>
    /// <param name="rawData">Raw UART byte buffer received from the dongle.</param>
    /// <param name="timestampUtc">Optional UTC receive timestamp; defaults to <see cref="DateTime.UtcNow"/>.</param>
    /// <returns><see langword="true"/> if queued; <see langword="false"/> if disposed or input was empty.</returns>
    public bool EnqueueUartData(string serialNumber, byte[] rawData, DateTime? timestampUtc = null)
    {
        // Guard clause: ignore invalid inputs or writes arriving after disposal.
        if (_disposed || string.IsNullOrWhiteSpace(serialNumber) || rawData is null || rawData.Length == 0)
            return false;

        // Defensive copy: the caller's byte[] buffer may be reused by the UART reader right after this call returns.
        var copy = new byte[rawData.Length];
        Buffer.BlockCopy(rawData, 0, copy, 0, rawData.Length);

        // Non-blocking write into the channel; increments _pendingCount atomically if accepted.
        if (_channel.Writer.TryWrite(new PendingUartWrite(serialNumber, copy, timestampUtc ?? DateTime.UtcNow)))
        {
            Interlocked.Increment(ref _pendingCount);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Queries historical UART records from SQLite for a pipe client request.
    /// </summary>
    /// <param name="query">Filter parameters (optional serial number, UTC time range, and row limit).</param>
    /// <param name="cancellationToken">Token to cancel the database query.</param>
    /// <returns>A read-only list of <see cref="StoredUartRecordDto"/> rows mapped for Named Pipe JSON transport.</returns>
    public async Task<IReadOnlyList<StoredUartRecordDto>> QueryUartDataAsync(
        StoredUartQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Wait for our turn on the SQLite semaphore so reads do not collide with batch writes.
        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var storage = _storageFactory();
            var rows = await storage.QueryUartDataAsync(
                query.SerialNumber,
                query.FromUtc,
                query.ToUtc,
                query.Limit <= 0 ? 500 : query.Limit,
                cancellationToken).ConfigureAwait(false);

            // Convert EF Core database entities into lightweight DTOs with hex-encoded bytes.
            return rows.Select(r => new StoredUartRecordDto
            {
                Id = r.Id,
                SerialNumber = r.FTDIDevice?.SerialNumber ?? string.Empty,
                RawDataHex = r.RawData is null ? string.Empty : Convert.ToHexString(r.RawData),
                ReceivedAtUtc = r.RecievedAt
            }).ToList();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>
    /// Queries historical BLE advertisement records from SQLite for a pipe client request.
    /// </summary>
    /// <param name="query">Filter parameters (optional local time range, incremental <c>AfterIdExclusive</c> cursor, and row limit).</param>
    /// <param name="cancellationToken">Token to cancel the database query.</param>
    /// <returns>A read-only list of <see cref="BleAdvertisementDto"/> rows.</returns>
    public async Task<IReadOnlyList<BleAdvertisementDto>> QueryBleDataAsync(
        StoredBleQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var storage = _storageFactory();
            var rows = await storage.QueryBleDataAsync(
                query.FromLocal,
                query.ToLocal,
                query.AfterIdExclusive,
                query.Limit <= 0 ? 1000 : query.Limit,
                cancellationToken).ConfigureAwait(false);

            // Project each database BleAdvertisement row into a BleAdvertisementDto.
            return rows.Select(b => new BleAdvertisementDto
            {
                Id = b.Id,
                ReceivedAt = b.RecievedAt,
                DeviceAddress = b.DeviceAddress ?? string.Empty,
                Rssi = b.Rssi,
                AdvertisementDataHex = b.AdvertisementData is null ? string.Empty : Convert.ToHexString(b.AdvertisementData),
                ManufacturerDataHex = b.ManufacturerDataHex ?? (b.AdvertisementData is null ? string.Empty : Convert.ToHexString(b.AdvertisementData)),
                Source = "Storage"
            }).ToList();
        }
        finally
        {
            _dbLock.Release();
        }
    }

    /// <summary>
    /// Closes the input queue to new writes and waits for the background worker to flush all remaining items to SQLite.
    /// </summary>
    /// <param name="cancellationToken">Deadline token; if expired, forces cancellation of the background loop.</param>
    /// <returns>A <see cref="Task"/> that completes once flushing and worker shutdown finish.</returns>
    public async Task FlushAndStopAsync(CancellationToken cancellationToken = default)
    {
        // Mark the channel complete so WaitToReadAsync exits naturally once all buffered items are drained.
        _channel.Writer.TryComplete();

        if (_workerTask is not null)
        {
            try
            {
                // Wait for the worker task to finish draining, respecting the caller's shutdown timeout token.
                await _workerTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // If shutdown timed out, cancel _cts so the worker performs an emergency drain and exits.
                _cts?.Cancel();
            }
            _workerTask = null;
        }

        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>
    /// Background consumer loop that groups queued UART writes into batches by size or time deadline
    /// and writes each batch to SQLite.
    /// </summary>
    /// <param name="cancellationToken">Token cancelled only on forced shutdown.</param>
    /// <returns>A <see cref="Task"/> representing the worker's lifetime.</returns>
    private async Task ProcessQueueAsync(CancellationToken cancellationToken)
    {
        // Clamp batch size (>= 1) and flush interval (>= 10ms) to safe minimums.
        int maxBatchSize = Math.Max(1, _options.StorageBatchSize);
        TimeSpan flushInterval = TimeSpan.FromMilliseconds(Math.Max(10, _options.StorageFlushIntervalMs));
        var batch = new List<PendingUartWrite>(maxBatchSize);

        try
        {
            // Outer loop sleeps efficiently until at least one item is available (returns false when channel is completed and empty).
            while (await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                batch.Clear();
                DateTime deadline = DateTime.UtcNow + flushInterval;

                // Inner loop gathers up to maxBatchSize items or waits until flushInterval elapses.
                while (batch.Count < maxBatchSize)
                {
                    if (_channel.Reader.TryRead(out var item))
                    {
                        batch.Add(item);
                        Interlocked.Decrement(ref _pendingCount);
                        continue;
                    }

                    // Queue is temporarily empty: check if the flush timer has expired or nothing was collected yet.
                    TimeSpan remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero || batch.Count == 0)
                        break;

                    // Create a temporary linked token that cancels either when the flush deadline expires OR on shutdown.
                    using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    delayCts.CancelAfter(remaining);
                    try
                    {
                        // Wait briefly for more items to join this batch before flushing.
                        if (!await _channel.Reader.WaitToReadAsync(delayCts.Token).ConfigureAwait(false))
                            break;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // Only delayCts timed out (flushInterval elapsed); flush the partial batch now.
                        break;
                    }
                }

                // Write the collected batch to SQLite if any items were gathered.
                if (batch.Count > 0)
                    await PersistBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Drain any remaining items on graceful shutdown
            batch.Clear();
            while (_channel.Reader.TryRead(out var item))
            {
                batch.Add(item);
                Interlocked.Decrement(ref _pendingCount);
            }
            if (batch.Count > 0)
                await PersistBatchAsync(batch, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error in UART persistence worker.");
        }
    }

    /// <summary>
    /// Writes a batch of UART payloads into SQLite inside a single database transaction/call,
    /// resolving any unseen FTDI serial numbers and retrying transient SQLite lock errors.
    /// </summary>
    /// <param name="batch">List of queued UART writes to insert together.</param>
    /// <param name="cancellationToken">Token used to abort waiting or retries.</param>
    /// <returns>A <see cref="Task"/> representing the batch persistence attempt.</returns>
    private async Task PersistBatchAsync(List<PendingUartWrite> batch, CancellationToken cancellationToken)
    {
        const int maxRetries = 4;
        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                // Ensure only one database operation executes at a time.
                await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    using var storage = _storageFactory();
                    var prepared = new List<(int DeviceId, byte[] RawData, DateTime ReceivedAt)>(batch.Count);

                    // Resolve each item's FTDI serial number to its SQLite DeviceId (using our cache when possible).
                    foreach (var item in batch)
                    {
                        if (!_deviceIdCache.TryGetValue(item.SerialNumber, out int deviceId))
                        {
                            // First time seeing this serial in this session: ensure a device row exists in SQLite.
                            deviceId = await storage.AddFTDIDevice(
                                item.SerialNumber,
                                string.Empty,
                                string.Empty,
                                string.Empty,
                                string.Empty,
                                cancellationToken).ConfigureAwait(false);
                            _deviceIdCache[item.SerialNumber] = deviceId;
                        }

                        prepared.Add((deviceId, item.RawData, item.ReceivedAtUtc));
                    }

                    // Bulk-insert the entire batch in one database call and update the lifetime counter atomically.
                    int inserted = await storage.AddUartDataBatchAsync(prepared, cancellationToken).ConfigureAwait(false);
                    Interlocked.Add(ref _totalPersistedCount, inserted);
                    return;
                }
                finally
                {
                    _dbLock.Release();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Stop immediately if cancellation was requested.
                return;
            }
            catch (Exception ex) when (attempt < maxRetries)
            {
                // Transient SQLite error (e.g., another process briefly locked the file): wait and retry.
                int delayMs = attempt * 150;
                _logger.LogWarning(ex, "Transient SQLite error persisting {Count} UART records (attempt {Attempt}/{Max}); retrying in {Delay}ms.", batch.Count, attempt, maxRetries, delayMs);
                try { await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
            catch (Exception ex)
            {
                // Final attempt failed: log error so data loss is visible in diagnostics without crashing the worker.
                _logger.LogError(ex, "Failed to persist batch of {Count} UART records to SQLite after {Max} attempts.", batch.Count, maxRetries);
            }
        }
    }

    /// <summary>
    /// Asynchronously flushes remaining queued UART data, stops the background worker, and disposes the database lock.
    /// </summary>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous cleanup.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await FlushAndStopAsync().ConfigureAwait(false);
        _dbLock.Dispose();
    }
}

