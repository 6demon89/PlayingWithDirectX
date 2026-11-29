// ============================================================================
// File: AndroidSyncHostedService.cs
// Role in DataGathering.CoreService:
//   Runs the embedded HTTP + UDP discovery server inside the CoreService daemon
//   so Android companion apps on the local network can automatically discover
//   this PC and upload captured Bluetooth Low Energy (BLE) advertisements into
//   the shared SQLite database, even when the WPF desktop UI is closed.
//   Inherits from BackgroundService so .NET manages its background Task loop.
// ============================================================================

using DataGathering.DataContext;
using DataGathering.Pipes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DataGathering.CoreService;

/// <summary>
/// Hosts the Android BLE HTTP/UDP synchronization server inside DataGathering.CoreService
/// (migrated from DataGathering.WPF so syncing runs continuously as a Windows Service).
/// Extending <see cref="BackgroundService"/> gives this class a built-in background execution loop
/// via <see cref="ExecuteAsync"/>.
/// </summary>
public sealed class AndroidSyncHostedService : BackgroundService
{
    private readonly CoreServiceOptions _options;
    private readonly ILogger<AndroidSyncHostedService> _logger;
    // Func<DataStorage> is a factory delegate: calling _storageFactory() creates a fresh SQLite DataStorage connection on demand.
    private readonly Func<DataStorage> _storageFactory;
    // Nullable (?) because the HTTP server is lazily created on first start or payload ingestion.
    private HttpSyncServer? _server;
    // "volatile" ensures threads reading _isRunning always see the latest value written by the background loop (never a stale CPU cache).
    private volatile bool _isRunning;
    private string? _startupError;

    /// <summary>
    /// Raised whenever an Android client finishes syncing a batch of telegrams,
    /// passing a snapshot of the current sync status to subscribers (such as <see cref="PipeGatewayService"/>).
    /// </summary>
    public event Action<AndroidSyncStatusDto>? SyncUpdated;

    /// <summary>
    /// Raised immediately after Android BLE advertisements are saved to SQLite,
    /// forwarding live <see cref="BleAdvertisementDto"/> items to connected Named Pipe UI clients.
    /// </summary>
    public event Action<IReadOnlyList<BleAdvertisementDto>>? AdvertisementsReceived;

    /// <summary>
    /// Initializes a new instance of <see cref="AndroidSyncHostedService"/>.
    /// </summary>
    /// <param name="options">Service configuration wrapped in <see cref="IOptions{TOptions}"/> by DI.</param>
    /// <param name="logger">Logger for status, sync counts, and error diagnostics.</param>
    /// <param name="storageFactory">Optional custom factory for <see cref="DataStorage"/> (used in unit tests; defaults to creating one with <see cref="CoreServiceOptions.DatabasePath"/>).</param>
    public AndroidSyncHostedService(
        IOptions<CoreServiceOptions> options,
        ILogger<AndroidSyncHostedService> logger,
        Func<DataStorage>? storageFactory = null)
    {
        // "options?.Value" safely accesses Value only if options is not null; "?? throw" rejects null arguments immediately.
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // If no custom factory was passed, use a lambda "() => ..." that opens SQLite at the configured DatabasePath.
        _storageFactory = storageFactory ?? (() => new DataStorage(_options.DatabasePath));
    }

    /// <summary>
    /// Builds a point-in-time status snapshot of the Android HTTP/UDP sync server for UI and Named Pipe queries.
    /// The "=&gt; new()" expression-bodied syntax returns a newly constructed <see cref="AndroidSyncStatusDto"/>.
    /// </summary>
    /// <returns>A DTO describing whether the server is listening, ports, totals, and any recent error.</returns>
    public AndroidSyncStatusDto GetStatus() => new()
    {
        // Only report IsRunning=true if both our loop flag and the underlying HttpListener report active listening.
        IsRunning = _isRunning && (_server?.IsListening ?? false),
        HttpPort = _options.AndroidSyncHttpPort,
        DiscoveryPort = _options.AndroidSyncDiscoveryPort,
        // "?." safely avoids NullReferenceException if _server is not created yet; "??" supplies a fallback value.
        TotalSyncedTelegrams = _server?.TotalSyncedTelegrams ?? 0,
        LastSyncUtc = _server?.LastSyncUtc,
        LastError = _server?.LastError ?? _startupError
    };

    /// <summary>
    /// Processes an Android sync JSON payload directly (useful for testing and programmatic ingestion).
    /// </summary>
    /// <param name="jsonBody">Raw JSON payload sent by an Android sync client.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous database operation.</param>
    /// <returns>An <see cref="AndroidSyncResult"/> summarizing how many advertisements were processed or saved.</returns>
    public Task<AndroidSyncResult> ProcessPayloadAsync(string jsonBody, CancellationToken cancellationToken = default)
    {
        // Ensure _server exists even if ExecuteAsync has not run (e.g., inside unit tests).
        EnsureServerCreated();
        // The null-forgiving "!" operator tells the compiler we guarantee _server is non-null after EnsureServerCreated().
        return _server!.ProcessSyncPayloadAsync(jsonBody, cancellationToken);
    }

