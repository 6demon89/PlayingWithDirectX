// ============================================================================
// File: CoreServicePipeClient.cs
// Role: Concrete Named Pipe RPC + push-event client (`CoreServicePipeClient`)
//       implementing ICoreServiceClient for the WPF desktop UI and tools.
//
// How Named Pipes IPC works in this solution:
//   PipeClient is like a raw walkie-talkie moving plain UTF-8 text strings
//   back and forth over a Windows Named Pipe. CoreServicePipeClient sits on
//   top of PipeClient like a receptionist with a numbered ticket book: every
//   outgoing request gets a unique GUID "CorrelationId" (ticket number) and a
//   TaskCompletionSource stored in a thread-safe ConcurrentDictionary; when a
//   JSON PipeEnvelope arrives back with the same CorrelationId, the waiting
//   Task wakes up with the result. Messages without a matching CorrelationId
//   are treated as unsolicited push events from CoreService and dispatched to
//   the matching C# event.
//
// C# keywords used in this file:
//   `public sealed class` (visible everywhere, cannot be subclassed),
//   `: ICoreServiceClient` (implements the client contract), `readonly`
//   (assigned once at construction), `async`/`await` (non-blocking I/O),
//   nullable `?` (value can be null), and `=>` (expression-bodied member).
// ============================================================================

using System.Collections.Concurrent;

namespace DataGathering.Pipes;

/// <summary>
/// Concrete implementation of <see cref="ICoreServiceClient"/> that sends correlated JSON
/// requests over <see cref="PipeClient"/> and dispatches unsolicited server push events.
/// <c>sealed</c> prevents subclassing.
/// </summary>
public sealed class CoreServicePipeClient : ICoreServiceClient
{
    /// <summary>Underlying low-level pipe client handling raw UTF-8 stream reads/writes.</summary>
    private readonly PipeClient _pipeClient;

    /// <summary>Default timeout applied when waiting for CoreService to reply to a request.</summary>
    private readonly TimeSpan _defaultRequestTimeout;

    /// <summary>
    /// Maps each in-flight request's <c>CorrelationId</c> to a <see cref="TaskCompletionSource{TResult}"/>
    /// (an object that lets one thread manually complete a <see cref="Task{TResult}"/> when the matching
    /// reply arrives on the pipe reader thread).
    /// </summary>
    private readonly ConcurrentDictionary<string, TaskCompletionSource<PipeEnvelope>> _pending = new();

    /// <summary>Guard flag preventing use after disposal and double-disposal.</summary>
    private bool _disposed;

    /// <summary>
    /// Gets whether the underlying <see cref="PipeClient"/> is currently connected.
    /// Uses an expression-bodied property (<c>=&gt;</c>).
    /// </summary>
    public bool IsConnected => _pipeClient.IsConnected;

    /// <inheritdoc/>
    public event Action<Esp3PacketDto>? Esp3PacketReceived;

    /// <inheritdoc/>
    public event Action<Esp3PacketDto>? Esp3PacketSent;

    /// <inheritdoc/>
    public event Action<RawUartDataDto>? RawDataReceived;

    /// <inheritdoc/>
    public event Action<DongleInfoDto>? DeviceConnected;

    /// <inheritdoc/>
    public event Action<string>? DeviceDisconnected;

    /// <inheritdoc/>
    public event Action<DongleInfoDto>? DeviceStatusChanged;

    /// <inheritdoc/>
    public event Action<string, string>? DeviceError;

    /// <inheritdoc/>
    public event Action<AndroidSyncStatusDto>? AndroidSyncUpdated;

    /// <inheritdoc/>
    public event Action<ProtocolProfileInfoDto>? ProtocolChanged;

    /// <inheritdoc/>
    public event Action<IReadOnlyList<BleAdvertisementDto>>? BleAdvertisementsReceived;

    /// <inheritdoc/>
    public event Action? Disconnected;

