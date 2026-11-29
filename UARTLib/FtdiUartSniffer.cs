// ============================================================================
// File: FtdiUartSniffer.cs
// Role: Core full-duplex FTDI USB-to-UART serial sniffer and command engine.
//       Opens FTDI devices via D2XX, configures baud/parity/flow-control from
//       the active ProtocolDefinition, probes & classifies connected hardware,
//       runs dedicated background RX/TX threads, frames/parses incoming bytes,
//       and handles synchronous/async request-response commands.
// ============================================================================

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
/// Uses <c>init</c> accessors so options can be set at creation time without mutating later.
/// </summary>
public sealed class FtdiSnifferOptions
{
    // Nullable backing fields ("uint?", "byte?", etc.): null means "caller did not override; use protocol default".
    private uint? _baudRate;
    private byte? _latencyMs;
    private uint? _readTimeoutMs;
    private uint? _writeTimeoutMs;
    private TimeSpan? _probeTimeout;
    private TimeSpan? _defaultCommandTimeout;
    private int? _probeRetries;
    private int? _pollIntervalMs;

    /// <summary>Serial baud rate override (bits per second); defaults to EnOcean 57600 when read directly.</summary>
    public uint BaudRate
    {
        // "??" returns _baudRate if it has a value, or the fallback default if _baudRate is null.
        get => _baudRate ?? EnOceanConstants.DefaultBaudRate;
        init => _baudRate = value;
    }

    /// <summary>FTDI USB latency timer in milliseconds (1..255).</summary>
    public byte LatencyMs
    {
        get => _latencyMs ?? EnOceanConstants.DefaultLatencyMs;
        init => _latencyMs = value;
    }

    /// <summary>FTDI driver read timeout in milliseconds.</summary>
    public uint ReadTimeoutMs
    {
        get => _readTimeoutMs ?? EnOceanConstants.DefaultReadTimeoutMs;
        init => _readTimeoutMs = value;
    }

    /// <summary>FTDI driver write timeout in milliseconds.</summary>
    public uint WriteTimeoutMs
    {
        get => _writeTimeoutMs ?? EnOceanConstants.DefaultWriteTimeoutMs;
        init => _writeTimeoutMs = value;
    }

    /// <summary>Maximum wait per attempt when probing a device during open.</summary>
    public TimeSpan ProbeTimeout
    {
        get => _probeTimeout ?? TimeSpan.FromMilliseconds(600);
        init => _probeTimeout = value;
    }

    /// <summary>Default timeout when awaiting a command response.</summary>
    public TimeSpan DefaultCommandTimeout
    {
        get => _defaultCommandTimeout ?? TimeSpan.FromMilliseconds(1000);
        init => _defaultCommandTimeout = value;
    }

    /// <summary>Number of attempts per probe step before giving up.</summary>
    public int ProbeRetries
    {
        get => _probeRetries ?? 2;
        init => _probeRetries = value;
    }

    /// <summary>Sleep interval in milliseconds between background RX polls when no bytes are waiting.</summary>
    public int PollIntervalMs
    {
        get => _pollIntervalMs ?? 1;
        init => _pollIntervalMs = value;
    }

    // Internal properties expose the raw nullable overrides so FtdiUartSniffer can distinguish
    // "explicitly set by caller" from "use active ProtocolDefinition's value".
    internal uint? ExplicitBaudRate => _baudRate;
    internal byte? ExplicitLatencyMs => _latencyMs;
    internal uint? ExplicitReadTimeoutMs => _readTimeoutMs;
    internal uint? ExplicitWriteTimeoutMs => _writeTimeoutMs;
    internal TimeSpan? ExplicitProbeTimeout => _probeTimeout;
    internal TimeSpan? ExplicitDefaultCommandTimeout => _defaultCommandTimeout;
    internal int? ExplicitProbeRetries => _probeRetries;
    internal int? ExplicitPollIntervalMs => _pollIntervalMs;
}

/// <summary>
/// Full-duplex FTDI UART sniffer and protocol transceiver implementing <see cref="IDisposable"/>
/// so unmanaged FTDI driver handles, threads, and semaphores are deterministically released.
/// </summary>
public class FtdiUartSniffer : IDisposable
{
    // Private immutable record pairing an outgoing frame with an optional TaskCompletionSource
    // so async callers can await the exact moment the write thread finishes sending those bytes.
    private sealed record TxRequest(byte[] Frame, TaskCompletionSource<bool>? Completion);

