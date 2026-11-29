// ============================================================================
// File: PipeGatewayService.cs
// Role in DataGathering.CoreService:
//   Acts as the Named Pipe IPC (Inter-Process Communication) server for
//   CoreService. External desktop apps (like the WPF UI) connect over a local
//   Windows Named Pipe to:
//     1) Send JSON request/response commands (list dongles, scan, send ESP3/
//        protocol commands, switch protocol profiles, query SQLite history).
//     2) Subscribe to real-time push events (received/sent packets, raw UART
//        bytes, dongle plug/unplug events, Android sync updates, BLE beacons).
//   Outbound events are pushed through a bounded Channel queue so a slow UI
//   client never blocks FTDI hardware receive threads.
// ============================================================================

using System.Collections.Concurrent;
using System.Threading.Channels;
using DataGathering.Pipes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DataGathering.CoreService;

/// <summary>
/// High-performance NamedPipe IPC gateway bridging WPF clients to MultiDongleCoordinator, SQLite storage, and Android sync.
/// Uses lock-free outbound push queuing so slow UI clients never stall FTDI UART RX threads.
/// Implements <see cref="IAsyncDisposable"/> so the pipe server and background push queue can be closed cleanly.
/// </summary>
public sealed class PipeGatewayService : IAsyncDisposable
{
    /// <summary>
    /// Tracks which dongles and data streams a single connected Named Pipe client has subscribed to.
    /// Uses a private <see langword="lock"/> object because each client may update its subscription from
    /// incoming pipe messages while UART threads read the filter simultaneously.
    /// </summary>
    private sealed class ClientSubscription
    {
        // Dedicated lock object protecting Serials, SubscribeAll, and IncludeRawBytes.
        public readonly object Sync = new();
        // Case-insensitive set of dongle serial numbers this client wants live packets from.
        public readonly HashSet<string> Serials = new(StringComparer.OrdinalIgnoreCase);
        // When true, the client receives packets from all connected dongles ("*" wildcard).
        public bool SubscribeAll;
        // When true, the client also opts in to high-volume raw UART byte streams.
        public bool IncludeRawBytes;

        /// <summary>
        /// Thread-safely checks whether this client wants events for the given dongle <paramref name="serial"/>.
        /// </summary>
        /// <param name="serial">FTDI dongle serial number.</param>
        /// <returns><see langword="true"/> if subscribed to all dongles or specifically to <paramref name="serial"/>.</returns>
        public bool Matches(string serial)
        {
            lock (Sync)
            {
                return SubscribeAll || Serials.Contains(serial);
            }
        }
    }

    // Immutable lightweight value tuple queued into _pushChannel for background delivery to one client.
    private readonly record struct OutboundPush(string ClientId, string JsonMessage);

    private readonly PipeServer _pipeServer;
    private readonly MultiDongleCoordinator _coordinator;
    private readonly UartDataPersistenceService _persistence;
    private readonly AndroidSyncHostedService _androidSync;
    // Optional (?) because local Windows BLE scanning may be omitted in certain environments/tests.
    private readonly LocalBleObserverHostedService? _localBleObserver;
    private readonly ILogger<PipeGatewayService> _logger;
    private readonly DateTime _startedAtUtc = DateTime.UtcNow;

    // ConcurrentDictionary maps each connected ClientId to its subscription settings safely across threads.
    private readonly ConcurrentDictionary<string, ClientSubscription> _subscriptions = new();
    // Bounded Channel decouples fast producer events (FTDI/BLE) from slower Named Pipe socket writes.
    private readonly Channel<OutboundPush> _pushChannel;
    private CancellationTokenSource? _pushCts;
    private Task? _pushWorkerTask;
    private bool _started;
    private bool _disposed;

    /// <summary>
    /// Gets the number of WPF or CLI clients currently connected to the Named Pipe server.
    /// </summary>
    public int ConnectedClientCount => _pipeServer.ConnectedClientCount;

