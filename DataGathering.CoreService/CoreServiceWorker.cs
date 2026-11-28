using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DataGathering.CoreService;

/// <summary>
/// Orchestrates startup and graceful shutdown of SQLite batched persistence, multi-dongle FTDI tracking,
/// and the NamedPipe IPC gateway.
/// </summary>
public sealed class CoreServiceWorker : IHostedService
{
    private readonly UartDataPersistenceService _persistence;
    private readonly MultiDongleCoordinator _coordinator;
    private readonly PipeGatewayService _pipeGateway;
    private readonly ILogger<CoreServiceWorker> _logger;

    public CoreServiceWorker(
        UartDataPersistenceService persistence,
        MultiDongleCoordinator coordinator,
        PipeGatewayService pipeGateway,
        ILogger<CoreServiceWorker> logger)
    {
        _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _pipeGateway = pipeGateway ?? throw new ArgumentNullException(nameof(pipeGateway));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting DataGathering.CoreService...");
        _persistence.Start();
        _pipeGateway.Start();
        await _coordinator.StartAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "DataGathering.CoreService started with {Count} active EnOcean FTDI dongle(s).",
            _coordinator.ConnectedDongleCount);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping DataGathering.CoreService...");
        _coordinator.Stop();
        await _pipeGateway.StopAsync().ConfigureAwait(false);
        await _persistence.FlushAndStopAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("DataGathering.CoreService stopped cleanly.");
    }
}