    // Core dependencies: hardware adapter, options, protocol model, codec, decoder, and streaming parser.
    private readonly IFtdiDevice _ftdi;
    private readonly FtdiSnifferOptions _options;
    private readonly ProtocolDefinition _protocol;
    private readonly ProtocolFrameCodec _codec;
    private readonly ProtocolPacketDecoder _decoder;
    private readonly ProtocolStreamParser _parser;

    // Thread-safe TX queue and synchronization primitives:
    // - ConcurrentQueue allows multiple threads to enqueue outgoing frames without locking.
    // - SemaphoreSlim _txSignal starts at 0 and wakes the write thread each time a frame is queued.
    // - SemaphoreSlim _commandLock(1, 1) acts as an async mutex so only one request/response command runs at a time.
    // - "lock (_xyzLock)" objects serialize short synchronous critical sections across threads.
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
    // "volatile" ensures every thread reads the latest _running value directly from main memory, not a CPU register cache.
    private volatile bool _running;
    private bool _disposed;

    /// <summary>Gets the active <see cref="ProtocolDefinition"/> driving UART framing and decoding.</summary>
    public ProtocolDefinition ActiveProtocol => _protocol;
    /// <summary>Gets the FTDI serial number of the opened device (empty until opened).</summary>
    public string SerialNumber { get; private set; } = string.Empty;
    /// <summary>Gets the identified device metadata populated after probing succeeds.</summary>
    public EnOceanDongleDevice? DeviceInfo { get; private set; }
    /// <summary>Gets whether the underlying FTDI device handle is currently open.</summary>
    public bool IsOpen => _ftdi.IsOpen;
    /// <summary>Gets whether the background RX and TX worker threads are currently active.</summary>
    public bool IsRunning => _running;

    /// <summary>Raised whenever raw bytes are read from the FTDI USB receive buffer.</summary>
    public event Action<byte[]>? OnDataReceived;
    /// <summary>Raised whenever raw bytes are written to the FTDI USB transmit buffer.</summary>
    public event Action<byte[]>? OnDataSent;
    /// <summary>Raised for ESP3 / SyncLengthCrc frames with an <see cref="Esp3Packet"/> view.</summary>
    public event Action<Esp3Packet>? OnTelegramReceived;
    /// <summary>Raised for every parsed frame decoded via <see cref="ProtocolPacketDecoder"/>.</summary>
    public event Action<DecodedProtocolPacket>? OnProtocolPacketReceived;
    /// <summary>Raised when a fatal I/O error stops the background read/write loops.</summary>
    public event Action<Exception>? OnError;
    /// <summary>Raised asynchronously when the device disconnects or encounters a fatal I/O failure.</summary>
    public event Action? OnDisconnected;

    /// <summary>
    /// Parameterless constructor creating a real <see cref="FtdiDeviceAdapter"/>, default options,
    /// and the default built-in EnOcean ESP3 protocol definition.
    /// Chains to the primary constructor via <c>: this(...)</c>.
    /// </summary>
    public FtdiUartSniffer() : this(new FtdiDeviceAdapter(), new FtdiSnifferOptions(), null) { }

    /// <summary>
    /// Initializes a sniffer with a custom <see cref="IFtdiDevice"/> (useful for unit testing/mocking),
    /// optional <see cref="FtdiSnifferOptions"/>, and optional <see cref="ProtocolDefinition"/>.
    /// </summary>
    /// <param name="ftdiDevice">FTDI hardware abstraction.</param>
    /// <param name="options">Optional overrides; null uses protocol defaults.</param>
    /// <param name="protocol">Optional protocol definition; null loads <see cref="ProtocolDefinitionLoader.Default"/>.</param>
    public FtdiUartSniffer(IFtdiDevice ftdiDevice, FtdiSnifferOptions? options = null, ProtocolDefinition? protocol = null)
    {
        _ftdi = ftdiDevice ?? throw new ArgumentNullException(nameof(ftdiDevice));
        _options = options ?? new FtdiSnifferOptions();
        _protocol = protocol ?? ProtocolDefinitionLoader.Default;
        _codec = new ProtocolFrameCodec(_protocol);
        _decoder = new ProtocolPacketDecoder(_protocol);
        _parser = new ProtocolStreamParser(_protocol.Communication.Framing, _protocol.Id);
        // Subscribe to parsed frames emitted by the streaming state machine.
        _parser.FrameReceived += HandleParsedFrame;
    }