    /// <summary>
    /// Initializes a new instance of <see cref="PipeGatewayService"/>, creates the underlying
    /// <see cref="PipeServer"/> and outbound push <see cref="Channel{T}"/>, and wires subsystem events.
    /// </summary>
    /// <param name="options">Service configuration containing the Named Pipe name.</param>
    /// <param name="coordinator">Coordinator handling FTDI dongles and protocol commands.</param>
    /// <param name="persistence">SQLite persistence service for querying stored UART/BLE history.</param>
    /// <param name="androidSync">Android HTTP/UDP sync service for status queries and live BLE events.</param>
    /// <param name="logger">Logger for pipe gateway diagnostics.</param>
    /// <param name="loggerFactory">Factory used to create a logger for the inner <see cref="PipeServer"/>.</param>
    /// <param name="localBleObserver">Optional local Windows BLE observer whose live advertisements are also broadcast.</param>
    public PipeGatewayService(
        IOptions<CoreServiceOptions> options,
        MultiDongleCoordinator coordinator,
        UartDataPersistenceService persistence,
        AndroidSyncHostedService androidSync,
        ILogger<PipeGatewayService> logger,
        ILoggerFactory loggerFactory,
        LocalBleObserverHostedService? localBleObserver = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        _androidSync = androidSync ?? throw new ArgumentNullException(nameof(androidSync));
        _localBleObserver = localBleObserver;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        // Fall back to the default PipeServerNames.PipeName if the configured PipeName is blank.
        string pipeName = string.IsNullOrWhiteSpace(options.Value.PipeName)
            ? PipeServerNames.PipeName
            : options.Value.PipeName;

        _pipeServer = new PipeServer(pipeName, loggerFactory.CreateLogger<PipeServer>(), loggerFactory);

        // Configure a 10,000-message bounded outbound queue: DropOldest prevents memory blowups if a UI freezes,
        // SingleReader optimizes the single background sender task, and SingleWriter=false allows many event sources.
        _pushChannel = Channel.CreateBounded<OutboundPush>(new BoundedChannelOptions(10_000)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        WireEvents();
    }

    /// <summary>
    /// Subscribes to Named Pipe server events as well as live hardware, protocol, Android sync, and BLE events.
    /// </summary>
    private void WireEvents()
    {
        _pipeServer.ClientConnectedEvent += OnClientConnected;
        _pipeServer.ClientDisconnectedEvent += OnClientDisconnected;
        _pipeServer.MessageReceivedEvent += OnMessageReceived;

        _coordinator.Esp3PacketReceived += OnEsp3PacketReceived;
        _coordinator.Esp3PacketSent += OnEsp3PacketSent;
        _coordinator.RawDataReceived += OnRawDataReceived;
        _coordinator.DeviceConnected += OnDeviceConnected;
        _coordinator.DeviceDisconnected += OnDeviceDisconnected;
        _coordinator.DeviceStatusChanged += OnDeviceStatusChanged;
        _coordinator.DeviceError += OnDeviceError;
        _coordinator.ProtocolChanged += OnProtocolChanged;

        _androidSync.SyncUpdated += OnAndroidSyncUpdated;
        _androidSync.AdvertisementsReceived += OnBleAdvertisementsReceived;
        if (_localBleObserver is not null)
            _localBleObserver.AdvertisementsReceived += OnBleAdvertisementsReceived;
    }

    /// <summary>
    /// Starts the outbound push worker task and opens the Named Pipe server to accept client connections.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;
        _started = true;

        _pushCts = new CancellationTokenSource();
        _pushWorkerTask = Task.Run(() => DrainPushQueueAsync(_pushCts.Token));
        _pipeServer.Start();
        _logger.LogInformation("NamedPipe gateway listening on '{PipeName}'.", _pipeServer.ServerId);
    }

