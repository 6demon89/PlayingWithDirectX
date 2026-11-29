// ============================================================================
// File: CoreServiceWorker.cs
// Role in DataGathering.CoreService:
//   Acts as the main lifecycle coordinator ("HostedService") for the CoreService
//   daemon. When Windows or the console host starts the program, it calls
//   StartAsync here to bring up the SQLite persistence worker, the Named Pipe
//   IPC server for UI clients, and the multi-dongle FTDI coordinator in the
//   right order—and StopAsync shuts them down cleanly in reverse order.
// ============================================================================

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DataGathering.CoreService;

/// <summary>
/// Orchestrates startup and graceful shutdown of SQLite batched persistence, multi-dongle FTDI tracking,
/// and the NamedPipe IPC gateway.
/// Implementing <see cref="IHostedService"/> tells the .NET Generic Host to automatically run
/// <see cref="StartAsync"/> on boot and <see cref="StopAsync"/> on shutdown.
/// </summary>
public sealed class CoreServiceWorker : IHostedService
{
    // "private readonly" fields hold references injected once in the constructor so they cannot be swapped later.
    private readonly UartDataPersistenceService _persistence;
    private readonly MultiDongleCoordinator _coordinator;
    private readonly PipeGatewayService _pipeGateway;
    private readonly ILogger<CoreServiceWorker> _logger;

    /// <summary>
    /// Initializes a new <see cref="CoreServiceWorker"/> with its required background subsystems.
    /// Dependency Injection (DI) automatically supplies each parameter when the service starts.
    /// </summary>
    /// <param name="persistence">Batched SQLite writer that stores incoming UART frames on disk.</param>
    /// <param name="coordinator">Manages discovery, hot-plugging, and communication for all FTDI USB dongles.</param>
    /// <param name="pipeGateway">Named Pipe server that lets the WPF UI subscribe to live events and send commands.</param>
    /// <param name="logger">Structured logger for writing startup/shutdown status messages.</param>
    public CoreServiceWorker(
        UartDataPersistenceService persistence,
        MultiDongleCoordinator coordinator,
        PipeGatewayService pipeGateway,
        ILogger<CoreServiceWorker> logger)
    {
        // "?? throw ..." is the null-coalescing operator: if any dependency is null, fail fast with a clear error.
        _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _pipeGateway = pipeGateway ?? throw new ArgumentNullException(nameof(pipeGateway));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Called once by the .NET host when the service starts.
    /// Starts the database writer, opens the Named Pipe server, and scans for connected FTDI dongles.
    /// </summary>
    /// <param name="cancellationToken">Signal triggered if the host aborts startup early.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous startup work.</returns>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Starting DataGathering.CoreService...");

        // 1. Start the background SQLite batch writer first so incoming UART bytes already have a ready queue.
        _persistence.Start();

        // 2. Start the Named Pipe gateway so WPF UI clients can connect and receive live events right away.
        _pipeGateway.Start();

        // 3. Scan for attached FTDI USB dongles, register them in SQLite, and start USB hot-plug monitoring.
        // "await ... ConfigureAwait(false)" waits for the async work without needing to return to a UI thread.
        await _coordinator.StartAsync(cancellationToken).ConfigureAwait(false);

        // Log how many EnOcean/FTDI dongles were found and activated at startup.
        _logger.LogInformation(
            "DataGathering.CoreService started with {Count} active EnOcean FTDI dongle(s).",
            _coordinator.ConnectedDongleCount);
    }

    /// <summary>
    /// Called once by the .NET host when the service is shutting down.
    /// Stops subsystems in reverse dependency order so no buffered UART packets are lost.
    /// </summary>
    /// <param name="cancellationToken">Signal indicating the host's shutdown timeout deadline.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous shutdown work.</returns>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping DataGathering.CoreService...");

        // 1. Stop reading from FTDI hardware and stop USB hot-plug scanning so no new data enters the pipeline.
        _coordinator.Stop();

        // 2. Close the Named Pipe server and drain any pending messages to connected UI clients.
        await _pipeGateway.StopAsync().ConfigureAwait(false);

        // 3. Flush every remaining queued UART record in memory out to SQLite before exiting.
        await _persistence.FlushAndStopAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("DataGathering.CoreService stopped cleanly.");
    }
}