    // Effective runtime parameters: explicit option override wins, otherwise fall back to the loaded protocol JSON.
    private uint EffectiveBaudRate => _options.ExplicitBaudRate ?? _protocol.Communication.Uart.BaudRate;
    private byte EffectiveLatencyMs => _options.ExplicitLatencyMs ?? _protocol.Communication.Uart.LatencyMs;
    private uint EffectiveReadTimeoutMs => _options.ExplicitReadTimeoutMs ?? _protocol.Communication.Uart.ReadTimeoutMs;
    private uint EffectiveWriteTimeoutMs => _options.ExplicitWriteTimeoutMs ?? _protocol.Communication.Uart.WriteTimeoutMs;
    private TimeSpan EffectiveProbeTimeout => _options.ExplicitProbeTimeout ?? TimeSpan.FromMilliseconds(_protocol.Communication.Uart.ProbeTimeoutMs);
    private TimeSpan EffectiveCommandTimeout => _options.ExplicitDefaultCommandTimeout ?? TimeSpan.FromMilliseconds(_protocol.Communication.Uart.DefaultCommandTimeoutMs);
    private int EffectiveProbeRetries => Math.Max(1, _options.ExplicitProbeRetries ?? _protocol.Communication.Uart.ProbeRetries);
    private int EffectivePollIntervalMs => Math.Max(1, _options.ExplicitPollIntervalMs ?? _protocol.Communication.Uart.PollIntervalMs);

    /// <summary>
    /// Callback invoked whenever <see cref="ProtocolStreamParser"/> completes a valid frame.
    /// Completes any awaiting command response and dispatches decoded packet/telegram events to subscribers.
    /// </summary>
    /// <param name="sender">The parser instance (unused).</param>
    /// <param name="frame">The newly parsed wire frame.</param>
    private void HandleParsedFrame(object? sender, ProtocolFrame frame)
    {
        // If this frame is a response and an async command is waiting, wake up the waiter first.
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

        // Only decode into a full DecodedProtocolPacket if at least one listener is subscribed ("is not null").
        if (OnProtocolPacketReceived is not null)
        {
            var decoded = _decoder.Decode(frame, "RX");
            OnProtocolPacketReceived.Invoke(decoded);
        }

        // Also raise the legacy Esp3Packet event when running an ESP3 or SyncLengthCrc protocol.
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
    /// <param name="serial">USB serial number of the FTDI adapter.</param>
    /// <returns>Populated <see cref="EnOceanDongleDevice"/> on success, or <c>null</c> on failure.</returns>
    public EnOceanDongleDevice? OpenBySerialNumber(string serial)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(serial))
            return null;

        // Ask the FTDI D2XX driver to open the USB handle matching this serial number.
        var status = _ftdi.OpenBySerialNumber(serial);
        if (status != FTDI.FT_STATUS.FT_OK)
            return null;

        SerialNumber = serial;

        // Apply baud rate, data/stop bits, parity, flow control, and timeouts; close handle if configuration fails.
        if (!ConfigureUartFromProtocol())
        {
            _ftdi.Close();
            return null;
        }

        // Run protocol identification probes; if the device isn't supported, close the handle and return null.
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

    /// <summary>
    /// Opens an FTDI device by zero-based driver index and configures UART parameters without running probes.
    /// </summary>
    /// <param name="index">Zero-based FTDI device index (defaults to 0).</param>
    /// <returns><c>true</c> if opened and UART configured; otherwise <c>false</c>.</returns>
    public bool OpenByIndex(uint index = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var status = _ftdi.OpenByIndex(index);
        if (status != FTDI.FT_STATUS.FT_OK)
            return false;

        // Query and store the device's serial number if available.
        if (_ftdi.GetSerialNumber(out string serial) == FTDI.FT_STATUS.FT_OK && !string.IsNullOrEmpty(serial))
            SerialNumber = serial;

        if (!ConfigureUartFromProtocol())
        {
            _ftdi.Close();
            return false;
        }

        return true;
    }

    /// <summary>
    /// Opens an FTDI device by index, configures UART, and verifies it via <see cref="ProbeDongleInfo"/>.
    /// </summary>
    /// <param name="index">Zero-based FTDI device index (defaults to 0).</param>
    /// <returns>Identified device info if supported; otherwise <c>null</c>.</returns>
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

    /// <summary>
    /// Resets the FTDI chip and applies baud rate, framing bits, flow control, latency timer,
    /// read/write timeouts, and purges stale RX/TX buffers.
    /// </summary>
    /// <returns><c>true</c> if all mandatory FTDI configuration calls returned <c>FT_OK</c>.</returns>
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
        // Clear any leftover bytes sitting in the USB RX or TX hardware FIFOs.
        _ftdi.Purge(FTDI.FT_PURGE.FT_PURGE_RX | FTDI.FT_PURGE.FT_PURGE_TX);

