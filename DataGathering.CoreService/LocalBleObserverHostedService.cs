using System.Runtime.InteropServices.WindowsRuntime;
using DataGathering.DataContext;
using DataGathering.Pipes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Windows.Devices.Bluetooth.Advertisement;

namespace DataGathering.CoreService;

/// <summary>
/// Watches local Windows BLE advertisements (default EnOcean 0x03DA), persists them to SQLite,
/// and emits immediate live DTOs for connected WPF NamedPipe clients.
/// </summary>
public sealed class LocalBleObserverHostedService : BackgroundService
{
    private readonly CoreServiceOptions _options;
    private readonly ILogger<LocalBleObserverHostedService> _logger;
    private readonly Func<DataStorage> _storageFactory;
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private BluetoothLEAdvertisementWatcher? _watcher;

    public event Action<IReadOnlyList<BleAdvertisementDto>>? AdvertisementsReceived;

    public bool IsWatching { get; private set; }

    public LocalBleObserverHostedService(
        IOptions<CoreServiceOptions> options,
        ILogger<LocalBleObserverHostedService> logger,
        Func<DataStorage>? storageFactory = null)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _storageFactory = storageFactory ?? (() => new DataStorage(_options.DatabasePath));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableLocalBleObserver)
        {
            _logger.LogInformation("Local Windows BLE advertisement observer is disabled by configuration.");
            return;
        }

        try
        {
            var watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active
            };
            watcher.AdvertisementFilter.Advertisement.ManufacturerData.Add(
                new BluetoothLEManufacturerData { CompanyId = _options.LocalBleCompanyId });

            watcher.Received += OnWatcherReceived;
            watcher.Stopped += OnWatcherStopped;
            _watcher = watcher;
            watcher.Start();
            IsWatching = true;

            _logger.LogInformation(
                "Local BLE observer started for CompanyId 0x{CompanyId:X4}.",
                _options.LocalBleCompanyId);

            try
            {
                await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Local Windows BLE observer could not start (Bluetooth radio may be unavailable); Android HTTP BLE sync remains active.");
        }
        finally
        {
            StopWatcher();
        }
    }

    /// <summary>
    /// Persists a locally captured BLE advertisement into SQLite and immediately pushes it to live pipe subscribers.
    /// </summary>
    public async Task<BleAdvertisementDto?> IngestLocalAdvertisementAsync(
        string deviceAddress,
        int rssi,
        byte[] payload,
        DateTime? receivedAt = null,
        CancellationToken cancellationToken = default)
    {
        if (payload is null || payload.Length == 0)
            return null;

        DateTime timestamp = receivedAt ?? DateTime.Now;
        if (timestamp.Kind == DateTimeKind.Utc)
            timestamp = timestamp.ToLocalTime();

        string hex = Convert.ToHexString(payload);
        var entity = new BleAdvertisement
        {
            RecievedAt = timestamp,
            DeviceAddress = deviceAddress ?? string.Empty,
            Rssi = rssi,
            AdvertisementData = payload,
            ManufacturerDataHex = hex
        };

        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            const int maxRetries = 4;
            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                try
                {
                    using var storage = _storageFactory();
                    await storage.BLEDataSet.AddAsync(entity, cancellationToken).ConfigureAwait(false);
                    await storage.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch when (attempt < maxRetries)
                {
                    await Task.Delay(attempt * 100, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _dbLock.Release();
        }

        var dto = new BleAdvertisementDto
        {
            Id = entity.Id,
            ReceivedAt = entity.RecievedAt,
            DeviceAddress = entity.DeviceAddress ?? string.Empty,
            Rssi = entity.Rssi,
            AdvertisementDataHex = hex,
            ManufacturerDataHex = hex,
            Source = "LocalBle"
        };

        AdvertisementsReceived?.Invoke(new[] { dto });
        return dto;
    }

    private void OnWatcherReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        if (args.Advertisement.ManufacturerData.Count == 0)
            return;

        byte[] payload = args.Advertisement.ManufacturerData[0].Data.ToArray();
        string address = FormatBluetoothAddress(args.BluetoothAddress);
        int rssi = args.RawSignalStrengthInDBm;
        DateTime timestamp = args.Timestamp.LocalDateTime;

        _ = Task.Run(async () =>
        {
            try
            {
                await IngestLocalAdvertisementAsync(address, rssi, payload, timestamp).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed persisting local BLE advertisement from {Address}.", address);
            }
        });
    }

    private void OnWatcherStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        IsWatching = false;
        if (args.Error != Windows.Devices.Bluetooth.BluetoothError.Success)
        {
            _logger.LogWarning("Local BLE advertisement watcher stopped with status {Error}.", args.Error);
        }
    }

    private static string FormatBluetoothAddress(ulong address)
    {
        string raw = address.ToString("X12");
        return $"{raw[..2]}:{raw[2..4]}:{raw[4..6]}:{raw[6..8]}:{raw[8..10]}:{raw[10..12]}";
    }

    private void StopWatcher()
    {
        IsWatching = false;
        var watcher = Interlocked.Exchange(ref _watcher, null);
        if (watcher is null)
            return;

        try { watcher.Stop(); } catch { }
        watcher.Received -= OnWatcherReceived;
        watcher.Stopped -= OnWatcherStopped;
    }

    public override void Dispose()
    {
        StopWatcher();
        _dbLock.Dispose();
        base.Dispose();
    }
}

