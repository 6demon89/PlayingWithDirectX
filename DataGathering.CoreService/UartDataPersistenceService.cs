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
/// </summary>
public sealed class UartDataPersistenceService : IAsyncDisposable
{
    private readonly record struct PendingUartWrite(string SerialNumber, byte[] RawData, DateTime ReceivedAtUtc);

    private readonly ILogger<UartDataPersistenceService> _logger;
    private readonly CoreServiceOptions _options;
    private readonly Func<DataStorage> _storageFactory;
    private readonly Channel<PendingUartWrite> _channel;
    private readonly ConcurrentDictionary<string, int> _deviceIdCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _dbLock = new(1, 1);

    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private long _pendingCount;
    private long _totalPersistedCount;
    private bool _disposed;

    public long PendingWrites => _channel.Reader.CanCount
        ? _channel.Reader.Count
        : Math.Max(0, Interlocked.Read(ref _pendingCount));
    public long TotalPersistedRecords => Interlocked.Read(ref _totalPersistedCount);

    public UartDataPersistenceService(
        IOptions<CoreServiceOptions> options,
        ILogger<UartDataPersistenceService> logger,
        Func<DataStorage>? storageFactory = null)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _storageFactory = storageFactory ?? (() => new DataStorage(_options.DatabasePath));

        int capacity = Math.Max(100, _options.StorageChannelCapacity);
        _channel = Channel.CreateBounded<PendingUartWrite>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_workerTask is not null) return;

        _cts = new CancellationTokenSource();
        _workerTask = Task.Run(() => ProcessQueueAsync(_cts.Token));
    }

    public async Task<int> EnsureDeviceRegisteredAsync(EnOceanDongleDevice device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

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
    public bool EnqueueUartData(string serialNumber, byte[] rawData, DateTime? timestampUtc = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(serialNumber) || rawData is null || rawData.Length == 0)
            return false;

        var copy = new byte[rawData.Length];
        Buffer.BlockCopy(rawData, 0, copy, 0, rawData.Length);

        if (_channel.Writer.TryWrite(new PendingUartWrite(serialNumber, copy, timestampUtc ?? DateTime.UtcNow)))
        {
            Interlocked.Increment(ref _pendingCount);
            return true;
        }

        return false;
    }

    public async Task<IReadOnlyList<StoredUartRecordDto>> QueryUartDataAsync(
        StoredUartQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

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

    public async Task FlushAndStopAsync(CancellationToken cancellationToken = default)
    {
        _channel.Writer.TryComplete();

        if (_workerTask is not null)
        {
            try
            {
                await _workerTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _cts?.Cancel();
            }
            _workerTask = null;
        }

        _cts?.Dispose();
        _cts = null;
    }

    private async Task ProcessQueueAsync(CancellationToken cancellationToken)
    {
        int maxBatchSize = Math.Max(1, _options.StorageBatchSize);
        TimeSpan flushInterval = TimeSpan.FromMilliseconds(Math.Max(10, _options.StorageFlushIntervalMs));
        var batch = new List<PendingUartWrite>(maxBatchSize);

        try
        {
            while (await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                batch.Clear();
                DateTime deadline = DateTime.UtcNow + flushInterval;

                while (batch.Count < maxBatchSize)
                {
                    if (_channel.Reader.TryRead(out var item))
                    {
                        batch.Add(item);
                        Interlocked.Decrement(ref _pendingCount);
                        continue;
                    }

                    TimeSpan remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero || batch.Count == 0)
                        break;

                    using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    delayCts.CancelAfter(remaining);
                    try
                    {
                        if (!await _channel.Reader.WaitToReadAsync(delayCts.Token).ConfigureAwait(false))
                            break;
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                }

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

    private async Task PersistBatchAsync(List<PendingUartWrite> batch, CancellationToken cancellationToken)
    {
        const int maxRetries = 4;
        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    using var storage = _storageFactory();
                    var prepared = new List<(int DeviceId, byte[] RawData, DateTime ReceivedAt)>(batch.Count);

                    foreach (var item in batch)
                    {
                        if (!_deviceIdCache.TryGetValue(item.SerialNumber, out int deviceId))
                        {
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
                return;
            }
            catch (Exception ex) when (attempt < maxRetries)
            {
                int delayMs = attempt * 150;
                _logger.LogWarning(ex, "Transient SQLite error persisting {Count} UART records (attempt {Attempt}/{Max}); retrying in {Delay}ms.", batch.Count, attempt, maxRetries, delayMs);
                try { await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to persist batch of {Count} UART records to SQLite after {Max} attempts.", batch.Count, maxRetries);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await FlushAndStopAsync().ConfigureAwait(false);
        _dbLock.Dispose();
    }
}