    /// <summary>
    /// Background loop invoked automatically by <see cref="BackgroundService"/>.
    /// Starts the HTTP/UDP sync server and restarts it with exponential backoff if an unexpected error occurs.
    /// </summary>
    /// <param name="stoppingToken">Triggered by the .NET host when the service is asked to stop.</param>
    /// <returns>A <see cref="Task"/> that finishes when the service stops.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Guard clause: exit immediately if Android sync is turned off in configuration.
        if (!_options.EnableAndroidSync)
        {
            _logger.LogInformation("Android HTTP Sync is disabled by configuration.");
            return;
        }

        // Start retry wait at 2 seconds and double on repeated failures (up to 30 seconds).
        int backoffSeconds = 2;
        while (!stoppingToken.IsCancellationRequested)
        {
            // Lazily instantiate and wire up HttpSyncServer before starting it.
            EnsureServerCreated();
            try
            {
                _isRunning = true;
                _startupError = null;
                _logger.LogInformation(
                    "Starting Android HTTP Sync Server on port {HttpPort} (UDP beacon {DiscoveryPort}).",
                    _options.AndroidSyncHttpPort,
                    _options.AndroidSyncDiscoveryPort);

                // StartAsync runs until stoppingToken is cancelled or an unhandled server error occurs.
                await _server!.StartAsync(stoppingToken).ConfigureAwait(false);
                // Reset backoff after a clean run.
                backoffSeconds = 2;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown path: cancellation was requested by the host, so exit the loop cleanly.
                _logger.LogInformation("Android HTTP Sync Server stopped.");
                break;
            }
            catch (Exception ex)
            {
                // Unexpected failure (e.g., port conflict or HTTP listener error): record the error and dispose the broken server so the next attempt recreates it cleanly.
                _startupError = ex.Message;
                _logger.LogError(ex, "Android HTTP Sync Server error; restarting in {DelaySeconds}s.", backoffSeconds);
                _server?.Dispose();
                _server = null;
            }
            finally
            {
                // Always mark _isRunning false whenever StartAsync exits, whether normally or via exception.
                _isRunning = false;
            }

            // Do not wait or retry if shutdown has already been requested.
            if (stoppingToken.IsCancellationRequested)
                break;

            try
            {
                // Wait before attempting a restart, while still waking up immediately if shutdown is requested.
                await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Shutdown occurred during the backoff delay.
                break;
            }

            // Exponential backoff: double wait time up to a maximum of 30 seconds.
            backoffSeconds = Math.Min(30, backoffSeconds * 2);
        }
    }

    /// <summary>
    /// Creates the <see cref="HttpSyncServer"/> instance on first use and subscribes to its events.
    /// </summary>
    private void EnsureServerCreated()
    {
        // Guard clause: if the server already exists, there is nothing to create.
        if (_server is not null) return;

        // Open a temporary DataStorage just to read the resolved SQLite file path, then dispose it immediately via "using".
        string dbPath;
        using (var initStorage = _storageFactory())
            dbPath = initStorage.Path;

        // Construct the HTTP/UDP sync server with configured ports and listen host.
        _server = new HttpSyncServer(
            _storageFactory,
            dbPath,
            _options.AndroidSyncHttpPort,
            _options.AndroidSyncDiscoveryPort,
            _options.AndroidSyncListenHost);

        // Subscribe to TelegramsSynced: log the sync count and notify listeners (like PipeGatewayService) of updated stats.
        _server.TelegramsSynced += (count, utc) =>
        {
            _logger.LogInformation("Synced {Count} Android BLE advertisements at {Timestamp:O}.", count, utc);
            SyncUpdated?.Invoke(GetStatus());
        };

        // Subscribe to AdvertisementsPersisted: convert saved EF Core database entities into lightweight DTOs for live UI push.
        _server.AdvertisementsPersisted += entities =>
        {
            if (entities.Count == 0)
                return;

            // Project each persisted BleAdvertisement row into a BleAdvertisementDto using LINQ Select(...).ToList().
            var dtos = entities.Select(e =>
            {
                // Pattern match "{ Length: > 0 }" checks that AdvertisementData is non-null and non-empty before hex conversion.
                string adHex = e.AdvertisementData is { Length: > 0 }
                    ? Convert.ToHexString(e.AdvertisementData)
                    : (e.ManufacturerDataHex ?? string.Empty);

                return new BleAdvertisementDto
                {
                    Id = e.Id,
                    ReceivedAt = e.RecievedAt,
                    DeviceAddress = e.DeviceAddress ?? string.Empty,
                    Rssi = e.Rssi,
                    AdvertisementDataHex = adHex,
                    ManufacturerDataHex = e.ManufacturerDataHex ?? adHex,
                    Source = "AndroidSync"
                };
            }).ToList();

            // Forward the converted advertisements to any subscribed listeners if the event has handlers ("?.").
            AdvertisementsReceived?.Invoke(dtos);
        };
    }

    /// <summary>
    /// Releases the underlying <see cref="HttpSyncServer"/> and base <see cref="BackgroundService"/> resources.
    /// <see langword="override"/> replaces the base class's Dispose method so we can clean up our own server first.
    /// </summary>
    public override void Dispose()
    {
        _server?.Dispose();
        _server = null;
        base.Dispose();
    }
}

