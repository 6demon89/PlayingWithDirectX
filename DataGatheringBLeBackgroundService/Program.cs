// ============================================================================
// File: DataGatheringBLeBackgroundService/Program.cs
// Purpose: Bootstraps the background Windows Service host, registers all
//          services via Dependency Injection (DI), and implements the Named
//          Pipe communication server (PipeComService) and message handler.
// Connections: Wires together DataStorage, BLEObservingService, UARTObserver,
//              Worker, and DataGathering.Pipes so local apps can query data.
// ============================================================================

using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using DataGathering.DataContext;
using DataGathering.Pipes;
using UARTLib;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Configuration;
using Microsoft.Extensions.Logging.EventLog;
using System.Text;
using System.Text.Json;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Application entry point class that builds and runs the .NET Generic Host
/// (which manages configuration, logging, dependency injection, and Windows Service lifecycle).
/// </summary>
public class Program
{
    /// <summary>
    /// Configures Dependency Injection, logging, and Windows Service support,
    /// then starts the background worker host.
    /// </summary>
    /// <param name="args">Command-line arguments passed when the service starts.</param>
    public static void Main(string[] args)
    {
        // Create the Generic Host builder, which loads appsettings.json, environment variables, and CLI args.
        var builder = Host.CreateApplicationBuilder(args);
        // Configure logging providers using a lambda (loggingBuilder => { ... }) for console and debug output.
        builder.Services.AddLogging(loggingBuilder =>
        {
            loggingBuilder.AddConsole();
            loggingBuilder.AddDebug();
        });
        // Register shared services as Singletons (one shared instance lives for the entire app lifetime).
        builder.Services.AddSingleton<DataStorage>();
        builder.Services.AddSingleton<BLEObservingService>();
        builder.Services.AddSingleton<UARTObserver>();
        builder.Services.AddSingleton<PipeComService>();
        // Register Worker as a HostedService so the host automatically starts its ExecuteAsync loop.
        builder.Services.AddHostedService<Worker>();
        // Enable running this app as a native Windows Service with the configured service name.
        builder.Services.AddWindowsService(options =>
        {
            options.ServiceName = ".NET Joke Service";
        });
        // Allow Windows Event Log configuration settings to be read from configuration.
        LoggerProviderOptions.RegisterProviderOptions<EventLogSettings, EventLogLoggerProvider>(builder.Services);

        // Build the configured host and run it until shutdown is requested.
        var host = builder.Build();
        host.Run();
    }
}

/// <summary>
/// Hosts a Windows Named Pipe server (local inter-process communication channel)
/// so external apps on the same PC can connect, send commands, and receive sensor data.
/// </summary>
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
    /// Uses <c>async void</c> because C# event handlers must return <c>void</c>.
    /// </summary>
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

/// <summary>
/// MVVM Toolkit request message carrying a <c>List&lt;EnOceanDongleDevice&gt;</c>
/// (generic list of connected EnOcean USB dongles) between decoupled services.
/// </summary>
internal class EnOceanDongleDeviceMessage : RequestMessage<List<EnOceanDongleDevice>>
{
    /// <summary>
    /// Gets or sets the list of connected EnOcean dongle devices.
    /// </summary>
    public List<EnOceanDongleDevice> Connections { get; set; }

    /// <summary>
    /// Initializes a new <see cref="EnOceanDongleDeviceMessage"/> with the given dongle list.
    /// </summary>
    /// <param name="connections">The list of EnOcean dongle devices.</param>
    public EnOceanDongleDeviceMessage(List<EnOceanDongleDevice> connections) => Connections = connections;
}

/// <summary>
/// Implements <see cref="IMessageHandler"/> to parse incoming Named Pipe text commands
/// and reply with requested BLE data or status responses.
/// </summary>
public class PipeMessageHandler : IMessageHandler
{
    /// <summary>Logger for recording warnings, debug traces, and errors while handling pipe messages.</summary>
    private readonly ILogger<PipeMessageHandler> _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="PipeMessageHandler"/>.
    /// </summary>
    /// <param name="logger">Logger instance for this handler.</param>
    public PipeMessageHandler(
    ILogger<PipeMessageHandler> logger
        )
    {
        // Save the injected logger.
        _logger = logger;
    }

