using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FTD2XX_NET;
using UARTLib.Protocols;

namespace UARTLib;

/// <summary>
/// Configuration options for <see cref="FtdiUartSniffer"/>.
/// Unset properties fall back to the active <see cref="ProtocolDefinition"/>'s UART settings.
/// </summary>
public sealed class FtdiSnifferOptions
{
    private uint? _baudRate;
    private byte? _latencyMs;
    private uint? _readTimeoutMs;
    private uint? _writeTimeoutMs;
    private TimeSpan? _probeTimeout;
    private TimeSpan? _defaultCommandTimeout;
    private int? _probeRetries;
    private int? _pollIntervalMs;

    public uint BaudRate
    {
        get => _baudRate ?? EnOceanConstants.DefaultBaudRate;
        init => _baudRate = value;
    }

    public byte LatencyMs
    {
        get => _latencyMs ?? EnOceanConstants.DefaultLatencyMs;
        init => _latencyMs = value;
    }

    public uint ReadTimeoutMs
    {
        get => _readTimeoutMs ?? EnOceanConstants.DefaultReadTimeoutMs;
        init => _readTimeoutMs = value;
    }

    public uint WriteTimeoutMs
    {
        get => _writeTimeoutMs ?? EnOceanConstants.DefaultWriteTimeoutMs;
        init => _writeTimeoutMs = value;
    }

    public TimeSpan ProbeTimeout
    {
        get => _probeTimeout ?? TimeSpan.FromMilliseconds(600);
        init => _probeTimeout = value;
    }

    public TimeSpan DefaultCommandTimeout
    {
        get => _defaultCommandTimeout ?? TimeSpan.FromMilliseconds(1000);
        init => _defaultCommandTimeout = value;
    }

    public int ProbeRetries
    {
        get => _probeRetries ?? 2;
        init => _probeRetries = value;
    }

    public int PollIntervalMs
    {
        get => _pollIntervalMs ?? 1;
        init => _pollIntervalMs = value;
    }

    internal uint? ExplicitBaudRate => _baudRate;
    internal byte? ExplicitLatencyMs => _latencyMs;
    internal uint? ExplicitReadTimeoutMs => _readTimeoutMs;
    internal uint? ExplicitWriteTimeoutMs => _writeTimeoutMs;
    internal TimeSpan? ExplicitProbeTimeout => _probeTimeout;
    internal TimeSpan? ExplicitDefaultCommandTimeout => _defaultCommandTimeout;
    internal int? ExplicitProbeRetries => _probeRetries;
    internal int? ExplicitPollIntervalMs => _pollIntervalMs;
}

public class FtdiUartSniffer : IDisposable
{
    private sealed record TxRequest(byte[] Frame, TaskCompletionSource<bool>? Completion);

    private readonly IFtdiDevice _ftdi;
    private readonly FtdiSnifferOptions _options;
    private readonly ProtocolDefinition _protocol;
    private readonly ProtocolFrameCodec _codec;
    private readonly ProtocolPacketDecoder _decoder;
    private readonly ProtocolStreamParser _parser;

    private readonly ConcurrentQueue<TxRequest> _txQueue = new();
    private readonly SemaphoreSlim _txSignal = new(0);
    private readonly SemaphoreSlim _commandLock = new(1, 1);
    private readonly object _lifecycleLock = new();
    private readonly object _parserLock = new();
    private readonly object _pendingResponseLock = new();

    private CancellationTokenSource? _cts;
    private Thread? _readThread;
    private Thread? _writeThread;
    private TaskCompletionSource<ProtocolFrame>? _pendingResponseTcs;
    private volatile bool _running;
    private bool _disposed;

    public ProtocolDefinition ActiveProtocol => _protocol;
    public string SerialNumber { get; private set; } = string.Empty;
    public EnOceanDongleDevice? DeviceInfo { get; private set; }
    public bool IsOpen => _ftdi.IsOpen;
    public bool IsRunning => _running;

    public event Action<byte[]>? OnDataReceived;
    public event Action<byte[]>? OnDataSent;
    public event Action<Esp3Packet>? OnTelegramReceived;
    public event Action<DecodedProtocolPacket>? OnProtocolPacketReceived;
    public event Action<Exception>? OnError;
    public event Action? OnDisconnected;

