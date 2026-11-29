using System.Collections.Concurrent;

namespace DataGathering.Pipes;

/// <summary>
/// High-performance asynchronous NamedPipe client for communicating with DataGathering.CoreService
/// (used by DataGathering.WPF and diagnostic tools for DolphinView-style multi-dongle control and ESP3 streaming).
/// </summary>
public interface ICoreServiceClient : IDisposable
{
    bool IsConnected { get; }

    event Action<Esp3PacketDto>? Esp3PacketReceived;
    event Action<Esp3PacketDto>? Esp3PacketSent;
    event Action<RawUartDataDto>? RawDataReceived;
    event Action<DongleInfoDto>? DeviceConnected;
    event Action<string>? DeviceDisconnected;
    event Action<DongleInfoDto>? DeviceStatusChanged;
    event Action<string, string>? DeviceError;
    event Action<AndroidSyncStatusDto>? AndroidSyncUpdated;
    event Action<ProtocolProfileInfoDto>? ProtocolChanged;
    event Action<IReadOnlyList<BleAdvertisementDto>>? BleAdvertisementsReceived;
    event Action? Disconnected;

    Task ConnectAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default);
    Task<bool> PingAsync(CancellationToken cancellationToken = default);
    Task<CoreServiceStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DongleInfoDto>> GetDevicesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DongleInfoDto>> ScanDevicesAsync(CancellationToken cancellationToken = default);
    Task<DongleInfoDto> ConnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default);
    Task DisconnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default);
    Task StartDeviceAsync(string serialNumber, CancellationToken cancellationToken = default);
    Task StopDeviceAsync(string serialNumber, CancellationToken cancellationToken = default);
    Task SubscribeAsync(string[]? serialNumbers = null, bool includeRawBytes = false, CancellationToken cancellationToken = default);
    Task UnsubscribeAsync(string[]? serialNumbers = null, CancellationToken cancellationToken = default);
    Task<Esp3PacketDto?> SendEsp3Async(SendEsp3RequestDto request, CancellationToken cancellationToken = default);
    Task<Esp3PacketDto?> SendCommonCommandAsync(CommonCommandRequestDto request, CancellationToken cancellationToken = default);
    Task<Esp3PacketDto?> SendRadioErp1Async(RadioErp1RequestDto request, CancellationToken cancellationToken = default);
    Task<Esp3PacketDto?> SendRadioErp2Async(RadioErp2RequestDto request, CancellationToken cancellationToken = default);
    Task<Esp3PacketDto?> SendProtocolCommandAsync(ProtocolCommandRequestDto request, CancellationToken cancellationToken = default);
    Task<ProtocolProfileInfoDto> GetActiveProtocolAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProtocolProfileInfoDto>> ListProtocolsAsync(CancellationToken cancellationToken = default);
    Task<ProtocolProfileInfoDto> LoadProtocolAsync(LoadProtocolRequestDto request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StoredUartRecordDto>> GetStoredUartDataAsync(StoredUartQueryDto? query = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BleAdvertisementDto>> GetStoredBleDataAsync(StoredBleQueryDto? query = null, CancellationToken cancellationToken = default);
    Task<AndroidSyncStatusDto> GetSyncStatusAsync(CancellationToken cancellationToken = default);
}

public sealed class CoreServicePipeClient : ICoreServiceClient
{
    private readonly PipeClient _pipeClient;
    private readonly TimeSpan _defaultRequestTimeout;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<PipeEnvelope>> _pending = new();
    private bool _disposed;

    public bool IsConnected => _pipeClient.IsConnected;

    public event Action<Esp3PacketDto>? Esp3PacketReceived;
    public event Action<Esp3PacketDto>? Esp3PacketSent;
    public event Action<RawUartDataDto>? RawDataReceived;
    public event Action<DongleInfoDto>? DeviceConnected;
    public event Action<string>? DeviceDisconnected;
    public event Action<DongleInfoDto>? DeviceStatusChanged;
    public event Action<string, string>? DeviceError;
    public event Action<AndroidSyncStatusDto>? AndroidSyncUpdated;
    public event Action<ProtocolProfileInfoDto>? ProtocolChanged;
    public event Action<IReadOnlyList<BleAdvertisementDto>>? BleAdvertisementsReceived;
    public event Action? Disconnected;

    public CoreServicePipeClient(string? pipeName = null, TimeSpan? defaultRequestTimeout = null)
    {
        _pipeClient = new PipeClient(string.IsNullOrWhiteSpace(pipeName) ? PipeServerNames.PipeName : pipeName);
        _defaultRequestTimeout = defaultRequestTimeout ?? TimeSpan.FromSeconds(5);

        _pipeClient.MessageReceivedEvent += OnMessageReceived;
        _pipeClient.DisconnectedEvent += OnPipeDisconnected;
    }

    public Task ConnectAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _pipeClient.ConnectAsync(timeout ?? TimeSpan.FromSeconds(5), cancellationToken);
    }

    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync<object>(PipeActions.Ping, null, null, cancellationToken).ConfigureAwait(false);
        return resp.Success;
    }

    public async Task<CoreServiceStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync<object>(PipeActions.GetStatus, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<CoreServiceStatusDto>(resp) ?? new CoreServiceStatusDto();
    }

    public async Task<IReadOnlyList<DongleInfoDto>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync<object>(PipeActions.GetDevices, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<DongleInfoDto>>(resp) ?? new List<DongleInfoDto>();
    }

    public async Task<IReadOnlyList<DongleInfoDto>> ScanDevicesAsync(CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync<object>(PipeActions.ScanDevices, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<DongleInfoDto>>(resp) ?? new List<DongleInfoDto>();
    }

    public async Task<DongleInfoDto> ConnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync<object>(PipeActions.ConnectDevice, null, serialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<DongleInfoDto>(resp)
            ?? throw new InvalidOperationException("Core service returned empty device info.");
    }

    public async Task DisconnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default)
    {
        await SendRequestAsync<object>(PipeActions.DisconnectDevice, null, serialNumber, cancellationToken).ConfigureAwait(false);
    }

    public async Task StartDeviceAsync(string serialNumber, CancellationToken cancellationToken = default)
    {
        await SendRequestAsync<object>(PipeActions.StartDevice, null, serialNumber, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopDeviceAsync(string serialNumber, CancellationToken cancellationToken = default)
    {
        await SendRequestAsync<object>(PipeActions.StopDevice, null, serialNumber, cancellationToken).ConfigureAwait(false);
    }

    public async Task SubscribeAsync(string[]? serialNumbers = null, bool includeRawBytes = false, CancellationToken cancellationToken = default)
    {
        var req = new SubscriptionRequestDto
        {
            SerialNumbers = serialNumbers is { Length: > 0 } ? serialNumbers : new[] { PipeActions.AllDonglesWildcard },
            IncludeRawBytes = includeRawBytes
        };
        await SendRequestAsync(PipeActions.Subscribe, req, null, cancellationToken).ConfigureAwait(false);
    }

    public async Task UnsubscribeAsync(string[]? serialNumbers = null, CancellationToken cancellationToken = default)
    {
        var req = new SubscriptionRequestDto
        {
            SerialNumbers = serialNumbers ?? new[] { PipeActions.AllDonglesWildcard }
        };
        await SendRequestAsync(PipeActions.Unsubscribe, req, null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Esp3PacketDto?> SendEsp3Async(SendEsp3RequestDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendEsp3, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    public async Task<Esp3PacketDto?> SendCommonCommandAsync(CommonCommandRequestDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendCommonCommand, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    public async Task<Esp3PacketDto?> SendRadioErp1Async(RadioErp1RequestDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendRadioErp1, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    public async Task<Esp3PacketDto?> SendRadioErp2Async(RadioErp2RequestDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendRadioErp2, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    public async Task<Esp3PacketDto?> SendProtocolCommandAsync(ProtocolCommandRequestDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.SendProtocolCommand, request, request.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<Esp3PacketDto>(resp);
    }

    public async Task<ProtocolProfileInfoDto> GetActiveProtocolAsync(CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync<object>(PipeActions.GetActiveProtocol, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<ProtocolProfileInfoDto>(resp) ?? new ProtocolProfileInfoDto();
    }

    public async Task<IReadOnlyList<ProtocolProfileInfoDto>> ListProtocolsAsync(CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync<object>(PipeActions.ListProtocols, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<ProtocolProfileInfoDto>>(resp) ?? new List<ProtocolProfileInfoDto>();
    }

    public async Task<ProtocolProfileInfoDto> LoadProtocolAsync(LoadProtocolRequestDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resp = await SendRequestAsync(PipeActions.LoadProtocol, request, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<ProtocolProfileInfoDto>(resp)
            ?? throw new InvalidOperationException("Core service returned empty protocol info.");
    }

    public async Task<IReadOnlyList<StoredUartRecordDto>> GetStoredUartDataAsync(StoredUartQueryDto? query = null, CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync(PipeActions.GetStoredUartData, query ?? new StoredUartQueryDto(), query?.SerialNumber, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<StoredUartRecordDto>>(resp) ?? new List<StoredUartRecordDto>();
    }

    public async Task<IReadOnlyList<BleAdvertisementDto>> GetStoredBleDataAsync(StoredBleQueryDto? query = null, CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync(PipeActions.GetStoredBleData, query ?? new StoredBleQueryDto(), null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<List<BleAdvertisementDto>>(resp) ?? new List<BleAdvertisementDto>();
    }

    public async Task<AndroidSyncStatusDto> GetSyncStatusAsync(CancellationToken cancellationToken = default)
    {
        var resp = await SendRequestAsync<object>(PipeActions.GetSyncStatus, null, null, cancellationToken).ConfigureAwait(false);
        return CorePipeJson.ReadPayload<AndroidSyncStatusDto>(resp) ?? new AndroidSyncStatusDto();
    }

    private async Task<PipeEnvelope> SendRequestAsync<T>(
        string action,
        T? payload,
        string? serialNumber,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string correlationId = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<PipeEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[correlationId] = tcs;

        try
        {
            string json = CorePipeJson.CreateRequest(action, correlationId, payload, serialNumber);
            await _pipeClient.SendMessage(json).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_defaultRequestTimeout);

            using var reg = timeoutCts.Token.Register(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                    tcs.TrySetCanceled(cancellationToken);
                else
                    tcs.TrySetException(new TimeoutException($"Timed out waiting for CoreService response to '{action}'."));
            });

            var response = await tcs.Task.ConfigureAwait(false);
            if (!response.Success)
                throw new InvalidOperationException(response.Error ?? $"CoreService request '{action}' failed.");

            return response;
        }
        finally
        {
            _pending.TryRemove(correlationId, out _);
        }
    }

    private void OnMessageReceived(object? sender, MessageReceivedEventArgs e)
    {
        PipeEnvelope? env;
        try
        {
            env = CorePipeJson.DeserializeEnvelope(e.Message);
        }
        catch
        {
            return;
        }

        if (env is null) return;

        if (!string.IsNullOrEmpty(env.CorrelationId) &&
            _pending.TryRemove(env.CorrelationId, out var tcs))
        {
            tcs.TrySetResult(env);
            return;
        }

        DispatchPushEvent(env);
    }

    private void DispatchPushEvent(PipeEnvelope env)
    {
        switch (env.Action.ToLowerInvariant())
        {
            case PipeActions.Esp3PacketReceived:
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
                if (CorePipeJson.ReadPayload<List<BleAdvertisementDto>>(env) is { Count: > 0 } bleBatch)
                    BleAdvertisementsReceived?.Invoke(bleBatch);
                break;
        }
    }

    private void OnPipeDisconnected(object? sender, EventArgs e)
    {
        foreach (var kv in _pending.ToArray())
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetException(new IOException("Disconnected from DataGathering.CoreService."));
        }
        Disconnected?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pipeClient.MessageReceivedEvent -= OnMessageReceived;
        _pipeClient.DisconnectedEvent -= OnPipeDisconnected;

        foreach (var kv in _pending.ToArray())
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetCanceled();
        }

        _pipeClient.Dispose();
    }
}