        return true;
    }

    /// <summary>
    /// Executes the active <see cref="ProtocolDefinition.Identification"/> probes, extracts fields,
    /// and classifies the connected device family.
    /// </summary>
    /// <returns>An <see cref="EnOceanDongleDevice"/> populated with extracted metadata and support status.</returns>
    public EnOceanDongleDevice ProbeDongleInfo()
    {
        var device = new EnOceanDongleDevice(SerialNumber)
        {
            ProtocolId = _protocol.Id,
            ProtocolName = _protocol.Name
        };

        // Read USB descriptor string and FTDI chip model from the driver.
        if (_ftdi.GetDescription(out string ftdiDesc) == FTDI.FT_STATUS.FT_OK && !string.IsNullOrWhiteSpace(ftdiDesc))
            device.FtdiDescription = ftdiDesc.Trim();

        FTDI.FT_DEVICE ftdiType = FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN;
        if (_ftdi.GetDeviceType(ref ftdiType) == FTDI.FT_STATUS.FT_OK && ftdiType != FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN)
            device.FtdiDeviceType = ftdiType.ToString();

        var ident = _protocol.Identification;
        var extracted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Execute each probe step defined in the JSON Identification section.
        foreach (var probe in ident.Probes)
        {
            byte[] probeFrame = BuildProbeFrame(probe);
            if (probeFrame.Length == 0)
            {
                // If an unusable probe is marked Required, mark the device unsupported and stop immediately.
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
            // Retry the probe up to 'attempts' times, purging RX before retries to clear stale bytes.
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                if (attempt > 0)
                    _ftdi.Purge(FTDI.FT_PURGE.FT_PURGE_RX);

                // In AnyPacket mode (like AT protocols), filter incoming frames against ExpectedResponse
                // so unsolicited noise doesn't prematurely satisfy the probe.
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

            // Handle probe timeout/mismatch: abort if required, or skip if optional.
            if (matchedResponse is null)
            {
                if (ident.RequireProbeSuccess && probe.Required)
                {
                    device.Supported = false;
                    return device;
                }
                continue;
            }

            // Copy all extracted fields (e.g. AppVersion, Frequency, EurID) into our metadata map.
            foreach (var kv in _decoder.ExtractProbeFields(probe, matchedResponse))
                extracted[kv.Key] = kv.Value;
        }

        // Fill in any missing keys using JSON Identification.Defaults.
        foreach (var defKv in ident.Defaults)
        {
            if (!extracted.TryGetValue(defKv.Key, out var existing) || string.IsNullOrWhiteSpace(existing))
                extracted[defKv.Key] = defKv.Value;
        }

        // Populate device properties, classify its family, and format its human-readable AppName.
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

    /// <summary>
    /// Encodes the wire bytes for a <see cref="ProbeStepDefinition"/> using whichever source it specifies
    /// (raw hex, text command, explicit packetType+dataHex, or referenced <c>CommandId</c>).
    /// </summary>
    /// <param name="probe">Probe step configuration.</param>
    /// <returns>Wire-ready byte array, or empty array if the probe definition cannot be built.</returns>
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

    /// <summary>
    /// Copies extracted key-value pairs into <see cref="EnOceanDongleDevice.Metadata"/> and maps
    /// well-known keys onto strongly-typed properties on <paramref name="device"/>.
    /// </summary>
    /// <param name="device">Target device info object.</param>
    /// <param name="extracted">Dictionary of probe-extracted values.</param>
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

    /// <summary>
    /// Evaluates <see cref="DeviceIdentificationDefinition.DeviceFamilies"/> in order and assigns
    /// the first matching family and supported protocols to <paramref name="device"/>.
    /// </summary>
    /// <param name="device">Device info being classified.</param>
    /// <param name="ident">Protocol identification rules.</param>
    private static void ClassifyDeviceFamily(EnOceanDongleDevice device, DeviceIdentificationDefinition ident)
    {
        string combined = $"{device.AppDescription} {device.FtdiDescription}".ToUpperInvariant();

        foreach (var rule in ident.DeviceFamilies)
        {
            if (!MatchesFamilyRule(rule, device, combined))
                continue;

            device.DeviceFamilyName = rule.FamilyId;
            // Also map FamilyId to the EnOceanDeviceFamily enum when the names match.
            if (Enum.TryParse<EnOceanDeviceFamily>(rule.FamilyId, ignoreCase: true, out var parsedFamily))
                device.DeviceFamily = parsedFamily;

            if (rule.SupportedProtocols.Count > 0)
                device.SupportedCommunicationProtocols = rule.SupportedProtocols.ToArray();
            return;
        }

        // Default to Unknown when no rule matched.
        device.DeviceFamily = EnOceanDeviceFamily.Unknown;
        device.DeviceFamilyName = nameof(EnOceanDeviceFamily.Unknown);
    }

    /// <summary>
    /// Checks whether every non-empty criterion on <paramref name="rule"/> is satisfied by <paramref name="device"/>.
    /// Returns <c>false</c> if the rule defines no criteria at all (preventing accidental catch-all matches).
    /// </summary>
    /// <param name="rule">Family rule to test.</param>
    /// <param name="device">Device info.</param>
    /// <param name="combinedUpper">Pre-uppercased concatenation of AppDescription and FtdiDescription.</param>
    /// <returns><c>true</c> if at least one criterion is configured and all configured criteria pass.</returns>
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

    /// <summary>
    /// Formats a friendly device name from <paramref name="template"/> (or joins description, frequency, and protocol).
    /// </summary>
    /// <param name="template">Template with <c>{Key}</c> placeholders.</param>
    /// <param name="device">Device info containing fallback properties.</param>
    /// <param name="extracted">Extracted metadata dictionary.</param>
    /// <returns>Cleaned single-spaced display name.</returns>
    private static string BuildAppName(string template, EnOceanDongleDevice device, Dictionary<string, string> extracted)
    {
        // Fallback when no template is specified in JSON: join non-empty parts with spaces.
        if (string.IsNullOrWhiteSpace(template))
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(device.AppDescription)) parts.Add(device.AppDescription);
            if (!string.IsNullOrWhiteSpace(device.Frequency) && !device.Frequency.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                parts.Add(device.Frequency);
            if (!string.IsNullOrWhiteSpace(device.Protocol)) parts.Add(device.Protocol);
            return string.Join(' ', parts);
        }

        // Replace "{Key}" placeholders with extracted values, omitting "Unknown" frequency.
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

        // Collapse multiple consecutive spaces into one and trim leading/trailing whitespace.
        return Regex.Replace(rendered, @"\s{2,}", " ").Trim();
    }

    /// <summary>
    /// Starts full-duplex background RX and TX worker threads.
    /// Once started, <see cref="ReadLoop"/> continuously polls incoming bytes while <see cref="WriteLoop"/>
    /// drains queued outgoing frames asynchronously.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Lock ensures two callers cannot start duplicate worker threads concurrently.
        lock (_lifecycleLock)
        {
            if (_running) return;
            if (!_ftdi.IsOpen)
                throw new InvalidOperationException("FTDI device must be opened before starting communication.");

            _cts = new CancellationTokenSource();
            _running = true;

            // Background threads ("IsBackground = true") will not block application exit if still stopping.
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
    /// Signals cancellation, fails any pending response/TX waiters, and waits up to 2 seconds per thread to join.
    /// </summary>
    public void Stop()
    {
        Thread? readThread;
        Thread? writeThread;
        CancellationTokenSource? cts;

        // Atomically swap thread/CTS references out under _lifecycleLock so cleanup happens outside the lock.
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

        // Cancel the CancellationTokenSource so WriteLoop wakes up immediately from _txSignal.Wait.
        try { cts?.Cancel(); } catch { }

        CancelPendingWaiters(new OperationCanceledException("FTDI communication stopped."));

        // Only Join() threads if Stop() is NOT being called from inside that same thread (avoids self-deadlock).
        int currentThreadId = Environment.CurrentManagedThreadId;
        if (readThread is not null && readThread.ManagedThreadId != currentThreadId)
            readThread.Join(TimeSpan.FromSeconds(2));
        if (writeThread is not null && writeThread.ManagedThreadId != currentThreadId)
            writeThread.Join(TimeSpan.FromSeconds(2));

        cts?.Dispose();
    }

    /// <summary>
    /// Enqueues raw bytes for fire-and-forget transmission on the background write thread.
    /// Drops the oldest queued item if the queue reaches 4096 entries to cap memory usage.
    /// </summary>
    /// <param name="payload">Raw frame bytes to send.</param>
    public void SendCommand(byte[] payload)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length == 0)
            throw new ArgumentException("Payload cannot be empty.", nameof(payload));

        // Copy the caller's array so mutations after calling SendCommand cannot corrupt queued data.
        var copy = new byte[payload.Length];
        Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);

        if (_txQueue.Count >= 4096)
            _txQueue.TryDequeue(out _);

        _txQueue.Enqueue(new TxRequest(copy, null));
        // Increment the semaphore to wake WriteLoop; ignore ObjectDisposedException during shutdown races.
        try { _txSignal.Release(); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Encodes an <see cref="Esp3Packet"/> using the active protocol codec and queues it for transmission.
    /// </summary>
    /// <param name="packet">ESP3 packet to encode and send.</param>
    public void SendPacket(Esp3Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        SendCommand(_codec.EncodeFrame(packet.PacketType, packet.Data, packet.OptionalData));
    }

    /// <summary>
    /// Asynchronously transmits <paramref name="payload"/> over the FTDI port and completes when the bytes
    /// have been written to the driver.
    /// Uses <c>async</c>/<c>await</c> so the caller's thread (e.g., UI thread) stays responsive.
    /// </summary>
    /// <param name="payload">Raw wire bytes to write.</param>
    /// <param name="cancellationToken">Optional token to cancel waiting in the TX queue.</param>
    /// <returns><c>true</c> when all bytes have been written.</returns>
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

        // If background threads are running, enqueue the request with a TaskCompletionSource and await WriteLoop.
        if (_running)
        {
            // RunContinuationsAsynchronously prevents WriteLoop from accidentally running caller continuations on the TX thread.
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            // "using var" unregisters the cancellation callback automatically when leaving this scope.
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));

            _txQueue.Enqueue(new TxRequest(copy, tcs));
            _txSignal.Release();

            // ConfigureAwait(false) avoids forcing resumption onto a UI synchronization context inside library code.
            return await tcs.Task.ConfigureAwait(false);
        }

        // If Start() hasn't been called yet, write synchronously right here on the caller's thread.
        cancellationToken.ThrowIfCancellationRequested();
        bool ok = WriteAllBytes(copy, out var error);
        if (!ok)
            throw error ?? new IOException("Failed to write to FTDI device.");

        OnDataSent?.Invoke(copy);
        return true;
    }

    /// <summary>
    /// Encodes an <see cref="Esp3Packet"/> and sends it asynchronously via <see cref="SendRawAsync"/>.
    /// </summary>
    /// <param name="packet">Packet to send.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns><c>true</c> once written.</returns>
    public Task<bool> SendPacketAsync(Esp3Packet packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return SendRawAsync(_codec.EncodeFrame(packet.PacketType, packet.Data, packet.OptionalData), cancellationToken);
    }

    /// <summary>
    /// Executes a command defined in the active <see cref="ProtocolDefinition"/> by ID or name.
    /// Looks up the command in JSON, encodes it with optional overrides, sends it, and optionally decodes the reply.
    /// </summary>
    /// <param name="commandId">Command ID or display name defined in <see cref="ProtocolDefinition.Commands"/>.</param>
    /// <param name="parameters">Optional parameter bytes overriding JSON defaults.</param>
    /// <param name="optionalData">Optional secondary bytes overriding JSON defaults.</param>
    /// <param name="awaitResponse">Optional override for whether to wait for a reply frame.</param>
    /// <param name="timeout">Optional response timeout override.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Decoded response packet if <c>awaitResponse</c> is true; otherwise <c>null</c>.</returns>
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

        // Tuple deconstruction "var (_, wireBytes)" discards the ProtocolFrame and keeps only the encoded WireBytes.
        var (_, wireBytes) = _codec.BuildCommand(cmd, parameters, optionalData);
        bool wait = awaitResponse ?? cmd.AwaitResponse;
        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromMilliseconds(cmd.TimeoutMs > 0 ? cmd.TimeoutMs : EffectiveCommandTimeout.TotalMilliseconds);

        return await SendRawFrameAsync(wireBytes, wait, effectiveTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Encodes a custom <paramref name="packetType"/>, <paramref name="data"/>, and <paramref name="optionalData"/>
    /// according to the active protocol and transmits it, optionally awaiting and decoding a reply.
    /// </summary>
    /// <param name="packetType">Packet type byte.</param>
    /// <param name="data">Primary payload bytes.</param>
    /// <param name="optionalData">Optional secondary payload bytes.</param>
    /// <param name="awaitResponse">Whether to wait for a response frame.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Decoded response packet, or <c>null</c> if <paramref name="awaitResponse"/> is <c>false</c>.</returns>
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

    /// <summary>
    /// Sends pre-encoded <paramref name="rawFrame"/> bytes and optionally awaits + decodes the response frame.
    /// </summary>
    /// <param name="rawFrame">Pre-encoded wire bytes.</param>
    /// <param name="awaitResponse">True to wait for a response frame; false for send-only.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Decoded response packet, or <c>null</c> when not awaiting a response.</returns>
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

    /// <summary>
    /// Sends an <see cref="Esp3Packet"/> command and awaits its <see cref="Esp3Packet"/> response.
    /// </summary>
    /// <param name="commandPacket">Outgoing ESP3 command packet.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The received response converted to <see cref="Esp3Packet"/>.</returns>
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

    /// <summary>
    /// Serializes request-response transactions using <see cref="_commandLock"/> so only one command awaits a reply
    /// at a time, sends <paramref name="frame"/>, and waits up to <paramref name="timeout"/> for the matching response frame.
    /// </summary>
    /// <param name="frame">Wire bytes to send.</param>
    /// <param name="timeout">Optional timeout; defaults to <see cref="EffectiveCommandTimeout"/>.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The received response <see cref="ProtocolFrame"/>.</returns>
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

        // Async mutex: wait until any previous in-flight command finishes so responses never cross-wire.
        await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_running)
            {
                // Register _pendingResponseTcs BEFORE sending so a super-fast hardware reply cannot race past us.
                var responseTcs = new TaskCompletionSource<ProtocolFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (_pendingResponseLock)
                {
                    _pendingResponseTcs = responseTcs;
                }

                try
                {
                    await SendRawAsync(frame, cancellationToken).ConfigureAwait(false);

                    // Link caller cancellation with a deadline timer so either one wakes/fails responseTcs.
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
                    // Clear _pendingResponseTcs if it still points to our TCS (ReferenceEquals avoids clearing a newer one).
                    lock (_pendingResponseLock)
                    {
                        if (ReferenceEquals(_pendingResponseTcs, responseTcs))
                            _pendingResponseTcs = null;
                    }
                }
            }

            // When background threads are not running, offload synchronous write+poll onto the thread pool.
            return await Task.Run(() => DirectFrameSync(frame, effectiveTimeout, null, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _commandLock.Release();
        }
    }

    /// <summary>
    /// Convenience wrapper to send an EnOcean ESP3 Common Command (packet type 0x05) and await its response.
    /// </summary>
    /// <param name="command">EnOcean common command opcode.</param>
    /// <param name="parameters">Optional command parameter bytes.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The response <see cref="Esp3Packet"/>.</returns>
    public Task<Esp3Packet> SendCommonCommandAsync(
        EnOceanCommonCommand command,
        byte[]? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var packet = Esp3Codec.CreateCommonCommandPacket(command, parameters);
        return SendCommandAndWaitResponseAsync(packet, timeout, cancellationToken);
    }

    /// <summary>
    /// Convenience wrapper to transmit an EnOcean ERP1 radio telegram and await the dongle's response.
    /// </summary>
    /// <param name="rorg">Radio organization byte (e.g. 0xF6, 0xD5, 0xA5).</param>
    /// <param name="payload">Telegram payload bytes.</param>
    /// <param name="senderId">4-byte sender ID.</param>
    /// <param name="status">Status byte (default 0x00).</param>
    /// <param name="optionalData">Optional sub-telegram metadata.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The response <see cref="Esp3Packet"/>.</returns>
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

    /// <summary>
    /// Convenience wrapper to transmit an EnOcean ERP2 radio telegram and await the dongle's response.
    /// </summary>
    /// <param name="erp2Payload">Raw ERP2 radio payload.</param>
    /// <param name="optionalData">Optional metadata bytes.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The response <see cref="Esp3Packet"/>.</returns>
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

    /// <summary>
    /// Non-throwing wrapper around <see cref="DirectFrameSync"/> used during startup probing;
    /// returns <c>null</c> if the probe times out or encounters an error.
    /// </summary>
    /// <param name="frame">Probe frame bytes.</param>
    /// <param name="timeout">Maximum wait time.</param>
    /// <param name="expectedCondition">Optional response filter condition.</param>
    /// <returns>Matched <see cref="ProtocolFrame"/>, or <c>null</c> on timeout/error.</returns>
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

    /// <summary>
    /// Synchronously writes <paramref name="frame"/> and polls the FTDI RX buffer in a tight loop until
    /// a matching response frame arrives, the deadline expires, or cancellation is requested.
    /// Used during startup probing and whenever background threads are stopped.
    /// </summary>
    /// <param name="frame">Wire bytes to transmit.</param>
    /// <param name="timeout">Maximum wait duration.</param>
    /// <param name="expectedCondition">Optional filter condition that candidate response frames must satisfy.</param>
    /// <param name="cancellationToken">Cancellation token checked on every poll iteration.</param>
    /// <returns>The first matching response <see cref="ProtocolFrame"/>.</returns>
    private ProtocolFrame DirectFrameSync(
        byte[] frame,
        TimeSpan timeout,
        PacketMatchCondition? expectedCondition,
        CancellationToken cancellationToken)
    {
        ProtocolFrame? matchedResponse = null;

        // Local handler attached temporarily to _parser.FrameReceived to capture the first matching reply.
        void OnFrame(object? _, ProtocolFrame candidate)
        {
            if (!candidate.IsResponse || matchedResponse is not null)
                return;

            if (expectedCondition is not null && !_decoder.MatchesCondition(expectedCondition, candidate))
                return;

            matchedResponse = candidate;
        }

        // Serialize parser access so concurrent direct calls cannot interleave bytes in _parser.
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

                // Poll FTDI RX queue until OnFrame sets matchedResponse or the deadline expires.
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

                    // Brief sleep prevents burning 100% CPU while waiting for UART bytes to arrive.
                    Thread.Sleep(EffectivePollIntervalMs);
                }

                return matchedResponse;
            }
            finally
            {
                // Always detach the temporary handler even if an exception or timeout occurred.
                _parser.FrameReceived -= OnFrame;
            }
        }
    }

    /// <summary>
    /// Writes every byte of <paramref name="frame"/> to the FTDI driver, looping if the driver
    /// performs partial writes.
    /// </summary>
    /// <param name="frame">Bytes to write.</param>
    /// <param name="error">Populated with an <see cref="IOException"/> if a write fails or writes 0 bytes.</param>
    /// <returns><c>true</c> if the entire buffer was written; otherwise <c>false</c>.</returns>
    private bool WriteAllBytes(byte[] frame, out Exception? error)
    {
        error = null;
        int offset = 0;

        while (offset < frame.Length)
        {
            int remaining = frame.Length - offset;
            // On first iteration avoid allocating; on partial follow-ups slice the remaining tail.
            byte[] slice = offset == 0 ? frame : frame.AsSpan(offset, remaining).ToArray();
            uint written = 0;
            var status = _ftdi.Write(slice, remaining, ref written);
            if (status != FTDI.FT_STATUS.FT_OK)
            {
                error = new IOException($"FTDI Write failed with status {status}.");
                return false;
            }

            // Writing 0 bytes without error indicates a stalled/disconnected USB pipe.
            if (written == 0)
            {
                error = new IOException("FTDI Write returned 0 bytes written.");
                return false;
            }

            offset += (int)written;
        }

        return true;
    }

    /// <summary>
    /// Background RX thread entry point: polls the FTDI receive buffer, emits <see cref="OnDataReceived"/>,
    /// and feeds bytes into <see cref="_parser"/> until stopped or a fatal I/O error occurs.
    /// </summary>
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
                        // Immediately loop again without sleeping whenever data was read, keeping throughput high.
                        continue;
                    }
                }

                Thread.Sleep(pollMs);
            }
            // Exception filter "when (_running)" only treats errors as fatal if Stop() hasn't already shut us down.
            catch (Exception ex) when (_running)
            {
                HandleFatalIoError(ex);
                return;
            }
        }
    }

    /// <summary>
    /// Background TX thread entry point: sleeps on <see cref="_txSignal"/> until queued frames arrive,
    /// writes them via <see cref="WriteAllBytes"/>, and notifies <see cref="OnDataSent"/> and awaiting tasks.
    /// </summary>
    private void WriteLoop()
    {
        var token = _cts?.Token ?? CancellationToken.None;

        while (_running)
        {
            // Block without burning CPU until SendCommand/SendRawAsync releases _txSignal or Stop() cancels token.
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

            // Drain all queued TX requests in FIFO order.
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

    /// <summary>
    /// Transitions the sniffer to stopped state upon an unexpected I/O failure (e.g., USB unplug),
    /// cancels all pending waiters, and notifies <see cref="OnError"/> and <see cref="OnDisconnected"/> once.
    /// </summary>
    /// <param name="ex">The I/O exception that caused the failure.</param>
    private void HandleFatalIoError(Exception ex)
    {
        bool shouldNotify = false;
        // Only the first failing thread flips _running from true to false and earns the right to notify listeners.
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
            // Dispatch OnDisconnected asynchronously so listeners (which may call Dispose/Stop) don't deadlock the worker thread.
            if (handler is not null)
                _ = Task.Run(() => { try { handler.Invoke(); } catch { } });
        }
    }

    /// <summary>
    /// Fails any awaiting command response and any queued TX completions with <paramref name="reason"/>.
    /// </summary>
    /// <param name="reason">Exception propagated to awaiting callers.</param>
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

    /// <summary>
    /// Stops background threads, unsubscribes from parser events, and disposes the FTDI handle and synchronization primitives.
    /// </summary>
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