    public FtdiUartSniffer() : this(new FtdiDeviceAdapter(), new FtdiSnifferOptions(), null) { }

    public FtdiUartSniffer(IFtdiDevice ftdiDevice, FtdiSnifferOptions? options = null, ProtocolDefinition? protocol = null)
    {
        _ftdi = ftdiDevice ?? throw new ArgumentNullException(nameof(ftdiDevice));
        _options = options ?? new FtdiSnifferOptions();
        _protocol = protocol ?? ProtocolDefinitionLoader.Default;
        _codec = new ProtocolFrameCodec(_protocol);
        _decoder = new ProtocolPacketDecoder(_protocol);
        _parser = new ProtocolStreamParser(_protocol.Communication.Framing, _protocol.Id);
        _parser.FrameReceived += HandleParsedFrame;
    }

    private uint EffectiveBaudRate => _options.ExplicitBaudRate ?? _protocol.Communication.Uart.BaudRate;
    private byte EffectiveLatencyMs => _options.ExplicitLatencyMs ?? _protocol.Communication.Uart.LatencyMs;
    private uint EffectiveReadTimeoutMs => _options.ExplicitReadTimeoutMs ?? _protocol.Communication.Uart.ReadTimeoutMs;
    private uint EffectiveWriteTimeoutMs => _options.ExplicitWriteTimeoutMs ?? _protocol.Communication.Uart.WriteTimeoutMs;
    private TimeSpan EffectiveProbeTimeout => _options.ExplicitProbeTimeout ?? TimeSpan.FromMilliseconds(_protocol.Communication.Uart.ProbeTimeoutMs);
    private TimeSpan EffectiveCommandTimeout => _options.ExplicitDefaultCommandTimeout ?? TimeSpan.FromMilliseconds(_protocol.Communication.Uart.DefaultCommandTimeoutMs);
    private int EffectiveProbeRetries => Math.Max(1, _options.ExplicitProbeRetries ?? _protocol.Communication.Uart.ProbeRetries);
    private int EffectivePollIntervalMs => Math.Max(1, _options.ExplicitPollIntervalMs ?? _protocol.Communication.Uart.PollIntervalMs);

    private void HandleParsedFrame(object? sender, ProtocolFrame frame)
    {
        if (frame.IsResponse)
        {
            TaskCompletionSource<ProtocolFrame>? waiter;
            lock (_pendingResponseLock)
            {
                waiter = _pendingResponseTcs;
                _pendingResponseTcs = null;
            }
            waiter?.TrySetResult(frame);
        }

        if (OnProtocolPacketReceived is not null)
        {
            var decoded = _decoder.Decode(frame, "RX");
            OnProtocolPacketReceived.Invoke(decoded);
        }

        if (OnTelegramReceived is not null && (_protocol.HasTag("esp3") || _protocol.Communication.Framing.Mode == ProtocolFramingMode.SyncLengthCrc))
        {
            OnTelegramReceived.Invoke(frame.ToEsp3Packet());
        }
    }