    /// <summary>
    /// Validates and processes an incoming Named Pipe message asynchronously.
    /// </summary>
    /// <param name="e">Event arguments containing the message text and client ID.</param>
    /// <param name="pipeServer">The server used to send replies back to the client.</param>
    /// <param name="clientId">The ID of the requesting client.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous command execution.</returns>
    public async Task HandleMessageAsync(MessageReceivedEventArgs e, PipeServer pipeServer, string clientId)
    {
        // Guard clause: ignore invalid or empty requests where message or client ID is missing.
        if (e is null || string.IsNullOrEmpty(e.Message) || clientId is null || string.IsNullOrEmpty(e.ClientID))
        {
            _logger.LogWarning("Received empty message or client ID.");
            return;
        }
        // "??" is the null-coalescing operator: if clientId is null, fall back to "Client ID missing".
        _logger.LogDebug($"{clientId ?? "Client ID missing"} {e.Message}");

        // Normalize the command to lowercase and dispatch based on the recognized command string.
        switch (e.Message.ToLower())
        {
            case "ble":
                // Ask the Worker (via CommunityToolkit's WeakReferenceMessenger) for recent BLE advertisements.
                var result = await WeakReferenceMessenger.Default.Send(new RequestBLEDataMessage());
                // If data was returned, build a single combined string using StringBuilder (efficient text concatenation).
                if (result != null)
                {
                    StringBuilder sb = new StringBuilder();
                    foreach (var item in result)
                        sb.Append(item.ToString());
                    await pipeServer.SendMessage(sb.ToString(), clientId);
                }
                else
                    // Notify the client if no data could be retrieved.
                    await pipeServer.SendMessage("Could not get the data from the storage", clientId);
                break;
        }
        //string commandString = e.Message.Split(':')[0];
        //if (!Enum.TryParse(commandString, out PIPE_COMMAND_TYPE command))
        //{
        //    await pipeServer.SendMessage($"Unknown command received: {e.Message}.", e.ClientID);
        //    return;
        //}

        //try
        //{
        //    switch (command)
        //    {
        //        case PIPE_COMMAND_TYPE.GET_VERSION:
        //            await HandleGetVersion(pipeServer,clientId!);
        //            break;
        //        case PIPE_COMMAND_TYPE.GET_AVAILABLE_CONNECTION:
        //            await HandleGetAvailableConnection(pipeServer,clientId!);
        //            break;
        //        default:                    
        //            await HandleUnknownCommand(e.Message, pipeServer, clientId!);
        //            break;
        //    }
        //}
        //catch (Exception ex)
        //{
        //    _logger.LogError(ex, "Error processing message: {Message}", e.Message);
        //    await pipeServer.SendMessage($"Error processing message: {ex.Message}", e.ClientID);
        //    return;
        //}
    }

    /// <summary>
    /// Placeholder helper intended to send available serial/dongle connections to a client.
    /// </summary>
    /// <param name="pipeServer">The pipe server used to reply.</param>
    /// <param name="clientId">Target client identifier.</param>
    /// <returns>A completed <see cref="Task"/>.</returns>
    private async Task HandleGetAvailableConnection(PipeServer pipeServer, string clientId)
    {

    }

    /// <summary>
    /// Replies to the client with the running application's assembly version string.
    /// Uses <c>?.</c> (null-conditional operator) to safely access properties without crashing if any step is <c>null</c>.
    /// </summary>
    /// <param name="pipeServer">The pipe server used to reply.</param>
    /// <param name="clientId">Target client identifier.</param>
    /// <returns>A <see cref="Task"/> representing the send operation.</returns>
    private async Task HandleGetVersion(PipeServer pipeServer, string clientId)
        => await pipeServer.SendMessage("Version:" +
            System.Reflection.Assembly.GetEntryAssembly()?.GetName()?.Version?.ToString(),
            clientId);

    /// <summary>
    /// Replies to the client stating that the received command was not recognized.
    /// </summary>
    /// <param name="message">The unrecognized command text.</param>
    /// <param name="pipeServer">The pipe server used to reply.</param>
    /// <param name="clientId">Target client identifier.</param>
    /// <returns>A <see cref="Task"/> representing the send operation.</returns>
    private async Task HandleUnknownCommand(string message, PipeServer pipeServer, string clientId)
        => await pipeServer.SendMessage($"Unknown command received: {message}.", clientId);
}
