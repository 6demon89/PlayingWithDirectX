// ============================================================================
// File: LocalBleObserverHostedService.cs
// Role in DataGathering.CoreService:
//   Uses Windows' built-in Bluetooth Low Energy (BLE) radio API to listen for
//   nearby BLE manufacturer advertisements (by default EnOcean CompanyId 0x03DA),
//   saves each received packet safely into the shared SQLite database, and pushes
//   it immediately to connected Named Pipe UI clients.
// ============================================================================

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
/// Inherits from <see cref="BackgroundService"/> so the .NET host starts and stops it automatically.
/// </summary>
public sealed class LocalBleObserverHostedService : BackgroundService
{
    private readonly CoreServiceOptions _options;
    private readonly ILogger<LocalBleObserverHostedService> _logger;
    // Factory delegate that creates a new SQLite DataStorage instance on demand.
    private readonly Func<DataStorage> _storageFactory;
    // SemaphoreSlim(1, 1) acts like an async-friendly mutex/lock so only one BLE write touches SQLite at a time.
    private readonly SemaphoreSlim _dbLock = new(1, 1);
    private BluetoothLEAdvertisementWatcher? _watcher;

    /// <summary>
    /// Raised whenever one or more local BLE advertisements have been persisted,
    /// allowing <see cref="PipeGatewayService"/> to forward them live to subscribed WPF clients.
    /// </summary>
    public event Action<IReadOnlyList<BleAdvertisementDto>>? AdvertisementsReceived;

    /// <summary>
    /// Gets whether the Windows BLE watcher is currently actively scanning for advertisements.
    /// <see langword="private set"/> means external callers can read this flag, but only this class can change it.
    /// </summary>
    public bool IsWatching { get; private set; }