    /// <summary>
    /// Opens an FTDI USB device by serial number, configures UART settings from the active <see cref="ProtocolDefinition"/>,
    /// and probes the device using the protocol's JSON identification steps.
    /// Closes the FTDI handle and returns null if the device cannot be opened or fails required identification probes.
    /// </summary>
    public EnOceanDongleDevice? OpenBySerialNumber(string serial)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(serial))
            return null;

        var status = _ftdi.OpenBySerialNumber(serial);
        if (status != FTDI.FT_STATUS.FT_OK)
            return null;

        SerialNumber = serial;

        if (!ConfigureUartFromProtocol())
        {
            _ftdi.Close();
            return null;
        }

        var device = ProbeDongleInfo();
        if (!device.Supported)
        {
            _ftdi.Close();
            DeviceInfo = null;
            return null;
        }

        DeviceInfo = device;
        return device;
    }

    public bool OpenByIndex(uint index = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var status = _ftdi.OpenByIndex(index);
        if (status != FTDI.FT_STATUS.FT_OK)
            return false;

        if (_ftdi.GetSerialNumber(out string serial) == FTDI.FT_STATUS.FT_OK && !string.IsNullOrEmpty(serial))
            SerialNumber = serial;

        if (!ConfigureUartFromProtocol())
        {
            _ftdi.Close();
            return false;
        }

        return true;
    }

    public EnOceanDongleDevice? OpenEnOceanByIndex(uint index = 0)
    {
        if (!OpenByIndex(index))
            return null;

        var device = ProbeDongleInfo();
        if (!device.Supported)
        {
            _ftdi.Close();
            DeviceInfo = null;
            return null;
        }

        DeviceInfo = device;
        return device;
    }

    private bool ConfigureUartFromProtocol()
    {
        var uart = _protocol.Communication.Uart;
        _ftdi.ResetDevice();

        if (_ftdi.SetBaudRate(EffectiveBaudRate) != FTDI.FT_STATUS.FT_OK)
            return false;

        if (_ftdi.SetDataCharacteristics(uart.FtdiDataBits, uart.FtdiStopBits, uart.FtdiParity) != FTDI.FT_STATUS.FT_OK)
            return false;

        if (_ftdi.SetFlowControl(uart.FtdiFlowControl, uart.XonChar, uart.XoffChar) != FTDI.FT_STATUS.FT_OK)
            return false;

        _ftdi.SetLatency(EffectiveLatencyMs);
        _ftdi.SetTimeouts(EffectiveReadTimeoutMs, EffectiveWriteTimeoutMs);
        _ftdi.Purge(FTDI.FT_PURGE.FT_PURGE_RX | FTDI.FT_PURGE.FT_PURGE_TX);

        return true;
    }

    /// <summary>
    /// Executes the active <see cref="ProtocolDefinition.Identification"/> probes, extracts fields,
    /// and classifies the connected device family.
    /// </summary>
    public EnOceanDongleDevice ProbeDongleInfo()
    {
        var device = new EnOceanDongleDevice(SerialNumber)
        {
            ProtocolId = _protocol.Id,
            ProtocolName = _protocol.Name
        };

        if (_ftdi.GetDescription(out string ftdiDesc) == FTDI.FT_STATUS.FT_OK && !string.IsNullOrWhiteSpace(ftdiDesc))
            device.FtdiDescription = ftdiDesc.Trim();

        FTDI.FT_DEVICE ftdiType = FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN;
        if (_ftdi.GetDeviceType(ref ftdiType) == FTDI.FT_STATUS.FT_OK && ftdiType != FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN)
            device.FtdiDeviceType = ftdiType.ToString();

        var ident = _protocol.Identification;
        var extracted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var probe in ident.Probes)
        {
            byte[] probeFrame = BuildProbeFrame(probe);
            if (probeFrame.Length == 0)
            {
                if (ident.RequireProbeSuccess && probe.Required)
                {
                    device.Supported = false;
                    return device;
                }
                continue;
            }

            int attempts = Math.Max(1, probe.Retries ?? EffectiveProbeRetries);
            TimeSpan timeout = probe.TimeoutMs.HasValue
                ? TimeSpan.FromMilliseconds(probe.TimeoutMs.Value)
                : EffectiveProbeTimeout;

            ProtocolFrame? matchedResponse = null;
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                if (attempt > 0)
                    _ftdi.Purge(FTDI.FT_PURGE.FT_PURGE_RX);

                var filterCondition = _protocol.Communication.Framing.ResponseMatchMode == ProtocolResponseMatchMode.AnyPacket
                    ? probe.ExpectedResponse
                    : null;

                var candidate = TryDirectFrameSync(probeFrame, timeout, filterCondition);
                if (candidate is not null && _decoder.MatchesCondition(probe.ExpectedResponse, candidate))
                {
                    matchedResponse = candidate;
                    break;
                }
            }

            if (matchedResponse is null)
            {
                if (ident.RequireProbeSuccess && probe.Required)
                {
                    device.Supported = false;
                    return device;
                }
                continue;
            }

            foreach (var kv in _decoder.ExtractProbeFields(probe, matchedResponse))
                extracted[kv.Key] = kv.Value;
        }

        foreach (var defKv in ident.Defaults)
        {
            if (!extracted.TryGetValue(defKv.Key, out var existing) || string.IsNullOrWhiteSpace(existing))
                extracted[defKv.Key] = defKv.Value;
        }

        ApplyExtractedMetadata(device, extracted);
        ClassifyDeviceFamily(device, ident);

        device.AppName = BuildAppName(ident.AppNameTemplate, device, extracted);
        if (device.SupportedCommunicationProtocols.Length == 0 && !string.IsNullOrWhiteSpace(device.Protocol))
            device.SupportedCommunicationProtocols = new[] { device.Protocol };

        device.AdditionalSerialDeviceInfo = string.IsNullOrEmpty(device.FtdiDescription)
            ? device.FtdiDeviceType
            : $"{device.FtdiDescription} ({device.FtdiDeviceType})".Trim();
        device.IsConnected = true;
        device.Supported = true;

        return device;
    }

    private byte[] BuildProbeFrame(ProbeStepDefinition probe)
    {
        if (!string.IsNullOrWhiteSpace(probe.RawFrameHex))
            return ProtocolDefinitionLoader.ParseHexOrEmpty(probe.RawFrameHex);

        if (!string.IsNullOrWhiteSpace(probe.TextCommand))
            return _codec.EncodeTextFrame(probe.TextCommand);

        if (probe.PacketType.HasValue && !string.IsNullOrWhiteSpace(probe.DataHex))
        {
            byte[] data = ProtocolDefinitionLoader.ParseHexOrEmpty(probe.DataHex);
            byte[] opt = ProtocolDefinitionLoader.ParseHexOrEmpty(probe.OptionalDataHex);
            return _codec.EncodeFrame(probe.PacketType.Value, data, opt);
        }

        if (!string.IsNullOrWhiteSpace(probe.CommandId))
        {
            var cmd = _protocol.FindCommand(probe.CommandId);
            if (cmd is not null)
                return _codec.BuildCommand(cmd).WireBytes;
        }

        return Array.Empty<byte>();
    }

    private static void ApplyExtractedMetadata(EnOceanDongleDevice device, Dictionary<string, string> extracted)
    {
        foreach (var kv in extracted)
            device.Metadata[kv.Key] = kv.Value;

        if (extracted.TryGetValue("AppVersion", out var appVer)) device.AppVersion = appVer;
        if (extracted.TryGetValue("ApiVersion", out var apiVer)) device.ApiVersion = apiVer;
        if (extracted.TryGetValue("EurID", out var eurId)) device.EurID = eurId;
        if (extracted.TryGetValue("ChipVersion", out var chipVer)) device.ChipVersion = chipVer;
        if (extracted.TryGetValue("AppDescription", out var appDesc)) device.AppDescription = appDesc;
        if (extracted.TryGetValue("Frequency", out var freq)) device.Frequency = freq;
        if (extracted.TryGetValue("Protocol", out var proto)) device.Protocol = proto;
        if (extracted.TryGetValue("BaseId", out var baseId)) device.BaseId = baseId;
        if (extracted.TryGetValue("RemainingBaseIdWrites", out var writes) &&
            byte.TryParse(writes, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte w))
        {
            device.RemainingBaseIdWrites = w;
        }
    }

    private static void ClassifyDeviceFamily(EnOceanDongleDevice device, DeviceIdentificationDefinition ident)
    {
        string combined = $"{device.AppDescription} {device.FtdiDescription}".ToUpperInvariant();

        foreach (var rule in ident.DeviceFamilies)
        {
            if (!MatchesFamilyRule(rule, device, combined))
                continue;

            device.DeviceFamilyName = rule.FamilyId;
            if (Enum.TryParse<EnOceanDeviceFamily>(rule.FamilyId, ignoreCase: true, out var parsedFamily))
                device.DeviceFamily = parsedFamily;

            if (rule.SupportedProtocols.Count > 0)
                device.SupportedCommunicationProtocols = rule.SupportedProtocols.ToArray();
            return;
        }

        device.DeviceFamily = EnOceanDeviceFamily.Unknown;
        device.DeviceFamilyName = nameof(EnOceanDeviceFamily.Unknown);
    }

    private static bool MatchesFamilyRule(DeviceFamilyRule rule, EnOceanDongleDevice device, string combinedUpper)
    {
        bool hasAnyCriteria = false;

        if (rule.CombinedTextContainsAny.Count > 0)
        {
            hasAnyCriteria = true;
            if (!rule.CombinedTextContainsAny.Any(token =>
                    !string.IsNullOrWhiteSpace(token) &&
                    combinedUpper.Contains(token.ToUpperInvariant(), StringComparison.Ordinal)))
            {
                return false;
            }
        }

        if (rule.FrequencyContainsAny.Count > 0)
        {
            hasAnyCriteria = true;
            if (string.IsNullOrWhiteSpace(device.Frequency) ||
                !rule.FrequencyContainsAny.Any(token =>
                    !string.IsNullOrWhiteSpace(token) &&
                    device.Frequency.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(rule.ProtocolEquals))
        {
            hasAnyCriteria = true;
            if (!string.Equals(device.Protocol, rule.ProtocolEquals, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (rule.FtdiChipIn.Count > 0)
        {
            hasAnyCriteria = true;
            if (!rule.FtdiChipIn.Any(chip => string.Equals(chip, device.FtdiDeviceType, StringComparison.OrdinalIgnoreCase)))
                return false;
        }

        if (rule.RequireNonEmptyAppDescription)
        {
            hasAnyCriteria = true;
            if (string.IsNullOrWhiteSpace(device.AppDescription))
                return false;
        }

        return hasAnyCriteria;
    }

    private static string BuildAppName(string template, EnOceanDongleDevice device, Dictionary<string, string> extracted)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(device.AppDescription)) parts.Add(device.AppDescription);
            if (!string.IsNullOrWhiteSpace(device.Frequency) && !device.Frequency.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                parts.Add(device.Frequency);
            if (!string.IsNullOrWhiteSpace(device.Protocol)) parts.Add(device.Protocol);
            return string.Join(' ', parts);
        }

        string rendered = Regex.Replace(template, @"\{([A-Za-z0-9_]+)\}", match =>
        {
            string key = match.Groups[1].Value;
            if (!extracted.TryGetValue(key, out string? val) || string.IsNullOrWhiteSpace(val))
                return string.Empty;
            if (key.Equals("Frequency", StringComparison.OrdinalIgnoreCase) &&
                val.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                return string.Empty;
            return val;
        });

        return Regex.Replace(rendered, @"\s{2,}", " ").Trim();
    }

    /// <summary>
    /// Starts full-duplex background RX and TX worker threads.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_lifecycleLock)
        {
            if (_running) return;
            if (!_ftdi.IsOpen)
                throw new InvalidOperationException("FTDI device must be opened before starting communication.");

            _cts = new CancellationTokenSource();
            _running = true;

            _readThread = new Thread(ReadLoop)
            {
                IsBackground = true,
                Name = $"FtdiRead-{SerialNumber}"
            };
            _writeThread = new Thread(WriteLoop)
            {
                IsBackground = true,
                Name = $"FtdiWrite-{SerialNumber}"
            };

            _readThread.Start();
            _writeThread.Start();
        }
    }

    /// <summary>
    /// Stops full-duplex background RX and TX worker threads without closing the FTDI handle.
    /// </summary>
    public void Stop()
    {
        Thread? readThread;
        Thread? writeThread;
        CancellationTokenSource? cts;

        lock (_lifecycleLock)
        {
            if (!_running) return;
            _running = false;
            readThread = _readThread;
            writeThread = _writeThread;
            cts = _cts;
            _readThread = null;
            _writeThread = null;
            _cts = null;
        }

        try { cts?.Cancel(); } catch { }

        CancelPendingWaiters(new OperationCanceledException("FTDI communication stopped."));

        int currentThreadId = Environment.CurrentManagedThreadId;
        if (readThread is not null && readThread.ManagedThreadId != currentThreadId)
            readThread.Join(TimeSpan.FromSeconds(2));
        if (writeThread is not null && writeThread.ManagedThreadId != currentThreadId)
            writeThread.Join(TimeSpan.FromSeconds(2));

        cts?.Dispose();
    }

    public void SendCommand(byte[] payload)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0)
            throw new ArgumentException("Payload cannot be empty.", nameof(payload));

        var copy = new byte[payload.Length];
        Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);

        if (_txQueue.Count >= 4096)
            _txQueue.TryDequeue(out _);

        _txQueue.Enqueue(new TxRequest(copy, null));
        try { _txSignal.Release(); } catch (ObjectDisposedException) { }
    }

    public void SendPacket(Esp3Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        SendCommand(_codec.EncodeFrame(packet.PacketType, packet.Data, packet.OptionalData));
    }

    public async Task<bool> SendRawAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0)
            throw new ArgumentException("Payload cannot be empty.", nameof(payload));
        if (!_ftdi.IsOpen)
            throw new InvalidOperationException("FTDI device is not open.");

        var copy = new byte[payload.Length];
        Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);

        if (_running)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));

            _txQueue.Enqueue(new TxRequest(copy, tcs));
            _txSignal.Release();

            return await tcs.Task.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        bool ok = WriteAllBytes(copy, out var error);
        if (!ok)
            throw error ?? new IOException("Failed to write to FTDI device.");

        OnDataSent?.Invoke(copy);
        return true;
    }

    public Task<bool> SendPacketAsync(Esp3Packet packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return SendRawAsync(_codec.EncodeFrame(packet.PacketType, packet.Data, packet.OptionalData), cancellationToken);
    }

    /// <summary>
    /// Executes a command defined in the active <see cref="ProtocolDefinition"/> by ID or name.
    /// </summary>
    public async Task<DecodedProtocolPacket?> SendProtocolCommandAsync(
        string commandId,
        byte[]? parameters = null,
        byte[]? optionalData = null,
        bool? awaitResponse = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var cmd = _protocol.FindCommand(commandId)
            ?? throw new KeyNotFoundException($"Command '{commandId}' is not defined in protocol '{_protocol.Id}'.");

        var (_, wireBytes) = _codec.BuildCommand(cmd, parameters, optionalData);
        bool wait = awaitResponse ?? cmd.AwaitResponse;
        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromMilliseconds(cmd.TimeoutMs > 0 ? cmd.TimeoutMs : EffectiveCommandTimeout.TotalMilliseconds);

        return await SendRawFrameAsync(wireBytes, wait, effectiveTimeout, cancellationToken).ConfigureAwait(false);
    }

    public Task<DecodedProtocolPacket?> SendProtocolFrameAsync(
        byte packetType,
        byte[] data,
        byte[]? optionalData = null,
        bool awaitResponse = true,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        byte[] wire = _codec.EncodeFrame(packetType, data, optionalData);
        return SendRawFrameAsync(wire, awaitResponse, timeout, cancellationToken);
    }

    public async Task<DecodedProtocolPacket?> SendRawFrameAsync(
        byte[] rawFrame,
        bool awaitResponse = true,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(rawFrame);
        if (rawFrame.Length == 0)
            throw new ArgumentException("Frame cannot be empty.", nameof(rawFrame));
        if (!_ftdi.IsOpen)
            throw new InvalidOperationException("FTDI device is not open.");

        if (!awaitResponse)
        {
            await SendRawAsync(rawFrame, cancellationToken).ConfigureAwait(false);
            return null;
        }

        var responseFrame = await SendFrameAndWaitResponseAsync(rawFrame, timeout, cancellationToken).ConfigureAwait(false);
        return _decoder.Decode(responseFrame, "RX");
    }

    public async Task<Esp3Packet> SendCommandAndWaitResponseAsync(
        Esp3Packet commandPacket,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commandPacket);
        byte[] frame = _codec.EncodeFrame(commandPacket.PacketType, commandPacket.Data, commandPacket.OptionalData);
        var responseFrame = await SendFrameAndWaitResponseAsync(frame, timeout, cancellationToken).ConfigureAwait(false);
        return responseFrame.ToEsp3Packet();
    }

    public async Task<ProtocolFrame> SendFrameAndWaitResponseAsync(
        byte[] frame,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(frame);
        if (!_ftdi.IsOpen)
            throw new InvalidOperationException("FTDI device is not open.");

        var effectiveTimeout = timeout ?? EffectiveCommandTimeout;

        await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_running)
            {
                var responseTcs = new TaskCompletionSource<ProtocolFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_pendingResponseLock)
                {
                    _pendingResponseTcs = responseTcs;
                }

                try
                {
                    await SendRawAsync(frame, cancellationToken).ConfigureAwait(false);

                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutCts.CancelAfter(effectiveTimeout);

                    using var reg = timeoutCts.Token.Register(() =>
                    {
                        if (cancellationToken.IsCancellationRequested)
                            responseTcs.TrySetCanceled(cancellationToken);
                        else
                            responseTcs.TrySetException(new TimeoutException(
                                $"Timed out after {effectiveTimeout.TotalMilliseconds:F0}ms waiting for {_protocol.Name} response from device '{SerialNumber}'."));
                    });

                    return await responseTcs.Task.ConfigureAwait(false);
                }
                finally
                {
                    lock (_pendingResponseLock)
                    {
                        if (ReferenceEquals(_pendingResponseTcs, responseTcs))
                            _pendingResponseTcs = null;
                    }
                }
            }

            return await Task.Run(() => DirectFrameSync(frame, effectiveTimeout, null, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _commandLock.Release();
        }
    }

    public Task<Esp3Packet> SendCommonCommandAsync(
        EnOceanCommonCommand command,
        byte[]? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var packet = Esp3Codec.CreateCommonCommandPacket(command, parameters);
        return SendCommandAndWaitResponseAsync(packet, timeout, cancellationToken);
    }

    public Task<Esp3Packet> SendRadioErp1Async(
        byte rorg,
        byte[] payload,
        byte[] senderId,
        byte status = 0x00,
        byte[]? optionalData = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(senderId);

        var packet = Esp3Codec.CreateRadioErp1Packet(rorg, payload, senderId, status, optionalData);
        return SendCommandAndWaitResponseAsync(packet, timeout, cancellationToken);
    }

    public Task<Esp3Packet> SendRadioErp2Async(
        byte[] erp2Payload,
        byte[]? optionalData = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(erp2Payload);

        var packet = Esp3Codec.CreateRadioErp2Packet(erp2Payload, optionalData);
        return SendCommandAndWaitResponseAsync(packet, timeout, cancellationToken);
    }

    private ProtocolFrame? TryDirectFrameSync(byte[] frame, TimeSpan timeout, PacketMatchCondition? expectedCondition)
    {
        try
        {
            return DirectFrameSync(frame, timeout, expectedCondition, CancellationToken.None);
        }
        catch
        {
            return null;
        }
    }

    private ProtocolFrame DirectFrameSync(
        byte[] frame,
        TimeSpan timeout,
        PacketMatchCondition? expectedCondition,
        CancellationToken cancellationToken)
    {
        ProtocolFrame? matchedResponse = null;

        void OnFrame(object? _, ProtocolFrame candidate)
        {
            if (!candidate.IsResponse || matchedResponse is not null)
                return;

            if (expectedCondition is not null && !_decoder.MatchesCondition(expectedCondition, candidate))
                return;

            matchedResponse = candidate;
        }

        lock (_parserLock)
        {
            _parser.FrameReceived += OnFrame;
            try
            {
                if (!WriteAllBytes(frame, out var writeError))
                    throw writeError ?? new IOException($"Failed to write {_protocol.Name} command to FTDI device.");

                OnDataSent?.Invoke(frame);

                var deadline = DateTime.UtcNow + timeout;
                var buffer = new byte[1024];

                while (matchedResponse is null)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    uint available = 0;
                    var status = _ftdi.GetRxBytesAvailable(ref available);
                    if (status != FTDI.FT_STATUS.FT_OK)
                        throw new IOException($"FTDI GetRxBytesAvailable failed with status {status}.");

                    if (available > 0)
                    {
                        uint toRead = Math.Min(available, (uint)buffer.Length);
                        uint bytesRead = 0;
                        status = _ftdi.Read(buffer, toRead, ref bytesRead);
                        if (status != FTDI.FT_STATUS.FT_OK)
                            throw new IOException($"FTDI Read failed with status {status}.");

                        if (bytesRead > 0)
                        {
                            var chunk = new byte[bytesRead];
                            Buffer.BlockCopy(buffer, 0, chunk, 0, (int)bytesRead);
                            OnDataReceived?.Invoke(chunk);
                            _parser.Feed(chunk);
                            if (matchedResponse is not null)
                                return matchedResponse;
                        }
                    }

                    if (DateTime.UtcNow >= deadline)
                        throw new TimeoutException(
                            $"Timed out after {timeout.TotalMilliseconds:F0}ms waiting for {_protocol.Name} response from device '{SerialNumber}'.");

                    Thread.Sleep(EffectivePollIntervalMs);
                }

                return matchedResponse;
            }
            finally
            {
                _parser.FrameReceived -= OnFrame;
            }
        }
    }

    private bool WriteAllBytes(byte[] frame, out Exception? error)
    {
        error = null;
        int offset = 0;

        while (offset < frame.Length)
        {
            int remaining = frame.Length - offset;
            byte[] slice = offset == 0 ? frame : frame.AsSpan(offset, remaining).ToArray();
            uint written = 0;
            var status = _ftdi.Write(slice, remaining, ref written);
            if (status != FTDI.FT_STATUS.FT_OK)
            {
                error = new IOException($"FTDI Write failed with status {status}.");
                return false;
            }

            if (written == 0)
            {
                error = new IOException("FTDI Write returned 0 bytes written.");
                return false;
            }

            offset += (int)written;
        }

        return true;
    }

    private void ReadLoop()
    {
        byte[] buffer = new byte[1024];
        int pollMs = EffectivePollIntervalMs;

        while (_running)
        {
            try
            {
                uint available = 0;
                var status = _ftdi.GetRxBytesAvailable(ref available);
                if (status != FTDI.FT_STATUS.FT_OK)
                {
                    HandleFatalIoError(new IOException($"FTDI GetRxBytesAvailable failed with status {status}."));
                    return;
                }

                if (available > 0)
                {
                    uint toRead = Math.Min(available, (uint)buffer.Length);
                    uint bytesRead = 0;
                    status = _ftdi.Read(buffer, toRead, ref bytesRead);
                    if (status != FTDI.FT_STATUS.FT_OK)
                    {
                        HandleFatalIoError(new IOException($"FTDI Read failed with status {status}."));
                        return;
                    }

                    if (bytesRead > 0)
                    {
                        var data = new byte[bytesRead];
                        Buffer.BlockCopy(buffer, 0, data, 0, (int)bytesRead);
                        OnDataReceived?.Invoke(data);
                        lock (_parserLock)
                        {
                            _parser.Feed(data);
                        }
                        continue;
                    }
                }

                Thread.Sleep(pollMs);
            }
            catch (Exception ex) when (_running)
            {
                HandleFatalIoError(ex);
                return;
            }
        }
    }

    private void WriteLoop()
    {
        var token = _cts?.Token ?? CancellationToken.None;

        while (_running)
        {
            try
            {
                _txSignal.Wait(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            while (_running && _txQueue.TryDequeue(out var request))
            {
                if (WriteAllBytes(request.Frame, out var error))
                {
                    OnDataSent?.Invoke(request.Frame);
                    request.Completion?.TrySetResult(true);
                }
                else
                {
                    var ioEx = error ?? new IOException("FTDI write failed.");
                    request.Completion?.TrySetException(ioEx);
                    HandleFatalIoError(ioEx);
                    return;
                }
            }
        }
    }

    private void HandleFatalIoError(Exception ex)
    {
        bool shouldNotify = false;
        lock (_lifecycleLock)
        {
            if (_running)
            {
                _running = false;
                shouldNotify = true;
                try { _cts?.Cancel(); } catch { }
            }
        }

        if (DeviceInfo is not null)
            DeviceInfo.IsConnected = false;

        CancelPendingWaiters(ex);

        if (shouldNotify)
        {
            OnError?.Invoke(ex);
            var handler = OnDisconnected;
            if (handler is not null)
                _ = Task.Run(() => { try { handler.Invoke(); } catch { } });
        }
    }

    private void CancelPendingWaiters(Exception reason)
    {
        TaskCompletionSource<ProtocolFrame>? responseWaiter;
        lock (_pendingResponseLock)
        {
            responseWaiter = _pendingResponseTcs;
            _pendingResponseTcs = null;
        }
        responseWaiter?.TrySetException(reason);

        while (_txQueue.TryDequeue(out var pendingTx))
        {
            pendingTx.Completion?.TrySetException(reason);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();

        if (DeviceInfo is not null)
            DeviceInfo.IsConnected = false;

        _parser.FrameReceived -= HandleParsedFrame;
        _ftdi.Dispose();
        _txSignal.Dispose();
        _commandLock.Dispose();
    }
}