    /// <summary>
    /// Initializes a new <see cref="CoreServicePipeClient"/> and wires up incoming message and disconnect handlers.
    /// </summary>
    /// <param name="pipeName">
    /// Optional custom Named Pipe name; defaults to <see cref="PipeServerNames.PipeName"/> if <c>null</c> or blank.
    /// </param>
    /// <param name="defaultRequestTimeout">
    /// Optional per-request reply timeout; defaults to 5 seconds if <c>null</c>.
    /// </param>
    public CoreServicePipeClient(string? pipeName = null, TimeSpan? defaultRequestTimeout = null)
    {
        // Choose the default pipe name if none was supplied, and pick 5 seconds as the default request timeout (??).
        _pipeClient = new PipeClient(string.IsNullOrWhiteSpace(pipeName) ? PipeServerNames.PipeName : pipeName);
        _defaultRequestTimeout = defaultRequestTimeout ?? TimeSpan.FromSeconds(5);

        // Subscribe to raw pipe messages and disconnect notifications so we can route replies and events.
        _pipeClient.MessageReceivedEvent += OnMessageReceived;
        _pipeClient.DisconnectedEvent += OnPipeDisconnected;
    }

    /// <inheritdoc/>
    public Task ConnectAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        // Fail fast if disposed; otherwise delegate async connection (defaulting timeout to 5 seconds) to PipeClient.
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _pipeClient.ConnectAsync(timeout ?? TimeSpan.FromSeconds(5), cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        // Send a "ping" request with no payload and return whether CoreService reported Success = true.
        var resp = await SendRequestAsync<object>(PipeActions.Ping, null, null, cancellationToken).ConfigureAwait(false);
        return resp.Success;
    }