    /// <summary>
    /// Initializes a new instance of <see cref="LocalBleObserverHostedService"/>.
    /// </summary>
    /// <param name="options">Service configuration injected via <see cref="IOptions{TOptions}"/>.</param>
    /// <param name="logger">Structured logger for Bluetooth startup, warnings, and errors.</param>
    /// <param name="storageFactory">Optional custom factory for <see cref="DataStorage"/> (primarily for unit tests).</param>
    public LocalBleObserverHostedService(
        IOptions<CoreServiceOptions> options,
        ILogger<LocalBleObserverHostedService> logger,
        Func<DataStorage>? storageFactory = null)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _storageFactory = storageFactory ?? (() => new DataStorage(_options.DatabasePath));
    }

    /// <summary>
    /// Background entry point invoked by <see cref="BackgroundService"/>.
    /// Configures and starts the Windows BLE advertisement watcher, then waits until shutdown.
    /// </summary>
    /// <param name="stoppingToken">Cancellation signal triggered when the host shuts down.</param>
    /// <returns>A <see cref="Task"/> representing the lifetime of the BLE observer.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Guard clause: skip starting Bluetooth scanning if disabled in settings.
        if (!_options.EnableLocalBleObserver)
        {
            _logger.LogInformation("Local Windows BLE advertisement observer is disabled by configuration.");
            return;
        }

        try
        {
            // Configure the Windows WinRT BLE watcher to use Active scanning (requests scan responses too).
            var watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active
            };
            // Filter advertisements in the OS Bluetooth stack so we only receive packets matching the configured CompanyId.
            watcher.AdvertisementFilter.Advertisement.ManufacturerData.Add(
                new BluetoothLEManufacturerData { CompanyId = _options.LocalBleCompanyId });

            // Hook event handlers before starting so no initial packets are missed.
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
                // Park this background task indefinitely without consuming CPU until stoppingToken is cancelled.
                await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Expected cancellation when the service stops.
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected cancellation if stopped during startup.
        }
        catch (Exception ex)
        {
            // Do not crash the entire CoreService if the host PC has no Bluetooth adapter or radio is off.
            _logger.LogWarning(
                ex,
                "Local Windows BLE observer could not start (Bluetooth radio may be unavailable); Android HTTP BLE sync remains active.");
        }
        finally
        {
            // Ensure the WinRT watcher is always stopped and unsubscribed on exit.
            StopWatcher();
        }
    }

    /// <summary>
    /// Persists a locally captured BLE advertisement into SQLite and immediately pushes it to live pipe subscribers.
    /// </summary>
    /// <param name="deviceAddress">Formatted Bluetooth MAC address (for example, <c>"AA:BB:CC:DD:EE:FF"</c>).</param>
    /// <param name="rssi">Received signal strength indicator in dBm.</param>
    /// <param name="payload">Raw manufacturer advertisement payload bytes.</param>
    /// <param name="receivedAt">Optional timestamp of capture; defaults to <see cref="DateTime.Now"/> if omitted.</param>
    /// <param name="cancellationToken">Token to cancel waiting for the database lock or saving changes.</param>
    /// <returns>The created <see cref="BleAdvertisementDto"/>, or <see langword="null"/> if <paramref name="payload"/> was empty.</returns>
    public async Task<BleAdvertisementDto?> IngestLocalAdvertisementAsync(
        string deviceAddress,
        int rssi,
        byte[] payload,
        DateTime? receivedAt = null,
        CancellationToken cancellationToken = default)
    {
        // Guard clause: ignore empty or null advertisement payloads.
        if (payload is null || payload.Length == 0)
            return null;

        // Normalize timestamps to local time to match existing BLE storage conventions.
        DateTime timestamp = receivedAt ?? DateTime.Now;
        if (timestamp.Kind == DateTimeKind.Utc)
            timestamp = timestamp.ToLocalTime();

        // Convert raw bytes to an uppercase hexadecimal string for storage and UI display.
        string hex = Convert.ToHexString(payload);
        var entity = new BleAdvertisement
        {
            RecievedAt = timestamp,
            DeviceAddress = deviceAddress ?? string.Empty,
            Rssi = rssi,
            AdvertisementData = payload,
            ManufacturerDataHex = hex
        };

        // Acquire the async semaphore so concurrent BLE callbacks do not collide on SQLite writes.
        await _dbLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Retry up to 4 times in case SQLite reports a transient "database is locked" error.
            const int maxRetries = 4;
            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                try
                {
                    // "using var" guarantees the DataStorage DbContext is disposed right when this block ends.
                    using var storage = _storageFactory();
                    await storage.BLEDataSet.AddAsync(entity, cancellationToken).ConfigureAwait(false);
                    await storage.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Re-throw cancellation immediately instead of retrying.
                    throw;
                }
                catch when (attempt < maxRetries)
                {
                    // Wait progressively longer (100ms, 200ms, 300ms) before the next retry.
                    await Task.Delay(attempt * 100, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            // Always release the semaphore even if an exception occurred, otherwise future writes would deadlock.
            _dbLock.Release();
        }

        // Build the Data Transfer Object (DTO) sent over Named Pipes to the WPF UI.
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

        // Notify listeners with a 1-element array containing the new advertisement.
        AdvertisementsReceived?.Invoke(new[] { dto });
        return dto;
    }

    /// <summary>
    /// Event callback fired by Windows whenever a matching BLE advertisement packet arrives.
    /// Offloads database work to the thread pool via <c>Task.Run</c> so the Bluetooth radio callback returns immediately.
    /// </summary>
    /// <param name="sender">The <see cref="BluetoothLEAdvertisementWatcher"/> that raised the event.</param>
    /// <param name="args">Event payload containing Bluetooth address, RSSI, timestamp, and manufacturer data.</param>
    private void OnWatcherReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        // Guard clause: ignore advertisements without manufacturer data sections.
        if (args.Advertisement.ManufacturerData.Count == 0)
            return;

        // Extract the WinRT IBuffer bytes into a standard .NET byte[] array, plus MAC address, RSSI, and timestamp.
        byte[] payload = args.Advertisement.ManufacturerData[0].Data.ToArray();
        string address = FormatBluetoothAddress(args.BluetoothAddress);
        int rssi = args.RawSignalStrengthInDBm;
        DateTime timestamp = args.Timestamp.LocalDateTime;

        // "_ = Task.Run(...)" intentionally fires-and-forgets async persistence on a background thread pool task,
        // with a try/catch inside so no unhandled exception escapes.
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

    /// <summary>
    /// Event callback fired by Windows when the BLE watcher stops (either normally or due to a radio error).
    /// </summary>
    /// <param name="sender">The <see cref="BluetoothLEAdvertisementWatcher"/> that stopped.</param>
    /// <param name="args">Event arguments indicating whether stopping succeeded or failed.</param>
    private void OnWatcherStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        IsWatching = false;
        if (args.Error != Windows.Devices.Bluetooth.BluetoothError.Success)
        {
            _logger.LogWarning("Local BLE advertisement watcher stopped with status {Error}.", args.Error);
        }
    }

    /// <summary>
    /// Formats a 48-bit Bluetooth MAC address stored inside a <see langword="ulong"/> into colon-separated hex
    /// (for example, <c>"01:23:45:67:89:AB"</c>).
    /// </summary>
    /// <param name="address">64-bit unsigned integer holding the 6-byte Bluetooth MAC address.</param>
    /// <returns>Colon-separated 12-character uppercase hex MAC address string.</returns>
    private static string FormatBluetoothAddress(ulong address)
    {
        // Format as 12 uppercase hex digits (zero-padded on the left), then slice every 2 characters with range syntax "..".
        string raw = address.ToString("X12");
        return $"{raw[..2]}:{raw[2..4]}:{raw[4..6]}:{raw[6..8]}:{raw[8..10]}:{raw[10..12]}";
    }

    /// <summary>
    /// Atomically clears the active watcher reference and unsubscribes its event handlers.
    /// </summary>
    private void StopWatcher()
    {
        IsWatching = false;
        // Interlocked.Exchange atomically swaps _watcher to null and returns the previous reference,
        // preventing two threads from stopping/unsubscribing the same watcher twice.
        var watcher = Interlocked.Exchange(ref _watcher, null);
        if (watcher is null)
            return;

        // Ignore errors during shutdown stop (e.g., if Bluetooth radio was already unplugged).
        try { watcher.Stop(); } catch { }
        watcher.Received -= OnWatcherReceived;
        watcher.Stopped -= OnWatcherStopped;
    }

    /// <summary>
    /// Stops the BLE watcher, disposes the database semaphore, and calls the base <see cref="BackgroundService.Dispose"/>.
    /// </summary>
    public override void Dispose()
    {
        StopWatcher();
        _dbLock.Dispose();
        base.Dispose();
    }
}

