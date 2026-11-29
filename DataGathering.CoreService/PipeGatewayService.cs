using System.Collections.Concurrent;
using System.Threading.Channels;
using DataGathering.Pipes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DataGathering.CoreService;

/// <summary>
/// High-performance NamedPipe IPC gateway bridging WPF clients to MultiDongleCoordinator, SQLite storage, and Android sync.
/// Uses lock-free outbound push queuing so slow UI clients never stall FTDI UART RX threads.
/// </summary>
public sealed class PipeGatewayService : IAsyncDisposable
{
    private sealed class ClientSubscription
    {
        public readonly object Sync = new();
        public readonly HashSet<string> Serials = new(StringComparer.OrdinalIgnoreCase);
        public bool SubscribeAll;
        public bool IncludeRawBytes;

        public bool Matches(string serial)
        {
            lock (Sync)
            {
                return SubscribeAll || Serials.Contains(serial);
            }
        }
    }

    private readonly record struct OutboundPush(string ClientId, string JsonMessage);

    private readonly PipeServer _pipeServer;
    private readonly MultiDongleCoordinator _coordinator;
    private readonly UartDataPersistenceService _persistence;
    private readonly AndroidSyncHostedService _androidSync;
    private readonly LocalBleObserverHostedService? _localBleObserver;
    private readonly ILogger<PipeGatewayService> _logger;
    private readonly DateTime _startedAtUtc = DateTime.UtcNow;

    private readonly ConcurrentDictionary<string, ClientSubscription> _subscriptions = new();
    private readonly Channel<OutboundPush> _pushChannel;
    private CancellationTokenSource? _pushCts;
    private Task? _pushWorkerTask;
    private bool _started;
    private bool _disposed;

    public int ConnectedClientCount => _pipeServer.ConnectedClientCount;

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

        string pipeName = string.IsNullOrWhiteSpace(options.Value.PipeName)
            ? PipeServerNames.PipeName
            : options.Value.PipeName;

        _pipeServer = new PipeServer(pipeName, loggerFactory.CreateLogger<PipeServer>(), loggerFactory);
        _pushChannel = Channel.CreateBounded<OutboundPush>(new BoundedChannelOptions(10_000)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        WireEvents();
    }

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

    public async Task StopAsync()
    {
        if (!_started) return;
        _started = false;

        _pipeServer.Stop();
        _pushChannel.Writer.TryComplete();
        _pushCts?.Cancel();

        if (_pushWorkerTask is not null)
        {
            try { await _pushWorkerTask.ConfigureAwait(false); } catch { }
            _pushWorkerTask = null;
        }

        _pushCts?.Dispose();
        _pushCts = null;
        _subscriptions.Clear();
    }

    private void OnClientConnected(object? sender, ClientConnectedEventArgs e)
    {
        _subscriptions[e.ClientId] = new ClientSubscription();
        _logger.LogInformation("WPF/Pipe client connected: {ClientId}", e.ClientId);
    }

    private void OnClientDisconnected(object? sender, ClientDisconnectedEventArgs e)
    {
        _subscriptions.TryRemove(e.ClientId, out _);
        _logger.LogInformation("WPF/Pipe client disconnected: {ClientId}", e.ClientId);
    }

    private void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
    {
        _ = Task.Run(() => HandleClientMessageAsync(e.ClientID, e.Message));
    }

    internal async Task<string> ProcessRequestJsonAsync(string clientId, string rawJson, CancellationToken cancellationToken = default)
    {
        PipeEnvelope? request;
        try
        {
            request = CorePipeJson.DeserializeEnvelope(rawJson);
        }
        catch (Exception ex)
        {
            return CorePipeJson.CreateErrorResponse("parse_error", null, $"Invalid JSON request: {ex.Message}");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Action))
            return CorePipeJson.CreateErrorResponse("unknown", request?.CorrelationId, "Missing action.");

        try
        {
            switch (request.Action.ToLowerInvariant())
            {
                case PipeActions.Ping:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { pong = true, utc = DateTime.UtcNow });

                case PipeActions.GetStatus:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, BuildServiceStatus());

