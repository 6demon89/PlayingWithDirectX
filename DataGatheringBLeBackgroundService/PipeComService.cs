// ============================================================================
// File: DataGatheringBLeBackgroundService/PipeComService.cs
// Purpose: Defines the PipeComService class, which acts like a reception desk
//          hosting a Windows Named Pipe server so external local apps can
//          connect, receive client IDs, and send text commands.
// Solution Role: Registered as a Singleton in Program.cs and injected into
//                Worker so DataGathering.API or other local tools can query
//                the background service over DataGathering.Pipes.
// C# Keywords: using, namespace, public, class, private, readonly,
//              Dictionary&lt;TKey, TValue&gt;, event (+=), async, void, is null, await.
// ============================================================================

using DataGathering.Pipes;
using UARTLib;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Hosts a Windows Named Pipe server (local inter-process communication channel)
/// so external apps on the same PC can connect, send commands, and receive sensor data.
/// </summary>
/// <remarks>
/// Think of <see cref="PipeComService"/> as the service's front desk intercom:
/// it starts the underlying <see cref="PipeServer"/>, greets newly connected local apps
/// with their assigned client ID, and forwards incoming requests to <see cref="PipeMessageHandler"/>.
/// </remarks>
public class PipeComService
{
    /// <summary>Factory used to create loggers for child components like <see cref="PipeMessageHandler"/>.</summary>
    private readonly ILoggerFactory _loggerFactory;
    /// <summary>Logger instance for writing diagnostic messages from <see cref="PipeComService"/>.</summary>
    private readonly ILogger<PipeComService> _logger;

    /// <summary>Underlying Named Pipe server handling low-level client connections and I/O.</summary>
    private PipeServer pipeServer;
    /// <summary>Lazy-created handler that interprets incoming text commands from clients.</summary>
    private PipeMessageHandler pipeMessageHandler;

    /// <summary>Tracks client IDs subscribed to each connected EnOcean dongle device (<c>Dictionary&lt;Key, Value&gt;</c>).</summary>
    private Dictionary<EnOceanDongleDevice, List<string>> _subscribedClients = new();
    /// <summary>Maps device string IDs to their corresponding database row IDs.</summary>
    private Dictionary<string, int> _deviceIDToDBID = new();
    /// <summary>Maps USB/serial port numbers to available Dolphin serial connection identifiers.</summary>
    private Dictionary<uint, string> _availableDolphinSerialConnections = new();

    /// <summary>
    /// Initializes the Named Pipe server, starts listening for local clients,
    /// and attaches event handlers for connections, disconnections, and messages.
    /// </summary>
    /// <param name="logger">Logger for this service, provided by Dependency Injection.</param>
    /// <param name="pipelogger">Logger forwarded to <see cref="PipeServer"/>.</param>
    /// <param name="loggerFactory">Factory for creating loggers on demand.</param>
    public PipeComService(ILogger<PipeComService> logger,
        ILogger<PipeServer> pipelogger,
        ILoggerFactory loggerFactory)
    {
        // Store injected logging dependencies in private fields.
        _logger = logger;
        _loggerFactory = loggerFactory;
        _logger.LogInformation("Pipe starting");
        // Retrieve the shared pipe name constant and create/start the Named Pipe server.
        var pipeName = PipeServerNames.PipeName;
        pipeServer = new PipeServer($"{pipeName}", pipelogger, loggerFactory);
        pipeServer.Start();
        _logger.LogInformation("Pipe started");

        // Subscribe ("+=") to PipeServer lifecycle and message events.
        pipeServer.MessageReceivedEvent += OnMessageReceived;
        pipeServer.ClientConnectedEvent += OnClientConnected;
        pipeServer.ClientDisconnectedEvent += OnClientDisconnected;

        //WeakReferenceMessenger.Default.Register<EnOceanDongleDeviceMessage>(this, (r, m) => 
        //{

        //});

    }

    /// <summary>
    /// Event handler called whenever a connected client sends a message over the pipe.
    /// </summary>
    /// <remarks>
    /// Uses <c>async void</c> because C# event handlers must return <c>void</c>.
    /// </remarks>
    /// <param name="sender">The <see cref="PipeServer"/> raising the event (nullable).</param>
    /// <param name="e">Message payload and sender client ID.</param>
    private async void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
    {
        // Lazily create PipeMessageHandler the first time a message arrives ("is null" check).
        if (pipeMessageHandler is null)
            pipeMessageHandler = new PipeMessageHandler(_loggerFactory.CreateLogger<PipeMessageHandler>());
        // Delegate message parsing and response sending asynchronously.
        await pipeMessageHandler.HandleMessageAsync(e, pipeServer, e.ClientID);
    }

    /// <summary>
    /// Event handler called when a new client connects to the Named Pipe; sends the client its assigned ID.
    /// </summary>
    /// <param name="sender">The <see cref="PipeServer"/> raising the event (nullable).</param>
    /// <param name="e">Connection details containing the new <c>ClientId</c>.</param>
    private async void OnClientConnected(object? sender, ClientConnectedEventArgs e)
    {
        // Log the connection and send an initial greeting containing the client's assigned ID.
        _logger.LogInformation($"Client connected: {e.ClientId}");
        await pipeServer.SendMessage($"ClientId: {e.ClientId}.", e.ClientId);
    }

    /// <summary>
    /// Event handler called when a client disconnects from the Named Pipe.
    /// </summary>
    /// <param name="sender">The <see cref="PipeServer"/> raising the event (nullable).</param>
    /// <param name="e">Disconnection details containing the <c>ClientId</c>.</param>
    private void OnClientDisconnected(object? sender, ClientDisconnectedEventArgs e)
    {
        // Record the disconnection in the application log.
        _logger.LogInformation($"Client disconnected: {e.ClientId}");
    }
}