    /// <summary>
    /// Stops accepting pipe messages, shuts down the push queue worker, and clears client subscriptions.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous shutdown.</returns>
    public async Task StopAsync()
    {
        // Guard clause: nothing to stop if not currently running.
        if (!_started) return;
        _started = false;

        // Stop the underlying pipe server and signal the outbound channel that no more pushes will arrive.
        _pipeServer.Stop();
        _pushChannel.Writer.TryComplete();
        _pushCts?.Cancel();

        // Await the background push worker if it was started, ignoring shutdown exceptions.
        if (_pushWorkerTask is not null)
        {
            try { await _pushWorkerTask.ConfigureAwait(false); } catch { }
            _pushWorkerTask = null;
        }

        _pushCts?.Dispose();
        _pushCts = null;
        _subscriptions.Clear();
    }

    /// <summary>
    /// Registers a default (empty) subscription entry when a new pipe client connects.
    /// </summary>
    private void OnClientConnected(object? sender, ClientConnectedEventArgs e)
    {
        _subscriptions[e.ClientId] = new ClientSubscription();
        _logger.LogInformation("WPF/Pipe client connected: {ClientId}", e.ClientId);
    }

    /// <summary>
    /// Removes the client's subscription entry when it disconnects so we stop queuing events for it.
    /// </summary>
    private void OnClientDisconnected(object? sender, ClientDisconnectedEventArgs e)
    {
        _subscriptions.TryRemove(e.ClientId, out _);
        _logger.LogInformation("WPF/Pipe client disconnected: {ClientId}", e.ClientId);
    }

    /// <summary>
    /// Handles an incoming raw message from a pipe client by dispatching request processing onto the thread pool.
    /// </summary>
    private void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
    {
        // Fire-and-forget onto the thread pool so the pipe reader loop stays free to accept further messages.
        _ = Task.Run(() => HandleClientMessageAsync(e.ClientID, e.Message));
    }

    /// <summary>
    /// Parses a JSON request envelope from a pipe client, dispatches it to the matching handler,
    /// and returns a JSON response string (always catching errors so the pipe stays healthy).
    /// <see langword="internal"/> lets unit tests invoke this routing method directly without opening real Windows pipes.
    /// </summary>
    /// <param name="clientId">Identifier of the connected pipe client.</param>
    /// <param name="rawJson">Raw JSON request text received over the Named Pipe.</param>
    /// <param name="cancellationToken">Token to cancel long-running async commands.</param>
    /// <returns>Serialized JSON response string (either success or structured error).</returns>
    internal async Task<string> ProcessRequestJsonAsync(string clientId, string rawJson, CancellationToken cancellationToken = default)
    {
        PipeEnvelope? request;
        try
        {
            // Deserialize the outer JSON envelope (Action, CorrelationId, SerialNumber, Payload).
            request = CorePipeJson.DeserializeEnvelope(rawJson);
        }
        catch (Exception ex)
        {
            // Malformed JSON: return a structured parse_error envelope instead of crashing the client loop.
            return CorePipeJson.CreateErrorResponse("parse_error", null, $"Invalid JSON request: {ex.Message}");
        }

        // Guard clause: reject null requests or envelopes missing an Action command name.
        if (request is null || string.IsNullOrWhiteSpace(request.Action))
            return CorePipeJson.CreateErrorResponse("unknown", request?.CorrelationId, "Missing action.");

        try
        {
            // Normalize action names to lowercase so callers are not tripped up by casing differences.
            switch (request.Action.ToLowerInvariant())
            {
                // Simple health check returning current UTC time.
                case PipeActions.Ping:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { pong = true, utc = DateTime.UtcNow });

                // Aggregate CoreService health snapshot (dongle counts, pending SQLite writes, Android sync).
                case PipeActions.GetStatus:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, BuildServiceStatus());

                // Return the list of currently connected FTDI dongles and their live counters.
                case PipeActions.GetDevices:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, _coordinator.GetDevices());

                // Trigger an immediate USB rescan for newly attached FTDI dongles.
                case PipeActions.ScanDevices:
                    var discovered = await _coordinator.ScanAndConnectAllAsync(cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, discovered);