                case PipeActions.GetDevices:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, _coordinator.GetDevices());

                case PipeActions.ScanDevices:
                    var discovered = await _coordinator.ScanAndConnectAllAsync(cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, discovered);

                case PipeActions.ConnectDevice:
                {
                    string serial = request.SerialNumber ?? string.Empty;
                    var connected = await _coordinator.ConnectDeviceAsync(serial, cancellationToken).ConfigureAwait(false);
                    if (connected is null)
                        return CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Unable to connect EnOcean device '{serial}'.", serial);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, connected, serial);
                }

                case PipeActions.DisconnectDevice:
                {
                    string serial = request.SerialNumber ?? string.Empty;
                    bool ok = _coordinator.DisconnectDevice(serial);
                    return ok
                        ? CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { disconnected = true }, serial)
                        : CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Device '{serial}' is not connected.", serial);
                }

                case PipeActions.StartDevice:
                {
                    string serial = request.SerialNumber ?? string.Empty;
                    bool ok = _coordinator.StartDevice(serial);
                    return ok
                        ? CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { started = true }, serial)
                        : CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Device '{serial}' could not be started.", serial);
                }

                case PipeActions.StopDevice:
                {
                    string serial = request.SerialNumber ?? string.Empty;
                    bool ok = _coordinator.StopDevice(serial);
                    return ok
                        ? CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, new { stopped = true }, serial)
                        : CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Device '{serial}' could not be stopped.", serial);
                }

                case PipeActions.Subscribe:
                {
                    var subReq = CorePipeJson.ReadPayload<SubscriptionRequestDto>(request) ?? new SubscriptionRequestDto();
                    var sub = _subscriptions.GetOrAdd(clientId, _ => new ClientSubscription());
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

                case PipeActions.Unsubscribe:
                {
                    var subReq = CorePipeJson.ReadPayload<SubscriptionRequestDto>(request);
                    if (_subscriptions.TryGetValue(clientId, out var sub))
                    {
                        lock (sub.Sync)
                        {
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

                case PipeActions.SendEsp3:
                {
                    var sendReq = CorePipeJson.ReadPayload<SendEsp3RequestDto>(request)
                        ?? throw new ArgumentException("Missing SendEsp3 payload.");
                    if (string.IsNullOrWhiteSpace(sendReq.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        sendReq.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendEsp3Async(sendReq, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, sendReq.SerialNumber);
                }

                case PipeActions.SendCommonCommand:
                {
                    var cmdReq = CorePipeJson.ReadPayload<CommonCommandRequestDto>(request)
                        ?? throw new ArgumentException("Missing SendCommonCommand payload.");
                    if (string.IsNullOrWhiteSpace(cmdReq.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        cmdReq.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendCommonCommandAsync(cmdReq, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, cmdReq.SerialNumber);
                }

                case PipeActions.SendRadioErp1:
                {
                    var erp1Req = CorePipeJson.ReadPayload<RadioErp1RequestDto>(request)
                        ?? throw new ArgumentException("Missing SendRadioErp1 payload.");
                    if (string.IsNullOrWhiteSpace(erp1Req.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        erp1Req.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendRadioErp1Async(erp1Req, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, erp1Req.SerialNumber);
                }

                case PipeActions.SendRadioErp2:
                {
                    var erp2Req = CorePipeJson.ReadPayload<RadioErp2RequestDto>(request)
                        ?? throw new ArgumentException("Missing SendRadioErp2 payload.");
                    if (string.IsNullOrWhiteSpace(erp2Req.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        erp2Req.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendRadioErp2Async(erp2Req, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, erp2Req.SerialNumber);
                }

                case PipeActions.SendProtocolCommand:
                {
                    var protoReq = CorePipeJson.ReadPayload<ProtocolCommandRequestDto>(request)
                        ?? throw new ArgumentException("Missing SendProtocolCommand payload.");
                    if (string.IsNullOrWhiteSpace(protoReq.SerialNumber) && !string.IsNullOrWhiteSpace(request.SerialNumber))
                        protoReq.SerialNumber = request.SerialNumber;

                    var response = await _coordinator.SendProtocolCommandAsync(protoReq, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, response, protoReq.SerialNumber);
                }

                case PipeActions.GetActiveProtocol:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, _coordinator.GetActiveProtocolInfo(includeJson: true));

                case PipeActions.ListProtocols:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, _coordinator.ListAvailableProtocols());

                case PipeActions.LoadProtocol:
                {
                    var loadReq = CorePipeJson.ReadPayload<LoadProtocolRequestDto>(request)
                        ?? throw new ArgumentException("Missing LoadProtocol payload.");
                    var loaded = await _coordinator.LoadProtocolAsync(loadReq, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, loaded);
                }

                case PipeActions.GetStoredUartData:
                {
                    var query = CorePipeJson.ReadPayload<StoredUartQueryDto>(request) ?? new StoredUartQueryDto();
                    var records = await _persistence.QueryUartDataAsync(query, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, records, query.SerialNumber);
                }

                case PipeActions.GetStoredBleData:
                {
                    var query = CorePipeJson.ReadPayload<StoredBleQueryDto>(request) ?? new StoredBleQueryDto();
                    var records = await _persistence.QueryBleDataAsync(query, cancellationToken).ConfigureAwait(false);
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, records);
                }

                case PipeActions.GetSyncStatus:
                    return CorePipeJson.CreateSuccessResponse(request.Action, request.CorrelationId, _androidSync.GetStatus());

                default:
                    return CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, $"Unknown action '{request.Action}'.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pipe request '{Action}' from client {ClientId} failed.", request.Action, clientId);
            return CorePipeJson.CreateErrorResponse(request.Action, request.CorrelationId, ex.Message, request.SerialNumber);
        }
    }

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
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unhandled failure while responding to pipe client {ClientId}.", clientId);
        }
    }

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

    private void OnEsp3PacketReceived(Esp3PacketDto packet)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.Esp3PacketReceived, packet, packet.SerialNumber);
        EnqueueToSubscribers(packet.SerialNumber, json, requireRawOptIn: false);
    }

    private void OnEsp3PacketSent(Esp3PacketDto packet)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.Esp3PacketSent, packet, packet.SerialNumber);
        EnqueueToSubscribers(packet.SerialNumber, json, requireRawOptIn: false);
    }

    private void OnRawDataReceived(RawUartDataDto raw)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.RawDataReceived, raw, raw.SerialNumber);
        EnqueueToSubscribers(raw.SerialNumber, json, requireRawOptIn: true);
    }

    private void OnDeviceConnected(DongleInfoDto dongle)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.DeviceConnected, dongle, dongle.SerialNumber);
        EnqueueToAllClients(json);
    }

    private void OnDeviceDisconnected(string serial)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.DeviceDisconnected, new { serialNumber = serial }, serial);
        EnqueueToAllClients(json);
    }

    private void OnDeviceStatusChanged(DongleInfoDto dongle)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.DeviceStatusChanged, dongle, dongle.SerialNumber);
        EnqueueToAllClients(json);
    }

    private void OnDeviceError(string serial, string error)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.DeviceError, new { serialNumber = serial, error }, serial);
        EnqueueToAllClients(json);
    }

    private void OnAndroidSyncUpdated(AndroidSyncStatusDto status)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.AndroidSyncUpdated, status);
        EnqueueToAllClients(json);
    }

    private void OnProtocolChanged(ProtocolProfileInfoDto protocol)
    {
        string json = CorePipeJson.CreateEvent(PipeActions.ProtocolChanged, protocol);
        EnqueueToAllClients(json);
    }

    private void OnBleAdvertisementsReceived(IReadOnlyList<BleAdvertisementDto> advertisements)
    {
        if (advertisements.Count == 0)
            return;

        string json = CorePipeJson.CreateEvent(PipeActions.BleAdvertisementsReceived, advertisements);
        EnqueueToAllClients(json);
    }

    private void EnqueueToSubscribers(string serial, string json, bool requireRawOptIn)
    {
        if (!_started || _subscriptions.IsEmpty) return;

        foreach (var (clientId, sub) in _subscriptions)
        {
            bool match;
            lock (sub.Sync)
            {
                match = (!requireRawOptIn || sub.IncludeRawBytes) &&
                        (sub.SubscribeAll || sub.Serials.Contains(serial));
            }

            if (match)
                _pushChannel.Writer.TryWrite(new OutboundPush(clientId, json));
        }
    }

    private void EnqueueToAllClients(string json)
    {
        if (!_started || _subscriptions.IsEmpty) return;

        foreach (var clientId in _subscriptions.Keys)
            _pushChannel.Writer.TryWrite(new OutboundPush(clientId, json));
    }

    private async Task DrainPushQueueAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var push in _pushChannel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await _pipeServer.SendMessage(push.JsonMessage, push.ClientId).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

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

