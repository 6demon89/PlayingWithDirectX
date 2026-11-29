using DataGathering.DataContext;
using DataGathering.Pipes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DataGathering.CoreService;

/// <summary>
/// Hosts the Android BLE HTTP/UDP synchronization server inside DataGathering.CoreService
/// (migrated from DataGathering.WPF so syncing runs continuously as a Windows Service).
/// </summary>
public sealed class AndroidSyncHostedService : BackgroundService
{
    private readonly CoreServiceOptions _options;
    private readonly ILogger<AndroidSyncHostedService> _logger;
    private readonly Func<DataStorage> _storageFactory;
    private HttpSyncServer? _server;
    private volatile bool _isRunning;
    private string? _startupError;

    public event Action<AndroidSyncStatusDto>? SyncUpdated;
    public event Action<IReadOnlyList<BleAdvertisementDto>>? AdvertisementsReceived;

    public AndroidSyncHostedService(
        IOptions<CoreServiceOptions> options,
        ILogger<AndroidSyncHostedService> logger,
        Func<DataStorage>? storageFactory = null)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _storageFactory = storageFactory ?? (() => new DataStorage(_options.DatabasePath));
    }

    public AndroidSyncStatusDto GetStatus() => new()
    {
        IsRunning = _isRunning && (_server?.IsListening ?? false),
        HttpPort = _options.AndroidSyncHttpPort,
        DiscoveryPort = _options.AndroidSyncDiscoveryPort,
        TotalSyncedTelegrams = _server?.TotalSyncedTelegrams ?? 0,
        LastSyncUtc = _server?.LastSyncUtc,
        LastError = _server?.LastError ?? _startupError
    };

    /// <summary>
    /// Processes an Android sync JSON payload directly (useful for testing and programmatic ingestion).
    /// </summary>
    public Task<AndroidSyncResult> ProcessPayloadAsync(string jsonBody, CancellationToken cancellationToken = default)
    {
        EnsureServerCreated();
        return _server!.ProcessSyncPayloadAsync(jsonBody, cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableAndroidSync)
        {
            _logger.LogInformation("Android HTTP Sync is disabled by configuration.");
            return;
        }

        int backoffSeconds = 2;
        while (!stoppingToken.IsCancellationRequested)
        {
            EnsureServerCreated();
            try
            {
                _isRunning = true;
                _startupError = null;
                _logger.LogInformation(
                    "Starting Android HTTP Sync Server on port {HttpPort} (UDP beacon {DiscoveryPort}).",
                    _options.AndroidSyncHttpPort,
                    _options.AndroidSyncDiscoveryPort);

                await _server!.StartAsync(stoppingToken).ConfigureAwait(false);
                backoffSeconds = 2;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                _logger.LogInformation("Android HTTP Sync Server stopped.");
                break;
            }
            catch (Exception ex)
            {
                _startupError = ex.Message;
                _logger.LogError(ex, "Android HTTP Sync Server error; restarting in {DelaySeconds}s.", backoffSeconds);
                _server?.Dispose();
                _server = null;
            }
            finally
            {
                _isRunning = false;
            }

            if (stoppingToken.IsCancellationRequested)
                break;

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            backoffSeconds = Math.Min(30, backoffSeconds * 2);
        }
    }

    private void EnsureServerCreated()
    {
        if (_server is not null) return;

        string dbPath;
        using (var initStorage = _storageFactory())
            dbPath = initStorage.Path;

        _server = new HttpSyncServer(
            _storageFactory,
            dbPath,
            _options.AndroidSyncHttpPort,
            _options.AndroidSyncDiscoveryPort,
            _options.AndroidSyncListenHost);

        _server.TelegramsSynced += (count, utc) =>
        {
            _logger.LogInformation("Synced {Count} Android BLE advertisements at {Timestamp:O}.", count, utc);
            SyncUpdated?.Invoke(GetStatus());
        };

        _server.AdvertisementsPersisted += entities =>
        {
            if (entities.Count == 0)
                return;

            var dtos = entities.Select(e =>
            {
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

            AdvertisementsReceived?.Invoke(dtos);
        };
    }

    public override void Dispose()
    {
        _server?.Dispose();
        _server = null;
        base.Dispose();
    }
}

