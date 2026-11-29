using System.Collections.Concurrent;
using System.Text;
using DataGathering.Pipes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UARTLib;
using UARTLib.Protocols;

namespace DataGathering.CoreService;

/// <summary>
/// Multi-dongle FTDI coordinator driven by a loadable JSON <see cref="ProtocolDefinition"/>.
/// Simultaneously discovers, tracks, persists, and performs bi-directional UART/protocol communication across multiple FTDI dongles.
/// </summary>
public sealed class MultiDongleCoordinator : IDisposable
{
    private sealed class DongleTelemetry
    {
        public long RxPackets;
        public long TxPackets;
        public long RxBytes;
        public long TxBytes;
        public long Errors;
        public volatile bool IsStreaming;
        public long LastActivityTicks;
    }

    private readonly FtdiUartManager _ftdiManager;
    private readonly DeviceMonitorService _deviceMonitor;
    private readonly UartDataPersistenceService _persistence;
    private readonly CoreServiceOptions _options;
    private readonly ILogger<MultiDongleCoordinator> _logger;
    private readonly ConcurrentDictionary<string, DongleTelemetry> _telemetry = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _reconcileCts;
    private Task? _reconcileTask;
    private string? _activeProtocolFilePath;
    private bool _started;
    private bool _disposed;

    public event Action<Esp3PacketDto>? Esp3PacketReceived;
    public event Action<Esp3PacketDto>? Esp3PacketSent;
    public event Action<RawUartDataDto>? RawDataReceived;
    public event Action<DongleInfoDto>? DeviceConnected;
    public event Action<string>? DeviceDisconnected;
    public event Action<DongleInfoDto>? DeviceStatusChanged;
    public event Action<string, string>? DeviceError;
    public event Action<ProtocolProfileInfoDto>? ProtocolChanged;

    public ProtocolDefinition ActiveProtocol => _ftdiManager.ActiveProtocol;
    public string? ActiveProtocolFilePath => _activeProtocolFilePath;
    public int ConnectedDongleCount => _ftdiManager.ConnectedDeviceCount;
    public int StreamingDongleCount => _telemetry.Values.Count(t => t.IsStreaming);

    public MultiDongleCoordinator(
        FtdiUartManager ftdiManager,
        DeviceMonitorService deviceMonitor,
        UartDataPersistenceService persistence,
        IOptions<CoreServiceOptions> options,
        ILogger<MultiDongleCoordinator> logger)
    {
        _ftdiManager = ftdiManager ?? throw new ArgumentNullException(nameof(ftdiManager));
        _deviceMonitor = deviceMonitor ?? throw new ArgumentNullException(nameof(deviceMonitor));
        _persistence = persistence ?? throw new ArgumentNullException(nameof(persistence));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _activeProtocolFilePath = !string.IsNullOrWhiteSpace(_options.ProtocolProfilePath)
            ? _options.ProtocolProfilePath
            : ProtocolDefinitionLoader.ResolveBuiltInPath(_ftdiManager.ActiveProtocol.Id);

        _deviceMonitor.SetProtocolDefinition(_ftdiManager.ActiveProtocol);
        WireManagerEvents();
    }

    private void WireManagerEvents()
    {
        _ftdiManager.OnDataReceived += HandleRawDataReceived;
        _ftdiManager.OnDataSent += HandleRawDataSent;
        _ftdiManager.OnProtocolPacketReceived += HandleProtocolPacketReceived;
        _ftdiManager.OnDeviceStarted += HandleDeviceStarted;
        _ftdiManager.OnDeviceStopped += HandleDeviceStopped;
        _ftdiManager.OnDeviceDisconnected += HandleManagerDeviceDisconnected;
        _ftdiManager.OnDeviceError += HandleDeviceError;

        _deviceMonitor.OnDeviceConnected += HandleHotPlugConnected;
        _deviceMonitor.OnDeviceDisconnected += HandleHotPlugDisconnected;
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;
        _started = true;

        await ScanAndConnectAllAsync(cancellationToken).ConfigureAwait(false);

        if (_options.EnableHotPlugMonitoring)
        {
            try
            {
                _deviceMonitor.Start();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "WMI USB hot-plug monitor could not start; manual scanning and periodic reconciliation remain available.");
            }
        }

