// ============================================================================
// File: MultiDongleCoordinator.cs
// Role in DataGathering.CoreService:
//   Central brain for managing multiple FTDI USB-to-UART dongles (such as
//   EnOcean USB 300 sticks or custom protocol adapters) simultaneously:
//     - Discovers connected dongles at startup, via Windows USB hot-plug
//       events, and via a periodic safety reconciliation scan.
//     - Loads and hot-swaps JSON ProtocolDefinition profiles at runtime.
//     - Tracks per-dongle RX/TX packet/byte/error counters safely across threads.
//     - Forwards incoming raw UART bytes to batched SQLite persistence and emits
//       live events (packets, raw bytes, device connect/disconnect) to the
//       Named Pipe gateway.
//     - Encodes and sends outgoing commands (ESP3, Common Commands, ERP1/ERP2
//       radio telegrams, and generic protocol commands) to specific dongles.
// ============================================================================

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
/// Implements <see cref="IDisposable"/> so event handlers, timers, and hardware managers are released cleanly on shutdown.
/// </summary>
public sealed class MultiDongleCoordinator : IDisposable
{
    /// <summary>
    /// Thread-safe per-dongle statistics counters tracked in memory while the service runs.
    /// Fields are updated atomically with <see cref="Interlocked"/> or <see cref="Volatile"/> so high-speed
    /// UART threads never need heavy locks.
    /// </summary>
    private sealed class DongleTelemetry
    {
        public long RxPackets;
        public long TxPackets;
        public long RxBytes;
        public long TxBytes;
        public long Errors;
        // volatile ensures UI/pipe readers always see the latest streaming state immediately.
        public volatile bool IsStreaming;
        public long LastActivityTicks;
    }

    private readonly FtdiUartManager _ftdiManager;
    private readonly DeviceMonitorService _deviceMonitor;
    private readonly UartDataPersistenceService _persistence;
    private readonly CoreServiceOptions _options;
    private readonly ILogger<MultiDongleCoordinator> _logger;
    // Thread-safe dictionary keyed by dongle serial number (case-insensitive).
    private readonly ConcurrentDictionary<string, DongleTelemetry> _telemetry = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _reconcileCts;
    private Task? _reconcileTask;
    private string? _activeProtocolFilePath;
    private bool _started;
    private bool _disposed;

    /// <summary>Raised when a protocol packet is decoded from a connected dongle's RX stream.</summary>
    public event Action<Esp3PacketDto>? Esp3PacketReceived;
    /// <summary>Raised when a command/packet is transmitted (TX) to a dongle.</summary>
    public event Action<Esp3PacketDto>? Esp3PacketSent;
    /// <summary>Raised whenever raw UART bytes arrive from a dongle (used by raw-byte pipe subscribers).</summary>
    public event Action<RawUartDataDto>? RawDataReceived;
    /// <summary>Raised when a new FTDI dongle is opened and ready.</summary>
    public event Action<DongleInfoDto>? DeviceConnected;
    /// <summary>Raised when an FTDI dongle is removed or closed, passing its serial number.</summary>
    public event Action<string>? DeviceDisconnected;
    /// <summary>Raised when a dongle starts or stops streaming.</summary>
    public event Action<DongleInfoDto>? DeviceStatusChanged;
    /// <summary>Raised when a dongle reports a hardware/communication error (serial number, error message).</summary>
    public event Action<string, string>? DeviceError;
    /// <summary>Raised when the active JSON <see cref="ProtocolDefinition"/> is switched at runtime.</summary>
    public event Action<ProtocolProfileInfoDto>? ProtocolChanged;

    /// <summary>Gets the currently loaded UART/packet protocol definition.</summary>
    public ProtocolDefinition ActiveProtocol => _ftdiManager.ActiveProtocol;
    /// <summary>Gets the file path of the active protocol profile, if loaded from disk.</summary>
    public string? ActiveProtocolFilePath => _activeProtocolFilePath;
    /// <summary>Gets the number of FTDI dongles currently connected.</summary>
    public int ConnectedDongleCount => _ftdiManager.ConnectedDeviceCount;
    /// <summary>Gets how many connected dongles are currently actively streaming UART traffic.</summary>
    public int StreamingDongleCount => _telemetry.Values.Count(t => t.IsStreaming);