                // Manually open a specific FTDI dongle by serial number.
                case PipeActions.ConnectDevice:
                {
                    string serial = request.SerialNumber ?? string.Empty;
                    var connected = await _coordinator.ConnectDeviceAsync(serial, cancellationToken).ConfigureAwait(false);
                    if (connected is null)
                        return CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Unable to connect EnOcean device '{serial}'.", serial);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, connected, serial);
                }

                // Close and remove a specific FTDI dongle by serial number.
                case PipeActions.DisconnectDevice:
                {
                    string serial = request.SerialNumber ?? string.Empty;
                    bool ok = _coordinator.DisconnectDevice(serial);
                    return ok
                        ? CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { disconnected = true }, serial)
                        : CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Device '{serial}' is not connected.", serial);
                }

                // Start UART reading/streaming on an already-connected dongle.
                case PipeActions.StartDevice:
                {
                    string serial = request.SerialNumber ?? string.Empty;
                    bool ok = _coordinator.StartDevice(serial);
                    return ok
                        ? CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { started = true }, serial)
                        : CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Device '{serial}' could not be started.", serial);
                }

                // Pause/stop UART reading/streaming on a connected dongle without disconnecting it.
                case PipeActions.StopDevice:
                {
                    string serial = request.SerialNumber ?? string.Empty;
                    bool ok = _coordinator.StopDevice(serial);
                    return ok
                        ? CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { stopped = true }, serial)
                        : CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Device '{serial}' could not be stopped.", serial);
                }

                // Register live stream filters (specific serials or "*" wildcard, plus optional raw bytes) for this client.
                case PipeActions.Subscribe:
                {
                    var subReq = CorePipeJson.ReadPayload<SubscriptionRequestDto>(request) ?? new SubscriptionRequestDto();
                    var sub = _subscriptions.GetOrAdd(clientId, _ => new ClientSubscription());
                    // Lock the client's subscription state while modifying flags and serial set.
                    lock (sub.Sync)
                    {
                        sub.IncludeRawBytes = subReq.IncludeRawBytes;
                        foreach (var s in subReq.SerialNumbers ?? Array.Empty<string>())
                        {
                            if (s == PipeActions.AllDonglesWildcard)
                                sub.SubscribeAll = true;
                            else if (!string.IsNullOrWhiteSpace(s))
                                sub.Serials.Add(s);
                        }
                    }
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { subscribed = true });
                }

                // Remove some or all live stream subscriptions for this client.
                case PipeActions.Unsubscribe:
                {
                    var subReq = CorePipeJson.ReadPayload<SubscriptionRequestDto>(request);
                    if (_subscriptions.TryGetValue(clientId, out var sub))
                    {
                        lock (sub.Sync)
                        {
                            // Empty list or "*" wildcard clears all subscriptions for this client.
                            if (subReq?.SerialNumbers is null || subReq.SerialNumbers.Length == 0 ||
                                subReq.SerialNumbers.Contains(PipeActions.AllDonglesWildcard))
                            {
                                sub.SubscribeAll = false;
                                sub.Serials.Clear();
                                sub.IncludeRawBytes = false;
                            }
                            else
                            {
                                foreach (var s in subReq.SerialNumbers)
                                    sub.Serials.Remove(s);
                            }
                        }
                    }
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { unsubscribed = true });
                }

                // Transmit a generic or raw ESP3 packet to a dongle (and optionally await its response).
                case PipeActions.SendEsp3:
                {
                    var sendReq = CorePipeJson.ReadPayload<SendEsp3RequestDto>(request)
                        ?? throw new ArgumentException("Missing SendEsp3 payload.");
                    // Allow SerialNumber to come from either the outer envelope or the inner payload DTO.
                    if (string.IsNullOrWhiteSpace(sendReq.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        sendReq.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendEsp3Async(sendReq, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, sendReq.SerialNumber);
                }

                // Transmit an EnOcean ESP3 Common Command (e.g., CO_RD_VERSION, CO_RD_IDBASE).
                case PipeActions.SendCommonCommand:
                {
                    var cmdReq = CorePipeJson.ReadPayload<CommonCommandRequestDto>(request)
                        ?? throw new ArgumentException("Missing SendCommonCommand payload.");
                    if (string.IsNullOrWhiteSpace(cmdReq.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        cmdReq.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendCommonCommandAsync(cmdReq, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, cmdReq.SerialNumber);
                }

                // Transmit an EnOcean ERP1 radio telegram via a specific dongle.
                case PipeActions.SendRadioErp1:
                {
                    var erp1Req = CorePipeJson.ReadPayload<RadioErp1RequestDto>(request)
                        ?? throw new ArgumentException("Missing SendRadioErp1 payload.");
                    if (string.IsNullOrWhiteSpace(erp1Req.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        erp1Req.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendRadioErp1Async(erp1Req, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, erp1Req.SerialNumber);
                }

                // Transmit an EnOcean ERP2 radio telegram via a specific dongle.
                case PipeActions.SendRadioErp2:
                {
                    var erp2Req = CorePipeJson.ReadPayload<RadioErp2RequestDto>(request)
                        ?? throw new ArgumentException("Missing SendRadioErp2 payload.");
                    if (string.IsNullOrWhiteSpace(erp2Req.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        erp2Req.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendRadioErp2Async(erp2Req, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, erp2Req.SerialNumber);
                }

                // Transmit a command defined by the active JSON protocol profile (named command, text frame, or raw bytes).
                case PipeActions.SendProtocolCommand:
                {
                    var protoReq = CorePipeJson.ReadPayload<ProtocolCommandRequestDto>(request)
                        ?? throw new ArgumentException("Missing SendProtocolCommand payload.");
                    if (string.IsNullOrWhiteSpace(protoReq.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        protoReq.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendProtocolCommandAsync(protoReq, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, protoReq.SerialNumber);
                }

                // Return metadata + full JSON of the currently active protocol profile.
                case PipeActions.GetActiveProtocol:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, _coordinator.GetActiveProtocolInfo(includeJson: true));

                // List all built-in and custom protocol profiles found on disk.
                case PipeActions.ListProtocols:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, _coordinator.ListAvailableProtocols());

                // Hot-swap to a different JSON protocol profile at runtime.
                case PipeActions.LoadProtocol:
                {
                    var loadReq = CorePipeJson.ReadPayload<LoadProtocolRequestDto>(request)
                        ?? throw new ArgumentException("Missing LoadProtocol payload.");
                    var loaded = await _coordinator.LoadProtocolAsync(loadReq, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, loaded);
                }

                // Query historical UART records persisted in SQLite.
                case PipeActions.GetStoredUartData:
                {
                    var query = CorePipeJson.ReadPayload<StoredUartQueryDto>(request) ?? new StoredUartQueryDto();
                    var records = await _persistence.QueryUartDataAsync(query, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, records, query.SerialNumber);
                }

                // Query historical BLE advertisement records persisted in SQLite.
                case PipeActions.GetStoredBleData:
                {
                    var query = CorePipeJson.ReadPayload<StoredBleQueryDto>(request) ?? new StoredBleQueryDto();
                    var records = await _persistence.QueryBleDataAsync(query, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, records);
                }

                // Return the latest Android HTTP/UDP sync server status.
                case PipeActions.GetSyncStatus:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, _androidSync.GetStatus());

                // Unrecognized action name: return an explicit error envelope.
                default:
                    return CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Unknown action '{request.Action}'.");
            }
        }
        catch (Exception ex)
        {
            // Catch any command execution failure and return its message to the requesting UI client.
            _logger.LogWarning(ex, "Pipe request '{Action}' from client {ClientId} failed.", request.Action, clientId);
            return CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, ex.Message, request.SerialNumber);
        }
    }

    /// <summary>
    /// Processes a single incoming client message asynchronously and sends the JSON response back to that client.
    /// </summary>
    private async Task HandleClientMessageAsync(string clientId, string message)
    {
        try
        {
            var token = _pushCts?.Token ?? CancellationToken.None;
            string responseJson = await ProcessRequestJsonAsync(clientId, message, token).ConfigureAwait(false);
            await _pipeServer.SendMessage(responseJson, clientId).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected during service shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unhandled failure while responding to pipe client {ClientId}.", clientId);
        }
    }

    /// <summary>
    /// Collects live metrics from all CoreService subsystems into a <see cref="CoreServiceStatusDto"/> snapshot.
    /// </summary>
    private CoreServiceStatusDto BuildServiceStatus() => new()
    {
        ServiceName = "DataGathering.CoreService",
        Version = typeof(PipeGatewayService).Assembly.GetName().Version?.ToString() ?? "1.0.0",
        StartedAtUtc = _startedAtUtc,
        ConnectedDongleCount = _coordinator.ConnectedDongleCount,
        StreamingDongleCount = _coordinator.StreamingDongleCount,
        ConnectedPipeClients = _pipeServer.ConnectedClientCount,
        PendingStorageWrites = _persistence.PendingWrites,
        TotalPersistedUartRecords = _persistence.TotalPersistedRecords,
        AndroidSync = _androidSync.GetStatus()
    };

    /// <summary>
    /// Event handler: forwards decoded received packets to pipe clients subscribed to the packet's dongle.
    /// </summary>
    private void OnEsp3PacketReceived(Esp3PacketDto packet)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.Esp3PacketReceived, packet, packet.SerialNumber);
        EnqueueToSubscribers(packet.SerialNumber, json, requireRawOptIn: false);
    }

    /// <summary>
    /// Event handler: forwards transmitted packets to pipe clients subscribed to the target dongle.
    /// </summary>
    private void OnEsp3PacketSent(Esp3PacketDto packet)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.Esp3PacketSent, packet, packet.SerialNumber);
        EnqueueToSubscribers(packet.SerialNumber, json, requireRawOptIn: false);
    }

    /// <summary>
    /// Event handler: forwards raw UART byte chunks only to subscribers that explicitly enabled <c>IncludeRawBytes</c>.
    /// </summary>
    private void OnRawDataReceived(RawUartDataDto raw)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.RawDataReceived, raw, raw.SerialNumber);
        EnqueueToSubscribers(raw.SerialNumber, json, requireRawOptIn: true);
    }

    /// <summary>Event handler: broadcasts a dongle-connected notification to all connected pipe clients.</summary>
    private void OnDeviceConnected(DongleInfoDto dongle)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.DeviceConnected, dongle, dongle.SerialNumber);
        EnqueueToAllClients(json);
    }

    /// <summary>Event handler: broadcasts a dongle-disconnected notification to all connected pipe clients.</summary>
    private void OnDeviceDisconnected(string serial)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.DeviceDisconnected, new { serialNumber = serial }, serial);
        EnqueueToAllClients(json);
    }

    /// <summary>Event handler: broadcasts a dongle start/stop status change to all connected pipe clients.</summary>
    private void OnDeviceStatusChanged(DongleInfoDto dongle)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.DeviceStatusChanged, dongle, dongle.SerialNumber);
        EnqueueToAllClients(json);
    }

    /// <summary>Event handler: broadcasts a dongle communication error to all connected pipe clients.</summary>
    private void OnDeviceError(string serial, string error)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.DeviceError, new { serialNumber = serial, error }, serial);
        EnqueueToAllClients(json);
    }

    /// <summary>Event handler: broadcasts updated Android HTTP sync status to all connected pipe clients.</summary>
    private void OnAndroidSyncUpdated(AndroidSyncStatusDto status)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.AndroidSyncUpdated, status);
        EnqueueToAllClients(json);
    }

    /// <summary>Event handler: broadcasts runtime protocol profile switches to all connected pipe clients.</summary>
    private void OnProtocolChanged(ProtocolProfileInfoDto protocol)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.ProtocolChanged, protocol);
        EnqueueToAllClients(json);
    }

    /// <summary>Event handler: broadcasts newly received BLE advertisements (from Android sync or local Windows radio) to all pipe clients.</summary>
    private void OnBleAdvertisementsReceived(IReadOnlyList<BleAdvertisementDto> advertisements)
    {
        if (advertisements.Count == 0)
            return;

        string json = CorePipeJson.CreateEvent(PipeActions.BleAdvertisementsReceived, advertisements);
        EnqueueToAllClients(json);
    }

    /// <summary>
    /// Enqueues a serialized event JSON string into <see cref="_pushChannel"/> for every client
    /// whose subscription matches <paramref name="serial"/> (and raw-byte opt-in if required).
    /// Non-blocking so hardware RX threads return immediately.
    /// </summary>
    private void EnqueueToSubscribers(string serial, string json, bool requireRawOptIn)
    {
        if (!_started || _subscriptions.IsEmpty) return;

        foreach (var (clientId, sub) in _subscriptions)
        {
            bool match;
            // Lock briefly per client to check its filter flags consistently.
            lock (sub.Sync)
            {
                match = (!requireRawOptIn || sub.IncludeRawBytes) &&
                        (sub.SubscribeAll || sub.Serials.Contains(serial));
            }

            // TryWrite never blocks; if a client falls >10,000 events behind, Channel drops the oldest entry.
            if (match)
                _pushChannel.Writer.TryWrite(new OutboundPush(clientId, json));
        }
    }

    /// <summary>
    /// Enqueues a global broadcast event JSON string into <see cref="_pushChannel"/> for every connected client.
    /// </summary>
    private void EnqueueToAllClients(string json)
    {
        if (!_started || _subscriptions.IsEmpty) return;

        foreach (var clientId in _subscriptions.Keys)
            _pushChannel.Writer.TryWrite(new OutboundPush(clientId, json));
    }

    /// <summary>
    /// Single background consumer task that reads queued <see cref="OutboundPush"/> items and writes them
    /// sequentially to <see cref="PipeServer"/> until shutdown cancellation.
    /// </summary>
    private async Task DrainPushQueueAsync(CancellationToken cancellationToken)
    {
        try
        {
            // "await foreach" asynchronously yields each queued push item without polling or busy-waiting.
            await foreach (var push in _pushChannel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await _pipeServer.SendMessage(push.JsonMessage, push.ClientId).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Unsubscribes all subsystem event handlers, stops the pipe gateway, and disposes the underlying <see cref="PipeServer"/>.
    /// </summary>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous disposal.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        // Unhook every event handler first so no late callbacks arrive during teardown.
        _pipeServer.ClientConnectedEvent -= OnClientConnected;
        _pipeServer.ClientDisconnectedEvent -= OnClientDisconnected;
        _pipeServer.MessageReceivedEvent -= OnMessageReceived;

        _coordinator.Esp3PacketReceived -= OnEsp3PacketReceived;
        _coordinator.Esp3PacketSent -= OnEsp3PacketSent;
        _coordinator.RawDataReceived -= OnRawDataReceived;
        _coordinator.DeviceConnected -= OnDeviceConnected;
        _coordinator.DeviceDisconnected -= OnDeviceDisconnected;
        _coordinator.DeviceStatusChanged -= OnDeviceStatusChanged;
        _coordinator.DeviceError -= OnDeviceError;
        _coordinator.ProtocolChanged -= OnProtocolChanged;

        _androidSync.SyncUpdated -= OnAndroidSyncUpdated;
        _androidSync.AdvertisementsReceived -= OnBleAdvertisementsReceived;
        if (_localBleObserver is not null)
            _localBleObserver.AdvertisementsReceived -= OnBleAdvertisementsReceived;

        await StopAsync().ConfigureAwait(false);
        _pipeServer.Dispose();
    }
}