    /// <inheritdoc/>
    public async Task<CoreServiceStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        // Request service status and deserialize the payload (falling back to an empty DTO if payload is null).
        var resp = await SendRequestAsync<object>(PipeActions.GetStatus, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<CoreServiceStatusDto>(resp) ?? new CoreServiceStatusDto();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<DongleInfoDto>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        // Request the list of known dongles and deserialize as List<DongleInfoDto>.
        var resp = await SendRequestAsync<object>(PipeActions.GetDevices, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<DongleInfoDto>>(resp) ?? new List<DongleInfoDto>();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<DongleInfoDto>> ScanDevicesAsync(CancellationToken cancellationToken = default)
    {
        // Trigger a fresh USB/FTDI scan in CoreService and return the resulting dongle list.
        var resp = await SendRequestAsync<object>(PipeActions.ScanDevices, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<DongleInfoDto>>(resp) ?? new List<DongleInfoDto>();
    }

    /// <inheritdoc/>
    public async Task<DongleInfoDto> ConnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default)
    {
        // Ask CoreService to open the specified dongle; throw if the reply lacked device metadata.
        var resp = await SendRequestAsync<object>(PipeActions.ConnectDevice, null, serialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<DongleInfoDto>(resp)
            ?? throw new InvalidOperationException("Core service returned empty device info.");
    }

    /// <inheritdoc/>
    public async Task DisconnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default)
    {
        // Send a disconnect command targeting the given dongle serial number.
        await SendRequestAsync<object>(PipeActions.DisconnectDevice, null, serialNumber, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task StartDeviceAsync(string serialNumber, CancellationToken cancellationToken = default)
    {
        // Send a start-streaming command targeting the given dongle serial number.
        await SendRequestAsync<object>(PipeActions.StartDevice, null, serialNumber, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task StopDeviceAsync(string serialNumber, CancellationToken cancellationToken = default)
    {
        // Send a stop-streaming command targeting the given dongle serial number.
        await SendRequestAsync<object>(PipeActions.StopDevice, null, serialNumber, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task SubscribeAsync(string[]? serialNumbers = null, bool includeRawBytes = false, CancellationToken cancellationToken = default)
    {
        // Pattern matching `is { Length: > 0 }` checks non-null and non-empty in one expression;
        // if no specific serial numbers were provided, subscribe to all dongles using "*".
        var req = new SubscriptionRequestDto
        {
            SerialNumbers = serialNumbers is { Length: > 0 } ? serialNumbers : new[] { PipeActions.AllDonglesWildcard },
            IncludeRawBytes = includeRawBytes
        };
        await SendRequestAsync(PipeActions.Subscribe, req, null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task UnsubscribeAsync(string[]? serialNumbers = null, CancellationToken cancellationToken = default)
    {
        // Default to wildcard "*" if serialNumbers is null, then ask CoreService to stop forwarding those events.
        var req = new SubscriptionRequestDto
        {
            SerialNumbers = serialNumbers ?? new[] { PipeActions.AllDonglesWildcard }
        };
        await SendRequestAsync(PipeActions.Unsubscribe, req, null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<Esp3PacketDto?> SendEsp3Async(SendEsp3RequestDto request, CancellationToken cancellationToken = default)
    {
        // Validate non-null request, send it with the dongle's SerialNumber, and decode any returned Esp3PacketDto.
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendEsp3, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    /// <inheritdoc/>
    public async Task<Esp3PacketDto?> SendCommonCommandAsync(CommonCommandRequestDto request, CancellationToken cancellationToken = default)
    {
        // Validate non-null request, send the ESP3 common command, and decode any response packet.
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendCommonCommand, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    /// <inheritdoc/>
    public async Task<Esp3PacketDto?> SendRadioErp1Async(RadioErp1RequestDto request, CancellationToken cancellationToken = default)
    {
        // Validate non-null request, send the ERP1 radio telegram, and decode any response packet.
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendRadioErp1, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    /// <inheritdoc/>
    public async Task<Esp3PacketDto?> SendRadioErp2Async(RadioErp2RequestDto request, CancellationToken cancellationToken = default)
    {
        // Validate non-null request, send the ERP2 radio telegram, and decode any response packet.
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendRadioErp2, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    /// <inheritdoc/>
    public async Task<Esp3PacketDto?> SendProtocolCommandAsync(ProtocolCommandRequestDto request, CancellationToken cancellationToken = default)
    {
        // Validate non-null request, send the protocol-profile command, and decode any response packet.
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendProtocolCommand, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    /// <inheritdoc/>
    public async Task<ProtocolProfileInfoDto> GetActiveProtocolAsync(CancellationToken cancellationToken = default)
    {
        // Query CoreService for the currently active protocol profile metadata.
        var resp = await SendRequestAsync<object>(PipeActions.GetActiveProtocol, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<ProtocolProfileInfoDto>(resp) ?? new ProtocolProfileInfoDto();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProtocolProfileInfoDto>> ListProtocolsAsync(CancellationToken cancellationToken = default)
    {
        // Query CoreService for all available protocol profiles.
        var resp = await SendRequestAsync<object>(PipeActions.ListProtocols, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<ProtocolProfileInfoDto>>(resp) ?? new List<ProtocolProfileInfoDto>();
    }

    /// <inheritdoc/>
    public async Task<ProtocolProfileInfoDto> LoadProtocolAsync(LoadProtocolRequestDto request, CancellationToken cancellationToken = default)
    {
        // Validate non-null request, send LoadProtocol, and throw if CoreService returns no profile info.
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.LoadProtocol, request, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<ProtocolProfileInfoDto>(resp)
            ?? throw new InvalidOperationException("Core service returned empty protocol info.");
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<StoredUartRecordDto>> GetStoredUartDataAsync(StoredUartQueryDto? query = null, CancellationToken cancellationToken = default)
    {
        // Use a default query if none was passed; query?.SerialNumber safely passes null when query is null.
        var resp = await SendRequestAsync(PipeActions.GetStoredUartData, query ?? new StoredUartQueryDto(), query?.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<StoredUartRecordDto>>(resp) ?? new List<StoredUartRecordDto>();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<BleAdvertisementDto>> GetStoredBleDataAsync(StoredBleQueryDto? query = null, CancellationToken cancellationToken = default)
    {
        // Query persisted BLE advertisements using either the provided filter or a default StoredBleQueryDto.
        var resp = await SendRequestAsync(PipeActions.GetStoredBleData, query ?? new StoredBleQueryDto(), null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<BleAdvertisementDto>>(resp) ?? new List<BleAdvertisementDto>();
    }

    /// <inheritdoc/>
    public async Task<AndroidSyncStatusDto> GetSyncStatusAsync(CancellationToken cancellationToken = default)
    {
        // Query CoreService for the Android companion LAN sync status snapshot.
        var resp = await SendRequestAsync<object>(PipeActions.GetSyncStatus, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<AndroidSyncStatusDto>(resp) ?? new AndroidSyncStatusDto();
    }

    /// <summary>
    /// Core request/response engine: wraps <paramref name="payload"/> in a <see cref="PipeEnvelope"/>
    /// with a unique correlation ID, registers a <see cref="TaskCompletionSource{TResult}"/> waiter,
    /// sends the JSON over the pipe, and awaits the matching response (with timeout and cancellation).
    /// </summary>
    /// <typeparam name="T">The DTO type of the outgoing request payload.</typeparam>
    /// <param name="action">The action constant from <see cref="PipeActions"/>.</param>
    /// <param name="payload">Optional request DTO.</param>
    /// <param name="serialNumber">Optional target dongle serial number.</param>
    /// <param name="cancellationToken">Token allowing the caller to cancel waiting for the reply.</param>
    /// <returns>The matching response <see cref="PipeEnvelope"/> when <c>Success == true</c>.</returns>
    private async Task<PipeEnvelope> SendRequestAsync<T>(
        string action,
        T? payload,
        string? serialNumber,
        CancellationToken cancellationToken)
    {
        // Guard clause: prevent sending after this client has been disposed.
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Create a unique 32-char hex correlation ID ("N" format) and a TaskCompletionSource so the
        // pipe reader thread can later wake up this async method without blocking any thread while waiting.
        // RunContinuationsAsynchronously prevents the pipe reader thread from executing caller continuations inline.
        string correlationId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<PipeEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[correlationId] = tcs;

        try
        {
            // Serialize the request envelope to JSON and write it to the Named Pipe.
            string json = CorePipeJson.CreateRequest(action, correlationId, payload, serialNumber);
            await _pipeClient.SendMessage(json).ConfigureAwait(false);

            // Link the caller's CancellationToken with our per-request timeout so whichever fires first cancels/times out tcs.
            // `using var` automatically disposes these objects when leaving the try block.
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_defaultRequestTimeout);

            // Register a callback lambda (=>) that fires if the caller cancels or the timeout expires.
            using var reg = timeoutCts.Token.Register(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                    tcs.TrySetCanceled(cancellationToken);
                else
                    tcs.TrySetException(new TimeoutException($"Timed out waiting for CoreService response to '{action}'."));
            });

            // Asynchronously wait until OnMessageReceived completes tcs (or timeout/disconnect fires).
            var response = await tcs.Task.ConfigureAwait(false);
            // If CoreService returned Success = false, convert its error message into an exception for the caller.
            if (!response.Success)
                throw new InvalidOperationException(response.Error ?? $"CoreService request '{action}' failed.");

            return response;
        }
        finally
        {
            // Always clean up the pending dictionary entry so timed-out/canceled requests never leak memory.
            _pending.TryRemove(correlationId, out _);
        }
    }

    /// <summary>
    /// Handles every raw JSON message arriving from <see cref="PipeClient"/>: parses the envelope,
    /// wakes any matching pending request by <c>CorrelationId</c>, or dispatches it as a push event.
    /// </summary>
    /// <param name="sender">The underlying <see cref="PipeClient"/>.</param>
    /// <param name="e">Event arguments containing the decoded JSON message string.</param>
    private void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
    {
        PipeEnvelope? env;
        try
        {
            // Parse the incoming JSON text into a PipeEnvelope.
            env = CorePipeJson.DeserializeEnvelope(e.Message);
        }
        catch
        {
            // Ignore malformed JSON messages rather than crashing the pipe reader thread.
            return;
        }

        // Ignore blank/null envelopes.
        if (env is null) return;

        // If this envelope carries a CorrelationId matching an in-flight request, resolve its TaskCompletionSource and return.
        if (!string.IsNullOrEmpty(env.CorrelationId) &&
            _pending.TryRemove(env.CorrelationId, out var tcs))
        {
            tcs.TrySetResult(env);
            return;
        }

        // Otherwise, it is an unsolicited push event from CoreService; route it to the appropriate C# event.
        DispatchPushEvent(env);
    }

    /// <summary>
    /// Routes an unsolicited push-event <see cref="PipeEnvelope"/> to the corresponding public C# event
    /// based on <see cref="PipeEnvelope.Action"/>.
    /// </summary>
    /// <param name="env">The parsed push-event envelope.</param>
    private void DispatchPushEvent(PipeEnvelope env)
    {
        // Normalize action name to lowercase and match against PipeActions constants.
        switch (env.Action.ToLowerInvariant())
        {
            case PipeActions.Esp3PacketReceived:
                // `is { } rxPkt` pattern matches any non-null value and binds it to rxPkt; ?.Invoke fires only if subscribed.
                if (CorePipeJson.ReadPayload<Esp3PacketDto>(env) is { } rxPkt)
                    Esp3PacketReceived?.Invoke(rxPkt);
                break;

            case PipeActions.Esp3PacketSent:
                if (CorePipeJson.ReadPayload<Esp3PacketDto>(env) is { } txPkt)
                    Esp3PacketSent?.Invoke(txPkt);
                break;

            case PipeActions.RawDataReceived:
                if (CorePipeJson.ReadPayload<RawUartDataDto>(env) is { } raw)
                    RawDataReceived?.Invoke(raw);
                break;

            case PipeActions.DeviceConnected:
                if (CorePipeJson.ReadPayload<DongleInfoDto>(env) is { } connected)
                    DeviceConnected?.Invoke(connected);
                break;

            case PipeActions.DeviceDisconnected:
                if (!string.IsNullOrEmpty(env.SerialNumber))
                    DeviceDisconnected?.Invoke(env.SerialNumber);
                break;

            case PipeActions.DeviceStatusChanged:
                if (CorePipeJson.ReadPayload<DongleInfoDto>(env) is { } status)
                    DeviceStatusChanged?.Invoke(status);
                break;

            case PipeActions.DeviceError:
            {
                // Prefer env.Error, but fall back to reading an "error" property inside env.Payload if env.Error was empty.
                string error = env.Error ?? string.Empty;
                if (string.IsNullOrEmpty(error) && env.Payload is { } p && p.TryGetProperty("error", out var errProp))
                    error = errProp.GetString() ?? string.Empty;
                DeviceError?.Invoke(env.SerialNumber ?? string.Empty, error);
                break;
            }

            case PipeActions.AndroidSyncUpdated:
                if (CorePipeJson.ReadPayload<AndroidSyncStatusDto>(env) is { } sync)
                    AndroidSyncUpdated?.Invoke(sync);
                break;

            case PipeActions.ProtocolChanged:
                if (CorePipeJson.ReadPayload<ProtocolProfileInfoDto>(env) is { } proto)
                    ProtocolChanged?.Invoke(proto);
                break;

            case PipeActions.BleAdvertisementsReceived:
                // Only raise the event when the deserialized batch contains at least one advertisement.
                if (CorePipeJson.ReadPayload<List<BleAdvertisementDto>>(env) is { Count: > 0 } bleBatch)
                    BleAdvertisementsReceived?.Invoke(bleBatch);
                break;
        }
    }

    /// <summary>
    /// Called when the underlying pipe disconnects: immediately fails all waiting requests
    /// with an <see cref="IOException"/> (instead of making them wait for timeout) and raises <see cref="Disconnected"/>.
    /// </summary>
    /// <param name="sender">The underlying <see cref="PipeClient"/>.</param>
    /// <param name="e">Empty event args.</param>
    private void OnPipeDisconnected(object? sender, EventArgs e)
    {
        // Fail every currently pending request so callers learn about the dropped connection immediately.
        foreach (var kv in _pending.ToArray())
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetException(new IOException("Disconnected from DataGathering.CoreService."));
        }
        // Notify UI/application subscribers that the CoreService connection was lost.
        Disconnected?.Invoke();
    }

    /// <summary>
    /// Detaches pipe event handlers, cancels any remaining pending requests, and disposes the underlying <see cref="PipeClient"/>.
    /// </summary>
    public void Dispose()
    {
        // Guard clause so calling Dispose() more than once is safe.
        if (_disposed) return;
        _disposed = true;

        // Unsubscribe from _pipeClient events before tearing down pending requests and the stream.
        _pipeClient.MessageReceivedEvent -= OnMessageReceived;
        _pipeClient.DisconnectedEvent -= OnPipeDisconnected;

        // Cancel all waiting request tasks so callers do not hang after client disposal.
        foreach (var kv in _pending.ToArray())
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetCanceled();
        }

        _pipeClient.Dispose();
    }
}