    /// <summary>
    /// Initializes a new instance of <see cref="MultiDongleCoordinator"/>, resolves the initial protocol path,
    /// configures the USB hot-plug monitor, and wires hardware manager events.
    /// </summary>
    /// <param name="ftdiManager">Low-level manager that opens FTDI devices and parses UART frames.</param>
    /// <param name="deviceMonitor">WMI USB hot-plug watcher for FTDI insertion/removal events.</param>
    /// <param name="persistence">Batched SQLite persistence service for device registration and UART byte storage.</param>
    /// <param name="options">Service configuration options.</param>
    /// <param name="logger">Logger for connection, protocol, and error events.</param>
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

        // Record either the user-configured protocol file path or the resolved path of the active built-in profile.
        _activeProtocolFilePath = !string.IsNullOrWhiteSpace(_options.ProtocolProfilePath)
            ? _options.ProtocolProfilePath
            : ProtocolDefinitionLoader.ResolveBuiltInPath(_ftdiManager.ActiveProtocol.Id);

        // Inform the USB hot-plug monitor which FTDI chip/VID/PID rules apply for the active protocol.
        _deviceMonitor.SetProtocolDefinition(_ftdiManager.ActiveProtocol);
        WireManagerEvents();
    }

    /// <summary>
    /// Attaches event handlers to <see cref="FtdiUartManager"/> and <see cref="DeviceMonitorService"/>.
    /// </summary>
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

    /// <summary>
    /// Starts the coordinator: scans currently attached FTDI dongles, starts USB hot-plug monitoring,
    /// and optionally starts the periodic reconciliation background loop.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel initial device scanning.</param>
    /// <returns>A <see cref="Task"/> that completes once startup initialization finishes.</returns>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;
        _started = true;

        // 1. Discover and connect every matching FTDI dongle already plugged into USB.
        await ScanAndConnectAllAsync(cancellationToken).ConfigureAwait(false);

        // 2. Start WMI USB hot-plug detection if enabled in settings (non-fatal if WMI fails).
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

        // 3. Start periodic safety reconciliation loop if configured (> 0 seconds).
        if (_options.ReconciliationIntervalSeconds > 0)
        {
            _reconcileCts = new CancellationTokenSource();
            _reconcileTask = Task.Run(() => RunReconciliationLoopAsync(_reconcileCts.Token));
        }
    }

    /// <summary>
    /// Stops periodic reconciliation, USB hot-plug monitoring, and active UART streaming on all connected dongles.
    /// </summary>
    public void Stop()
    {
        if (!_started) return;
        _started = false;
        _reconcileCts?.Cancel();
        _reconcileCts?.Dispose();
        _reconcileCts = null;
        _reconcileTask = null;
        _deviceMonitor.Stop();

        // Gracefully stop UART reader loops on every connected dongle.
        foreach (var device in _ftdiManager.GetConnectedDevices())
        {
            _ftdiManager.StopDeviceCommunication(device.SerialNumber);
        }
    }

    /// <summary>
    /// Returns metadata describing the currently active <see cref="ProtocolDefinition"/>.
    /// </summary>
    /// <param name="includeJson">When <see langword="true"/>, embeds the full serialized JSON profile in the DTO.</param>
    /// <returns>A <see cref="ProtocolProfileInfoDto"/> snapshot of the active protocol.</returns>
    public ProtocolProfileInfoDto GetActiveProtocolInfo(bool includeJson = true) =>
        ToProtocolInfoDto(_ftdiManager.ActiveProtocol, _activeProtocolFilePath, includeJson);

    /// <summary>
    /// Lists all built-in and custom directory protocol profiles discovered on disk,
    /// ensuring the currently active profile is always included in the returned list.
    /// </summary>
    /// <returns>A read-only list of available protocol profiles (without full JSON bodies).</returns>
    public IReadOnlyList<ProtocolProfileInfoDto> ListAvailableProtocols()
    {
        var discovered = ProtocolDefinitionLoader.DiscoverProfiles(_options.ProtocolProfilesDirectory);
        var list = discovered
            .Select(item => ToProtocolInfoDto(item.Definition, item.FilePath, includeJson: false))
            .ToList();

        // If the active protocol was loaded ad-hoc (e.g., via raw JSON) and isn't in the discovered folder, prepend it.
        if (!list.Any(p => string.Equals(p.Id, ActiveProtocol.Id, StringComparison.OrdinalIgnoreCase)))
            list.Insert(0, GetActiveProtocolInfo(includeJson: false));

        return list;
    }

    /// <summary>
    /// Dynamically loads a protocol JSON definition, updates hardware/FTDI filtering on the observer,
    /// switches the UART/framing engine, and optionally re-scans connected FTDI dongles.
    /// </summary>
    /// <param name="request">Request specifying either inline <c>ProtocolJson</c> or a <c>FilePath</c>, plus <c>RescanDevices</c>.</param>
    /// <param name="cancellationToken">Token to cancel optional device re-scanning.</param>
    /// <returns>Metadata for the newly activated protocol profile.</returns>
    public async Task<ProtocolProfileInfoDto> LoadProtocolAsync(
        LoadProtocolRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        ProtocolDefinition definition;
        string? resolvedPath = null;

        // Prefer inline JSON if provided; otherwise load from a file path or built-in profile ID.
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

        // Apply the new protocol to both the USB monitor and FTDI UART manager, then reset per-dongle telemetry.
        _deviceMonitor.SetProtocolDefinition(definition);
        _ftdiManager.LoadProtocolDefinition(definition);
        _activeProtocolFilePath = resolvedPath;
        _telemetry.Clear();

        var info = GetActiveProtocolInfo(includeJson: true);
        _logger.LogInformation("Loaded protocol profile '{ProtocolId}' ({ProtocolName}).", definition.Id, definition.Name);
        ProtocolChanged?.Invoke(info);

        // Re-scan USB devices under the new protocol rules if requested.
        if (request.RescanDevices)
            await ScanAndConnectAllAsync(cancellationToken).ConfigureAwait(false);

        return info;
    }

    /// <summary>
    /// Background timer loop that periodically re-scans FTDI USB devices as a fallback in case a WMI hot-plug event is missed.
    /// </summary>
    /// <param name="cancellationToken">Token cancelled when <see cref="Stop"/> or <see cref="Dispose"/> runs.</param>
    /// <returns>A <see cref="Task"/> representing the background timer loop.</returns>
    private async Task RunReconciliationLoopAsync(CancellationToken cancellationToken)
    {
        // Enforce a minimum 2-second interval so rapid loops cannot hammer USB enumeration.
        TimeSpan interval = TimeSpan.FromSeconds(Math.Max(2, _options.ReconciliationIntervalSeconds));
        try
        {
            // PeriodicTimer ticks asynchronously without Thread.Sleep or overlapping timer callbacks.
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
                    // Log at Debug level so routine transient USB busy states don't spam warnings.
                    _logger.LogDebug(ex, "Periodic FTDI USB reconciliation scan encountered an error.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal exit when _reconcileCts is cancelled.
        }
    }

    /// <summary>
    /// Scans all connected FTDI USB devices matching the active protocol, probes each,
    /// persists metadata, and optionally starts streaming.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel device registration.</param>
    /// <returns>List of newly discovered and connected dongles.</returns>
    public async Task<IReadOnlyList<DongleInfoDto>> ScanAndConnectAllAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var discovered = _ftdiManager.DiscoverAndConnectAllDevices();
        var results = new List<DongleInfoDto>(discovered.Count);

        // Register each newly opened dongle in SQLite, optionally start streaming, and notify pipe clients.
        foreach (var dongle in discovered)
        {
            await RegisterAndMaybeStartAsync(dongle, cancellationToken).ConfigureAwait(false);
            var dto = ToDongleDto(dongle);
            results.Add(dto);
            DeviceConnected?.Invoke(dto);
        }

        return results;
    }

    /// <summary>
    /// Connects a single FTDI dongle by its USB serial number (or returns its existing DTO if already open).
    /// </summary>
    /// <param name="serial">FTDI USB serial number.</param>
    /// <param name="cancellationToken">Token to cancel SQLite device registration.</param>
    /// <returns>The connected <see cref="DongleInfoDto"/>, or <see langword="null"/> if the serial is blank or could not be opened.</returns>
    public async Task<DongleInfoDto?> ConnectDeviceAsync(string serial, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(serial))
            return null;

        // If already connected in FtdiUartManager, return its current info without re-opening the port.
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

    /// <summary>
    /// Closes and removes a connected FTDI dongle by serial number and clears its telemetry counters.
    /// </summary>
    /// <param name="serial">FTDI USB serial number.</param>
    /// <returns><see langword="true"/> if the dongle was connected and removed; otherwise <see langword="false"/>.</returns>
    public bool DisconnectDevice(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
            return false;

        bool removed = _ftdiManager.RemoveDevice(serial);
        _telemetry.TryRemove(serial, out _);
        return removed;
    }

    /// <summary>
    /// Handles a disconnection callback from <see cref="FtdiUartManager"/> (for example, when a read fails due to unplugging).
    /// </summary>
    private void HandleManagerDeviceDisconnected(string serial)
    {
        _telemetry.TryRemove(serial, out _);
        DeviceDisconnected?.Invoke(serial);
    }

    /// <summary>
    /// Starts UART reading/streaming on an already-connected dongle and notifies status listeners.
    /// </summary>
    /// <param name="serial">FTDI USB serial number.</param>
    /// <returns><see langword="true"/> if streaming started successfully.</returns>
    public bool StartDevice(string serial)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool ok = _ftdiManager.StartDeviceCommunication(serial);
        if (ok && _ftdiManager.TryGetDeviceInfo(serial, out var info) && info is not null)
            DeviceStatusChanged?.Invoke(ToDongleDto(info));
        return ok;
    }

    /// <summary>
    /// Stops UART reading/streaming on a connected dongle (leaving the device registered) and notifies status listeners.
    /// </summary>
    /// <param name="serial">FTDI USB serial number.</param>
    /// <returns><see langword="true"/> if streaming stopped successfully.</returns>
    public bool StopDevice(string serial)
    {
        bool ok = _ftdiManager.StopDeviceCommunication(serial);
        if (ok && _ftdiManager.TryGetDeviceInfo(serial, out var info) && info is not null)
            DeviceStatusChanged?.Invoke(ToDongleDto(info));
        return ok;
    }

    /// <summary>
    /// Returns a snapshot list of all currently connected FTDI dongles and their live telemetry counters.
    /// </summary>
    /// <returns>Read-only list of <see cref="DongleInfoDto"/> snapshots.</returns>
    public IReadOnlyList<DongleInfoDto> GetDevices()
    {
        return _ftdiManager.GetConnectedDevices().Select(ToDongleDto).ToList();
    }

    /// <summary>
    /// Encodes and sends a generic protocol command (from raw hex, text frame, named protocol command, or packet fields)
    /// to a specific dongle, emitting a TX event and optionally waiting for a response frame.
    /// </summary>
    /// <param name="request">Command payload and target dongle serial number.</param>
    /// <param name="cancellationToken">Token to cancel waiting for a response.</param>
    /// <returns>Decoded response <see cref="Esp3PacketDto"/> if <c>AwaitResponse</c> is true; otherwise <see langword="null"/>.</returns>
    public async Task<Esp3PacketDto?> SendProtocolCommandAsync(
        ProtocolCommandRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SerialNumber))
            throw new ArgumentException("SerialNumber is required.", nameof(request));

        // Build codec/decoder helpers using the currently active JSON protocol definition.
        var protocol = ActiveProtocol;
        var codec = new ProtocolFrameCodec(protocol);
        var decoder = new ProtocolPacketDecoder(protocol);
        // Clamp response timeout between 50ms and 30,000ms (default 1000ms if <= 0).
        TimeSpan timeout = TimeSpan.FromMilliseconds(Math.Clamp(request.TimeoutMs <= 0 ? 1000 : request.TimeoutMs, 50, 30_000));

        ProtocolFrame txFrame;
        byte[] wireBytes;

        // Choose one of four input modes in priority order:
        if (!string.IsNullOrWhiteSpace(request.RawFrameHex))
        {
            // Mode 1: Raw pre-framed hex bytes; attempt to parse them back into a ProtocolFrame for TX logging/display.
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
            // Mode 2: Text/AT-style command encoded according to the protocol's text framing rules.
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
            // Mode 3: Named command defined in the JSON protocol's "Commands" section.
            var cmd = protocol.FindCommand(request.CommandId)
                ?? throw new KeyNotFoundException($"Command '{request.CommandId}' not found in protocol '{protocol.Id}'.");
            byte[]? parameters = request.ParametersHex is null ? null : ParseHex(request.ParametersHex);
            byte[]? optional = request.OptionalDataHex is null ? null : ParseHex(request.OptionalDataHex);
            (txFrame, wireBytes) = codec.BuildCommand(cmd, parameters, optional);
        }
        else
        {
            // Mode 4: Explicit PacketType + DataHex + OptionalDataHex encoded with the protocol's framing codec.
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

        // Decode the outgoing frame for live TX telemetry and pipe subscribers, then send the raw wire bytes.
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

    /// <summary>
    /// Sends a raw or structured EnOcean ESP3 packet to a dongle and optionally awaits the dongle's response.
    /// </summary>
    /// <param name="request">ESP3 packet parameters and target dongle serial number.</param>
    /// <param name="cancellationToken">Token to cancel waiting for the write or response.</param>
    /// <returns>The response <see cref="Esp3PacketDto"/> if <c>AwaitResponse</c> is true; otherwise <see langword="null"/>.</returns>
    public async Task<Esp3PacketDto?> SendEsp3Async(SendEsp3RequestDto request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.SerialNumber))
            throw new ArgumentException("SerialNumber is required.", nameof(request));

        Esp3Packet packet;
        if (!string.IsNullOrWhiteSpace(request.RawFrameHex))
        {
            // Parse and validate a complete raw ESP3 frame supplied as hex bytes.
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
            // Build an Esp3Packet directly from packet type, data bytes, and optional data bytes.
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

        // Either send and wait synchronously (async) for a matching response, or fire-and-forget the write.
        if (request.AwaitResponse)
        {
            var resp = await _ftdiManager.SendCommandAndWaitResponseAsync(
                request.SerialNumber, packet, timeout, cancellationToken).ConfigureAwait(false);
            return ToPacketDto(request.SerialNumber, resp, "RX");
        }

        await _ftdiManager.SendPacketAsync(request.SerialNumber, packet, cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Sends an EnOcean ESP3 Common Command (for example, read version, read base ID, or reset) to a dongle.
    /// </summary>
    /// <param name="request">Common command code, optional hex parameters, and target serial number.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The dongle's response packet DTO if <c>AwaitResponse</c> is true; otherwise <see langword="null"/>.</returns>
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

    /// <summary>
    /// Builds and transmits an EnOcean ERP1 radio telegram through the specified dongle.
    /// </summary>
    /// <param name="request">ERP1 parameters (RORG, payload hex, sender ID hex, status byte, optional data).</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The dongle's response packet DTO if <c>AwaitResponse</c> is true; otherwise <see langword="null"/>.</returns>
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

    /// <summary>
    /// Builds and transmits an EnOcean ERP2 radio telegram through the specified dongle.
    /// </summary>
    /// <param name="request">ERP2 payload hex, optional data hex, and target serial number.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The dongle's response packet DTO if <c>AwaitResponse</c> is true; otherwise <see langword="null"/>.</returns>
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

    /// <summary>
    /// Ensures telemetry tracking and a SQLite device record exist for a newly connected dongle,
    /// and starts UART streaming if <see cref="CoreServiceOptions.AutoStartDevices"/> is enabled.
    /// </summary>
    private async Task RegisterAndMaybeStartAsync(EnOceanDongleDevice dongle, CancellationToken cancellationToken)
    {
        // Ensure a DongleTelemetry entry exists for this serial number before bytes arrive.
        _telemetry.GetOrAdd(dongle.SerialNumber, _ => new DongleTelemetry());

        try
        {
            // Persist dongle metadata (firmware version, frequency, EurID) in SQLite; log and continue if DB fails.
            await _persistence.EnsureDeviceRegisteredAsync(dongle, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist FTDI device {Serial}.", dongle.SerialNumber);
        }

        // Automatically start the background UART read loop unless disabled by configuration.
        if (_options.AutoStartDevices)
            _ftdiManager.StartDeviceCommunication(dongle.SerialNumber);

        _logger.LogInformation("Connected FTDI device {Serial} ({Protocol}): {Info}", dongle.SerialNumber, dongle.ProtocolId, dongle);
    }

    /// <summary>
    /// Handles a USB insertion event from <see cref="DeviceMonitorService"/>.
    /// Retries opening the FTDI chip with linear backoff because Windows/FTDI drivers often need
    /// a brief moment after USB plug-in before the device handle can be opened.
    /// </summary>
    private void HandleHotPlugConnected(string serial)
    {
        // Offload retries to a background task so the WMI event listener thread is never blocked.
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

    /// <summary>
    /// Handles a USB removal event from <see cref="DeviceMonitorService"/> by disconnecting the dongle.
    /// </summary>
    private void HandleHotPlugDisconnected(string serial)
    {
        _logger.LogInformation("FTDI device hot-unplugged: {Serial}", serial);
        DisconnectDevice(serial);
    }

    /// <summary>
    /// Called on a dongle's UART RX thread whenever raw bytes arrive.
    /// Updates byte/timestamp telemetry atomically, queues the bytes for batched SQLite storage,
    /// and notifies raw-byte pipe subscribers.
    /// </summary>
    private void HandleRawDataReceived(string serial, byte[] data)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        // Interlocked.Add / Volatile.Write update counters lock-free across concurrent dongle threads.
        Interlocked.Add(ref stats.RxBytes, data.Length);
        Volatile.Write(ref stats.LastActivityTicks, DateTime.UtcNow.Ticks);

        // Non-blocking enqueue into the SQLite batch writer channel.
        _persistence.EnqueueUartData(serial, data, DateTime.UtcNow);

        RawDataReceived?.Invoke(new RawUartDataDto
        {
            SerialNumber = serial,
            DataHex = Convert.ToHexString(data),
            TimestampUtc = DateTime.UtcNow
        });
    }

    /// <summary>
    /// Updates TX byte and activity timestamp counters whenever bytes are written to a dongle.
    /// </summary>
    private void HandleRawDataSent(string serial, byte[] data)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        Interlocked.Add(ref stats.TxBytes, data.Length);
        Volatile.Write(ref stats.LastActivityTicks, DateTime.UtcNow.Ticks);
    }

    /// <summary>
    /// Called when the framing parser decodes a complete protocol packet from incoming UART bytes.
    /// Increments RX packet counters and broadcasts the decoded DTO to pipe subscribers.
    /// </summary>
    private void HandleProtocolPacketReceived(string serial, DecodedProtocolPacket decoded)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        Interlocked.Increment(ref stats.RxPackets);
        Volatile.Write(ref stats.LastActivityTicks, DateTime.UtcNow.Ticks);

        Esp3PacketReceived?.Invoke(ToPacketDto(serial, decoded, "RX"));
    }

    /// <summary>
    /// Wraps an outgoing <see cref="Esp3Packet"/> into a <see cref="ProtocolFrame"/>, decodes its fields
    /// for human-readable inspection, and emits a TX event.
    /// </summary>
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

    /// <summary>
    /// Updates TX packet counters and raises <see cref="Esp3PacketSent"/> for an already-decoded outgoing packet.
    /// </summary>
    private void EmitSentDecodedPacket(string serial, DecodedProtocolPacket decoded)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        Interlocked.Increment(ref stats.TxPackets);
        Volatile.Write(ref stats.LastActivityTicks, DateTime.UtcNow.Ticks);

        Esp3PacketSent?.Invoke(ToPacketDto(serial, decoded, "TX"));
    }

    /// <summary>Marks a dongle as actively streaming in its telemetry record.</summary>
    private void HandleDeviceStarted(string serial)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        stats.IsStreaming = true;
    }

    /// <summary>Marks a dongle as stopped (not streaming) in its telemetry record.</summary>
    private void HandleDeviceStopped(string serial)
    {
        if (_telemetry.TryGetValue(serial, out var stats))
            stats.IsStreaming = false;
    }

    /// <summary>Increments a dongle's error counter, logs the exception, and broadcasts <see cref="DeviceError"/>.</summary>
    private void HandleDeviceError(string serial, Exception ex)
    {
        var stats = _telemetry.GetOrAdd(serial, _ => new DongleTelemetry());
        Interlocked.Increment(ref stats.Errors);
        _logger.LogWarning(ex, "FTDI device {Serial} reported an error.", serial);
        DeviceError?.Invoke(serial, ex.Message);
    }

    /// <summary>
    /// Maps an <see cref="EnOceanDongleDevice"/> plus its atomic in-memory telemetry counters
    /// into a serializable <see cref="DongleInfoDto"/> for Named Pipe clients.
    /// </summary>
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

    /// <summary>
    /// Converts a <see cref="ProtocolDefinition"/> into a <see cref="ProtocolProfileInfoDto"/> summary
    /// (optionally including the full serialized JSON text).
    /// </summary>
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

    /// <summary>
    /// Decodes a raw <see cref="Esp3Packet"/> using the EnOcean Equipment Profile (EEP) registry
    /// and maps it into an <see cref="Esp3PacketDto"/> for pipe clients.
    /// </summary>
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

    /// <summary>
    /// Maps an already-decoded generic <see cref="DecodedProtocolPacket"/> into an <see cref="Esp3PacketDto"/>
    /// for Named Pipe transport.
    /// </summary>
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

    /// <summary>
    /// Parses an optional hex string (ignoring spaces and hyphens) into a <see langword="byte"/> array.
    /// </summary>
    private static byte[] ParseHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return Array.Empty<byte>();

        string cleaned = hex.Replace(" ", string.Empty).Replace("-", string.Empty);
        return Convert.FromHexString(cleaned);
    }

    /// <summary>
    /// Unsubscribes all FTDI and USB monitor event handlers, cancels reconciliation, and disposes hardware services.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Unhook events before disposing managers so no callbacks fire against disposed state.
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
