// ============================================================================
// File: DataGatheringBLeBackgroundService/Worker.cs
// Purpose: Defines the Worker BackgroundService class, which acts like the
//          plant manager starting BLE and UART hardware scanners on startup and
//          answering in-process RequestBLEDataMessage queries from SQLite.
// Solution Role: Registered via AddHostedService&lt;Worker&gt;() in Program.cs;
//                coordinates BLEObservingService, UARTObserver, PipeComService,
//                and DataStorage.
// C# Keywords: using, namespace, public, class, inheritance (: BackgroundService),
//              readonly, private, protected, override, async, Task, await, var.
// ============================================================================

using CommunityToolkit.Mvvm.Messaging;
using DataGathering.DataContext;
using Microsoft.EntityFrameworkCore;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Long-running background service managed by the .NET Generic Host.
/// Inheriting from <see cref="BackgroundService"/> means .NET automatically runs
/// <see cref="ExecuteAsync"/> when the application or Windows Service starts.
/// </summary>
public class Worker : BackgroundService
{
    /// <summary>Shared database context for querying stored BLE advertisements.</summary>
    readonly DataStorage _dataStorage;


    /// <summary>Logger for recording worker activity.</summary>
    private readonly ILogger<Worker> _logger;
    /// <summary>Service responsible for scanning Windows Bluetooth Low Energy advertisements.</summary>
    private readonly BLEObservingService _bLEObservingService;
    /// <summary>Service responsible for scanning FTDI USB-to-UART serial dongles.</summary>
    private readonly UARTObserver _uARTObserverService;
    /// <summary>Named Pipe communication service (injected here so it is instantiated at startup).</summary>
    private readonly PipeComService _pipe;



    /// <summary>
    /// Initializes the <see cref="Worker"/> with all required services via Dependency Injection
    /// and registers a message listener for <see cref="RequestBLEDataMessage"/>.
    /// </summary>
    /// <param name="logger">Logger instance for <see cref="Worker"/>.</param>
    /// <param name="bLEObservingService">The BLE advertisement scanner service.</param>
    /// <param name="uARTObserver">The FTDI UART dongle observer service.</param>
    /// <param name="pipe">The Named Pipe IPC server service.</param>
    /// <param name="dataStorage">The database storage context.</param>
    public Worker(ILogger<Worker> logger, BLEObservingService bLEObservingService, UARTObserver uARTObserver, PipeComService pipe, DataStorage dataStorage)
    {
        // Store all injected singleton services in private readonly fields.
        _dataStorage = dataStorage;
        _logger = logger;
        _bLEObservingService = bLEObservingService;
        _uARTObserverService = uARTObserver;
        _pipe = pipe;
        // Register an async handler on the app-wide WeakReferenceMessenger so other classes (like PipeMessageHandler)
        // can request recent BLE advertisements without holding a direct reference to Worker.
        WeakReferenceMessenger.Default.Register<RequestBLEDataMessage>(this, async (r, m) =>
        {
            // Query the database asynchronously using Entity Framework Core + LINQ:
            // filter to today's and yesterday's packets, sort chronologically, cap at 300,000 rows (using "_" digit separator).
            var _ = await _dataStorage.BLEDataSet
                .Where(x => x.RecievedAt.Date == DateTime.Today || x.RecievedAt.Date == DateTime.Today.AddDays(-1))
                .OrderBy(x => x.RecievedAt)
                .Take(300_000)
                .ToListAsync();
            // simulate async work

            // Send the query results back to whichever component sent the RequestBLEDataMessage.
            m.Reply(_);
        });
    }

    /// <summary>
    /// Entry point invoked automatically by .NET when the background service starts.
    /// </summary>
    /// <param name="stoppingToken">
    /// A <see cref="CancellationToken"/> triggered by the host when the service is asked to shut down.
    /// </param>
    /// <returns>A <see cref="Task"/> representing the startup of the observers.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Start listening on connected FTDI UART dongles.
        _uARTObserverService.StartScan();
        // Start scanning for nearby EnOcean BLE advertisements.
        _bLEObservingService.StartScan();
    }
}