        if (_options.ReconciliationIntervalSeconds > 0)
        {
            _reconcileCts = new CancellationTokenSource();
            _reconcileTask = Task.Run(() => RunReconciliationLoopAsync(_reconcileCts.Token));
        }
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _reconcileCts?.Cancel();
        _reconcileCts?.Dispose();
        _reconcileCts = null;
        _reconcileTask = null;
        _deviceMonitor.Stop();

        foreach (var device in _ftdiManager.GetConnectedDevices())
        {
            _ftdiManager.StopDeviceCommunication(device.SerialNumber);
        }
    }

    public ProtocolProfileInfoDto GetActiveProtocolInfo(bool includeJson = true) =>
        ToProtocolInfoDto(_ftdiManager.ActiveProtocol, _activeProtocolFilePath, includeJson);

    public IReadOnlyList<ProtocolProfileInfoDto> ListAvailableProtocols()
    {
        var discovered = ProtocolDefinitionLoader.DiscoverProfiles(_options.ProtocolProfilesDirectory);
        var list = discovered
            .Select(item => ToProtocolInfoDto(item.Definition, item.FilePath, includeJson: false))
            .ToList();

        if (!list.Any(p => string.Equals(p.Id, ActiveProtocol.Id, StringComparison.OrdinalIgnoreCase)))
            list.Insert(0, GetActiveProtocolInfo(includeJson: false));

        return list;
    }

    /// <summary>
    /// Dynamically loads a protocol JSON definition, updates hardware/FTDI filtering on the observer,
    /// switches the UART/framing engine, and optionally re-scans connected FTDI dongles.
    /// </summary>
    public async Task<ProtocolProfileInfoDto> LoadProtocolAsync(
        LoadProtocolRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        ProtocolDefinition definition;
        string? resolvedPath = null;

        if (!string.IsNullOrWhiteSpace(request.ProtocolJson))
        {
            definition = ProtocolDefinitionLoader.LoadFromJson(request.ProtocolJson);
            resolvedPath = request.FilePath;
        }
        else if (!string.IsNullOrWhiteSpace(request.FilePath))
        {
            resolvedPath = File.Exists(request.FilePath)
                ? request.FilePath
                : ProtocolDefinitionLoader.ResolveBuiltInPath(request.FilePath);

            if (resolvedPath is null)
                throw new FileNotFoundException($"Protocol profile '{request.FilePath}' was not found.", request.FilePath);

            definition = ProtocolDefinitionLoader.LoadFromFile(resolvedPath);
        }
        else
        {
            throw new ArgumentException("Either FilePath or ProtocolJson must be provided.", nameof(request));
        }

        _deviceMonitor.SetProtocolDefinition(definition);
        _ftdiManager.LoadProtocolDefinition(definition);
        _activeProtocolFilePath = resolvedPath;
        _telemetry.Clear();

        var info = GetActiveProtocolInfo(includeJson: true);
        _logger.LogInformation("Loaded protocol profile '{ProtocolId}' ({ProtocolName}).", definition.Id, definition.Name);
        ProtocolChanged?.Invoke(info);

        if (request.RescanDevices)
            await ScanAndConnectAllAsync(cancellationToken).ConfigureAwait(false);

        return info;
    }

    private async Task RunReconciliationLoopAsync(CancellationToken cancellationToken)
    {
        TimeSpan interval = TimeSpan.FromSeconds(Math.Max(2, _options.ReconciliationIntervalSeconds));
        try
        {
            using var timer = new PeriodicTimer(interval);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_disposed || !_started) break;
                try
                {
                    await ScanAndConnectAllAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Periodic FTDI USB reconciliation scan encountered an error.");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Scans all connected FTDI USB devices matching the active protocol, probes each,
    /// persists metadata, and optionally starts streaming.
    /// </summary>
    public async Task<IReadOnlyList<DongleInfoDto>> ScanAndConnectAllAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var discovered = _ftdiManager.DiscoverAndConnectAllDevices();
        var results = new List<DongleInfoDto>(discovered.Count);

        foreach (var dongle in discovered)
        {
            await RegisterAndMaybeStartAsync(dongle, cancellationToken).ConfigureAwait(false);
            var dto = ToDongleDto(dongle);
            results.Add(dto);
            DeviceConnected?.Invoke(dto);
        }

        return results;
    }

    public async Task<DongleInfoDto?> ConnectDeviceAsync(string serial, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(serial))
            return null;

        if (_ftdiManager.TryGetDeviceInfo(serial, out var existing) && existing is not null)
            return ToDongleDto(existing);

        var dongle = _ftdiManager.AddDevice(serial);
        if (dongle is null)
            return null;

        await RegisterAndMaybeStartAsync(dongle, cancellationToken).ConfigureAwait(false);
        var dto = ToDongleDto(dongle);
        DeviceConnected?.Invoke(dto);
        return dto;
    }

    public bool DisconnectDevice(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
            return false;

        bool removed = _ftdiManager.RemoveDevice(serial);
        _telemetry.TryRemove(serial, out _);
        return removed;
    }

    private void HandleManagerDeviceDisconnected(string serial)
    {
        _telemetry.TryRemove(serial, out _);
        DeviceDisconnected?.Invoke(serial);
    }

    public bool StartDevice(string serial)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool ok = _ftdiManager.StartDeviceCommunication(serial);
        if (ok && _ftdiManager.TryGetDeviceInfo(serial, out var info) && info is not null)
            DeviceStatusChanged?.Invoke(ToDongleDto(info));
        return ok;
    }

    public bool StopDevice(string serial)
    {
        bool ok = _ftdiManager.StopDeviceCommunication(serial);
        if (ok && _ftdiManager.TryGetDeviceInfo(serial, out var info) && info is not null)
            DeviceStatusChanged?.Invoke(ToDongleDto(info));
        return ok;
    }

    public IReadOnlyList<DongleInfoDto> GetDevices()
    {
        return _ftdiManager.GetConnectedDevices().Select(ToDongleDto).ToList();
    }

    public async Task<Esp3PacketDto?> SendProtocolCommandAsync(
        ProtocolCommandRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SerialNumber))
            throw new ArgumentException("SerialNumber is required.", nameof(request));

        var protocol = ActiveProtocol;
        var codec = new ProtocolFrameCodec(protocol);
        var decoder = new ProtocolPacketDecoder(protocol);
        TimeSpan timeout = TimeSpan.FromMilliseconds(Math.Clamp(request.TimeoutMs <= 0 ? 1000 : request.TimeoutMs, 50, 30_000));

        ProtocolFrame txFrame;
        byte[] wireBytes;

        if (!string.IsNullOrWhiteSpace(request.RawFrameHex))
        {
            wireBytes = ParseHex(request.RawFrameHex);
            var parser = new ProtocolStreamParser(protocol.Communication.Framing, protocol.Id);
            ProtocolFrame? parsed = null;
            parser.FrameReceived += (_, f) => parsed ??= f;
            parser.Feed(wireBytes);
            txFrame = parsed ?? new ProtocolFrame
            {
                ProtocolId = protocol.Id,
                PacketType = request.PacketType ?? 0,
                Data = wireBytes,
                RawFrame = wireBytes
            };
        }
        else if (!string.IsNullOrWhiteSpace(request.TextCommand))
        {
            wireBytes = codec.EncodeTextFrame(request.TextCommand);
            txFrame = new ProtocolFrame
            {
                ProtocolId = protocol.Id,
                PacketType = request.PacketType ?? 0,
                Data = Encoding.UTF8.GetBytes(request.TextCommand),
                RawFrame = wireBytes
            };
        }
        else if (!string.IsNullOrWhiteSpace(request.CommandId))
        {
            var cmd = protocol.FindCommand(request.CommandId)
                ?? throw new KeyNotFoundException($"Command '{request.CommandId}' not found in protocol '{protocol.Id}'.");
            byte[]? parameters = request.ParametersHex is null ? null : ParseHex(request.ParametersHex);
            byte[]? optional = request.OptionalDataHex is null ? null : ParseHex(request.OptionalDataHex);
            (txFrame, wireBytes) = codec.BuildCommand(cmd, parameters, optional);
        }
        else
        {
            byte packetType = request.PacketType ?? 0;
            byte[] data = ParseHex(request.DataHex);
            byte[] opt = ParseHex(request.OptionalDataHex);
            wireBytes = codec.EncodeFrame(packetType, data, opt);
            txFrame = new ProtocolFrame
            {
                ProtocolId = protocol.Id,
                PacketType = packetType,
                Data = data,
                OptionalData = opt,
                RawFrame = wireBytes
            };
        }

        var decodedTx = decoder.Decode(txFrame, "TX");
        EmitSentDecodedPacket(request.SerialNumber, decodedTx);

        var respDecoded = await _ftdiManager.SendRawFrameAsync(
            request.SerialNumber,
            wireBytes,
            request.AwaitResponse,
            timeout,
            cancellationToken).ConfigureAwait(false);

        return respDecoded is null ? null : ToPacketDto(request.SerialNumber, respDecoded, "RX");
    }

    public async Task<Esp3PacketDto?> SendEsp3Async(SendEsp3RequestDto request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.SerialNumber))
            throw new ArgumentException("SerialNumber is required.", nameof(request));

        Esp3Packet packet;
        if (!string.IsNullOrWhiteSpace(request.RawFrameHex))
        {
            byte[] rawBytes = ParseHex(request.RawFrameHex);
            var parser = new Esp3ParserContext();
            Esp3Packet? parsed = null;
            parser.PacketReceived += (_, p) => parsed = p;
            parser.Feed(rawBytes);

            if (parsed is null)
                throw new ArgumentException("RawFrameHex is not a valid ESP3 frame.", nameof(request));
            packet = parsed;
        }
        else
        {
            byte[] data = ParseHex(request.DataHex);
            byte[] opt = ParseHex(request.OptionalDataHex);
            packet = new Esp3Packet
            {
                PacketType = request.PacketType,
                Data = data,
                OptionalData = opt
            };
        }

        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(request.TimeoutMs <= 0 ? 1000 : request.TimeoutMs, 50, 30_000));
        EmitSentPacket(request.SerialNumber, packet);

        if (request.AwaitResponse)
        {
            var resp = await _ftdiManager.SendCommandAndWaitResponseAsync(
                request.SerialNumber, packet, timeout, cancellationToken).ConfigureAwait(false);
            return ToPacketDto(request.SerialNumber, resp, "RX");
        }

        await _ftdiManager.SendPacketAsync(request.SerialNumber, packet, cancellationToken).ConfigureAwait(false);
        return null;
    }

    public async Task<Esp3PacketDto?> SendCommonCommandAsync(CommonCommandRequestDto request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        byte[]? parameters = string.IsNullOrWhiteSpace(request.ParametersHex) ? null : ParseHex(request.ParametersHex);
        var command = (EnOceanCommonCommand)request.CommandCode;
        var packet = Esp3Codec.CreateCommonCommandPacket(command, parameters);
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(request.TimeoutMs <= 0 ? 1000 : request.TimeoutMs, 50, 30_000));

        EmitSentPacket(request.SerialNumber, packet);

        if (request.AwaitResponse)
        {
            var resp = await _ftdiManager.SendCommonCommandAsync(
                request.SerialNumber, command, parameters, timeout, cancellationToken).ConfigureAwait(false);
            return ToPacketDto(request.SerialNumber, resp, "RX");
        }

        await _ftdiManager.SendPacketAsync(request.SerialNumber, packet, cancellationToken).ConfigureAwait(false);
        return null;
    }

    public async Task<Esp3PacketDto?> SendRadioErp1Async(RadioErp1RequestDto request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        byte[] payload = ParseHex(request.PayloadHex);
        byte[] senderId = ParseHex(request.SenderIdHex);
        byte[]? opt = string.IsNullOrWhiteSpace(request.OptionalDataHex) ? null : ParseHex(request.OptionalDataHex);
        var packet = Esp3Codec.CreateRadioErp1Packet(request.Rorg, payload, senderId, request.Status, opt);
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(request.TimeoutMs <= 0 ? 1000 : request.TimeoutMs, 50, 30_000));

        EmitSentPacket(request.SerialNumber, packet);

        if (request.AwaitResponse)
        {
            var resp = await _ftdiManager.SendRadioErp1Async(
                request.SerialNumber, request.Rorg, payload, senderId, request.Status, opt, timeout, cancellationToken)
                .ConfigureAwait(false);
            return ToPacketDto(request.SerialNumber, resp, "RX");
        }

        await _ftdiManager.SendPacketAsync(request.SerialNumber, packet, cancellationToken).ConfigureAwait(false);
        return null;
    }

    public async Task<Esp3PacketDto?> SendRadioErp2Async(RadioErp2RequestDto request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        byte[] payload = ParseHex(request.PayloadHex);
        byte[]? opt = string.IsNullOrWhiteSpace(request.OptionalDataHex) ? null : ParseHex(request.OptionalDataHex);
        var packet = Esp3Codec.CreateRadioErp2Packet(payload, opt);
        var timeout = TimeSpan.FromMilliseconds(Math.Clamp(request.TimeoutMs <= 0 ? 1000 : request.TimeoutMs, 50, 30_000));

        EmitSentPacket(request.SerialNumber, packet);

        if (request.AwaitResponse)
        {
            var resp = await _ftdiManager.SendRadioErp2Async(
                request.SerialNumber, payload, opt, timeout, cancellationToken)
                .ConfigureAwait(false);
            return ToPacketDto(request.SerialNumber, resp, "RX");
        }

        await _ftdiManager.SendPacketAsync(request.SerialNumber, packet, cancellationToken).ConfigureAwait(false);
        return null;
    }

    private async Task RegisterAndMaybeStartAsync(EnOceanDongleDevice dongle, CancellationToken cancellationToken)
    {
        _telemetry.GetOrAdd(dongle.SerialNumber, _ => new DongleTelemetry());

        try
        {
            await _persistence.EnsureDeviceRegisteredAsync(dongle, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist FTDI device {Serial}.", dongle.SerialNumber);
        }

        if (_options.AutoStartDevices)
            _ftdiManager.StartDeviceCommunication(dongle.SerialNumber);

        _logger.LogInformation("Connected FTDI device {Serial} ({Protocol}): {Info}", dongle.SerialNumber, dongle.ProtocolId, dongle);
    }

    private void HandleHotPlugConnected(string serial)
    {
        _ = Task.Run(async () =>
        {
            int maxAttempts = Math.Max(1, _options.HotPlugConnectRetries);
            int baseDelayMs = Math.Max(50, _options.HotPlugRetryBaseDelayMs);
            var ct = _reconcileCts?.Token ?? CancellationToken.None;

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                if (_disposed || ct.IsCancellationRequested)
                    return;

                try
                {
                    if (attempt > 0)
                        await Task.Delay(baseDelayMs * attempt, ct).ConfigureAwait(false);

                    var connected = await ConnectDeviceAsync(serial, ct).ConfigureAwait(false);
                    if (connected is not null)
                        return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Attempt {Attempt}/{Max} failed connecting hot-plugged FTDI device {Serial}.", attempt + 1, maxAttempts, serial);
                }
            }
        });
    }

    private void HandleHotPlugDisconnected(string serial)
    {
        _logger.LogInformation("FTDI device hot-unplugged: {Serial}", serial);
        DisconnectDevice(serial);
    }

    private void HandleRawDataReceived(string serial, byte[] data)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        Interlocked.Add(ref stats.RxBytes, data.Length);
        Volatile.Write(ref stats.LastActivityTicks, DateTime.UtcNow.Ticks);

        _persistence.EnqueueUartData(serial, data, DateTime.UtcNow);

        RawDataReceived?.Invoke(new RawUartDataDto
        {
            SerialNumber = serial,
            DataHex = Convert.ToHexString(data),
            TimestampUtc = DateTime.UtcNow
        });
    }

    private void HandleRawDataSent(string serial, byte[] data)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        Interlocked.Add(ref stats.TxBytes, data.Length);
        Volatile.Write(ref stats.LastActivityTicks, DateTime.UtcNow.Ticks);
    }

    private void HandleProtocolPacketReceived(string serial, DecodedProtocolPacket decoded)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        Interlocked.Increment(ref stats.RxPackets);
        Volatile.Write(ref stats.LastActivityTicks, DateTime.UtcNow.Ticks);

        Esp3PacketReceived?.Invoke(ToPacketDto(serial, decoded, "RX"));
    }

    private void EmitSentPacket(string serial, Esp3Packet packet)
    {
        var frame = new ProtocolFrame
        {
            ProtocolId = ActiveProtocol.Id,
            PacketType = packet.PacketType,
            Data = packet.Data,
            OptionalData = packet.OptionalData,
            RawFrame = packet.ToBytes(),
            IsResponse = packet.IsResponse
        };
        var decoded = new ProtocolPacketDecoder(ActiveProtocol).Decode(frame, "TX");
        EmitSentDecodedPacket(serial, decoded);
    }

    private void EmitSentDecodedPacket(string serial, DecodedProtocolPacket decoded)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        Interlocked.Increment(ref stats.TxPackets);
        Volatile.Write(ref stats.LastActivityTicks, DateTime.UtcNow.Ticks);

        Esp3PacketSent?.Invoke(ToPacketDto(serial, decoded, "TX"));
    }

    private void HandleDeviceStarted(string serial)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        stats.IsStreaming = true;
    }

    private void HandleDeviceStopped(string serial)
    {
        if (_telemetry.TryGetValue(serial, out var stats))
            stats.IsStreaming = false;
    }

    private void HandleDeviceError(string serial, Exception ex)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        Interlocked.Increment(ref stats.Errors);
        _logger.LogWarning(ex, "FTDI device {Serial} reported an error.", serial);
        DeviceError?.Invoke(serial, ex.Message);
    }

    private DongleInfoDto ToDongleDto(EnOceanDongleDevice d)
    {
        _telemetry.TryGetValue(d.SerialNumber, out var stats);
        long lastTicks = stats is null ? 0 : Volatile.Read(ref stats.LastActivityTicks);

        return new DongleInfoDto
        {
            SerialNumber = d.SerialNumber,
            ProtocolId = d.ProtocolId,
            ProtocolName = d.ProtocolName,
            AppName = d.AppName,
            AppDescription = d.AppDescription,
            AppVersion = d.AppVersion,
            ApiVersion = d.ApiVersion,
            ChipVersion = d.ChipVersion,
            EurID = d.EurID,
            BaseId = d.BaseId,
            RemainingBaseIdWrites = d.RemainingBaseIdWrites,
            Frequency = d.Frequency,
            Protocol = d.Protocol,
            DeviceFamily = string.IsNullOrEmpty(d.DeviceFamilyName) ? d.DeviceFamily.ToString() : d.DeviceFamilyName,
            FtdiDeviceType = d.FtdiDeviceType,
            FtdiDescription = d.FtdiDescription,
            SupportedProtocols = d.SupportedCommunicationProtocols,
            Metadata = new Dictionary<string, string>(d.Metadata, StringComparer.OrdinalIgnoreCase),
            IsConnected = d.IsConnected,
            IsStreaming = stats?.IsStreaming ?? false,
            RxPacketCount = stats is null ? 0 : Interlocked.Read(ref stats.RxPackets),
            TxPacketCount = stats is null ? 0 : Interlocked.Read(ref stats.TxPackets),
            RxByteCount = stats is null ? 0 : Interlocked.Read(ref stats.RxBytes),
            TxByteCount = stats is null ? 0 : Interlocked.Read(ref stats.TxBytes),
            ErrorCount = stats is null ? 0 : Interlocked.Read(ref stats.Errors),
            LastActivityUtc = lastTicks > 0 ? new DateTime(lastTicks, DateTimeKind.Utc) : null
        };
    }

    private static ProtocolProfileInfoDto ToProtocolInfoDto(ProtocolDefinition def, string? filePath, bool includeJson) => new()
    {
        Id = def.Id,
        Name = def.Name,
        Version = def.Version,
        Vendor = def.Vendor,
        Description = def.Description,
        FilePath = filePath,
        SupportedFtdiChips = def.Hardware.SupportedFtdiChips.ToArray(),
        BaudRate = def.Communication.Uart.BaudRate,
        FramingMode = def.Communication.Framing.Mode.ToString(),
        CommandCount = def.Commands.Count,
        PacketDefinitionCount = def.Packets.Count,
        Tags = def.Tags.ToArray(),
        ProtocolJson = includeJson ? ProtocolDefinitionLoader.SerializeToJson(def) : null
    };

    private static Esp3PacketDto ToPacketDto(string serial, Esp3Packet packet, string direction)
    {
        string rawHex = string.Empty;
        try { rawHex = Convert.ToHexString(packet.ToBytes()); } catch { }

        var decoded = EepRegistry.Default.DecodeEsp3(packet);

        return new Esp3PacketDto
        {
            SerialNumber = serial,
            Direction = direction,
            ProtocolId = ProtocolDefinitionLoader.DefaultBuiltInProfileId,
            Protocol = decoded.Protocol,
            PacketType = packet.PacketType,
            PacketTypeName = Enum.IsDefined(typeof(Esp3PacketType), packet.PacketType)
                ? ((Esp3PacketType)packet.PacketType).ToString()
                : $"0x{packet.PacketType:X2}",
            RorgHex = decoded.RorgHex,
            RorgName = decoded.RorgName,
            ProfileId = decoded.ProfileId,
            ProfileTitle = decoded.ProfileTitle,
            IsTeachIn = decoded.IsTeachIn,
            RssiDbm = decoded.RssiDbm,
            DataHex = Convert.ToHexString(packet.Data),
            OptionalDataHex = Convert.ToHexString(packet.OptionalData),
            RawFrameHex = rawHex,
            SenderHex = decoded.SenderHex,
            DestinationHex = decoded.DestinationHex,
            StatusByte = decoded.StatusByte,
            ReturnCode = packet.ReturnCode.HasValue ? (byte)packet.ReturnCode.Value : null,
            ReturnCodeName = packet.ReturnCode?.ToString(),
            Summary = decoded.Summary,
            DecodedFields = decoded.Fields.Select(f => new EepFieldDto
            {
                Name = f.Name,
                Value = f.Value,
                Unit = f.Unit,
                NumericValue = f.NumericValue
            }).ToList(),
            TimestampUtc = DateTime.UtcNow
        };
    }

    private static Esp3PacketDto ToPacketDto(string serial, DecodedProtocolPacket decoded, string direction)
    {
        var frame = decoded.Frame;
        return new Esp3PacketDto
        {
            SerialNumber = serial,
            Direction = direction,
            ProtocolId = decoded.ProtocolId,
            Protocol = string.IsNullOrEmpty(decoded.PacketName) ? decoded.ProtocolName : decoded.PacketName,
            PacketDefinitionId = decoded.PacketDefinitionId,
            PacketDefinitionName = decoded.PacketName,
            PacketType = decoded.PacketType,
            PacketTypeName = decoded.PacketTypeName,
            RorgHex = decoded.RorgHex,
            RorgName = decoded.RorgName,
            ProfileId = decoded.ProfileId,
            ProfileTitle = decoded.ProfileTitle,
            IsTeachIn = decoded.IsTeachIn,
            RssiDbm = decoded.RssiDbm,
            DataHex = Convert.ToHexString(frame.Data),
            OptionalDataHex = Convert.ToHexString(frame.OptionalData),
            RawFrameHex = Convert.ToHexString(frame.RawFrame),
            SenderHex = decoded.SenderHex,
            DestinationHex = decoded.DestinationHex,
            StatusByte = decoded.StatusByte,
            ReturnCode = decoded.ReturnCode,
            ReturnCodeName = decoded.ReturnCodeName,
            Summary = decoded.Summary,
            DecodedFields = decoded.Fields.Select(f => new EepFieldDto
            {
                Name = f.Name,
                Value = f.Value,
                Unit = f.Unit,
                NumericValue = f.NumericValue
            }).ToList(),
            TimestampUtc = frame.TimestampUtc
        };
    }

    private static byte[] ParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return Array.Empty<byte>();

        string cleaned = hex.Replace(" ", string.Empty).Replace("-", string.Empty);
        return Convert.FromHexString(cleaned);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _ftdiManager.OnDataReceived -= HandleRawDataReceived;
        _ftdiManager.OnDataSent -= HandleRawDataSent;
        _ftdiManager.OnProtocolPacketReceived -= HandleProtocolPacketReceived;
        _ftdiManager.OnDeviceStarted -= HandleDeviceStarted;
        _ftdiManager.OnDeviceStopped -= HandleDeviceStopped;
        _ftdiManager.OnDeviceDisconnected -= HandleManagerDeviceDisconnected;
        _ftdiManager.OnDeviceError -= HandleDeviceError;

        _reconcileCts?.Cancel();
        _reconcileCts?.Dispose();
        _reconcileCts = null;

        _deviceMonitor.OnDeviceConnected -= HandleHotPlugConnected;
        _deviceMonitor.OnDeviceDisconnected -= HandleHotPlugDisconnected;

        _deviceMonitor.Dispose();
        _ftdiManager.Dispose();
    }
}
