// ============================================================================
// File: FtdiUartManager.cs
// Role in UART / EnOcean Hardware Layer:
//   Acts as the high-level fleet manager for multiple plugged-in FTDI USB
//   UART dongles. It discovers matching dongles, creates a dedicated
//   FtdiUartSniffer per serial number, starts/stops background serial reading,
//   forwards received bytes/packets/errors through unified events, and handles
//   hot-swapping JSON protocol definitions or sending commands to any dongle.
// ============================================================================

using System.Collections.Concurrent;
using UARTLib.Protocols;

namespace UARTLib;

/// <summary>
/// Coordinates discovery, lifecycle, event forwarding, and command transmission across
/// multiple concurrent FTDI USB UART devices.
/// </summary>
public class FtdiUartManager : IDisposable
{
    /// <summary>
    /// Internal tracking record pairing a device's <see cref="FtdiUartSniffer"/>, metadata,
    /// running state, and attached event handler delegates (so they can be unsubscribed cleanly).
    /// </summary>
    // C# note: "private sealed class" is visible only inside FtdiUartManager and cannot be subclassed.
    private sealed class ManagedDevice
    {
        /// <summary>Gets or sets the active UART sniffer managing serial I/O for this dongle.</summary>
        // C# note: "required" forces callers creating ManagedDevice to initialize this property.
        public required FtdiUartSniffer Sniffer { get; init; }

        /// <summary>Gets or sets the probed hardware metadata for this dongle.</summary>
        public required EnOceanDongleDevice Info { get; init; }

        /// <summary>Gets or sets whether background reading has been started on <see cref="Sniffer"/>.</summary>
        public bool IsStarted { get; set; }

        // Stored delegate references allow DetachHandlers() to unsubscribe exact handlers via "-=".
        public Action<byte[]>? DataReceivedHandler { get; set; }
        public Action<byte[]>? DataSentHandler { get; set; }
        public Action<Esp3Packet>? TelegramReceivedHandler { get; set; }
        public Action<DecodedProtocolPacket>? ProtocolPacketReceivedHandler { get; set; }
        public Action<Exception>? ErrorHandler { get; set; }
        public Action? DisconnectedHandler { get; set; }
    }

    // Thread-safe map of USB serial number -> ManagedDevice, ignoring upper/lowercase differences.
    private readonly ConcurrentDictionary<string, ManagedDevice> _devices = new(StringComparer.OrdinalIgnoreCase);

    // Factory lambda creating a fresh IFtdiDevice wrapper whenever a new dongle is opened.
    private readonly Func<IFtdiDevice> _ftdiFactory;

    // Enumerator used to list attached FTDI USB devices.
    private readonly IFtdiDeviceEnumerator _enumerator;

    // Shared serial/polling configuration passed to each created FtdiUartSniffer.
    private readonly FtdiSnifferOptions _snifferOptions;

    // Active JSON protocol definition; "volatile" ensures threads always see the latest protocol swap.
    private volatile ProtocolDefinition _activeProtocol;

    // Tracks whether Dispose() has already torn down all managed devices.
    private bool _disposed;

    /// <summary>
    /// Gets the currently active JSON <see cref="ProtocolDefinition"/> used for discovery and decoding.
    /// </summary>
    public ProtocolDefinition ActiveProtocol => _activeProtocol;

    /// <summary>Raised when serial communication starts on a device (passes the device serial number).</summary>
    public event Action<string>? OnDeviceStarted;

    /// <summary>Raised when serial communication stops on a device (passes the device serial number).</summary>
    public event Action<string>? OnDeviceStopped;

    /// <summary>Raised when a device is disconnected or removed from management (passes the serial number).</summary>
    public event Action<string>? OnDeviceDisconnected;

    /// <summary>Raised when raw bytes arrive from a device (passes serial number and raw byte array).</summary>
    public event Action<string, byte[]>? OnDataReceived;

    /// <summary>Raised when raw bytes are transmitted to a device (passes serial number and raw byte array).</summary>
    public event Action<string, byte[]>? OnDataSent;

    /// <summary>Raised when a complete ESP3 packet is parsed from a device (passes serial number and packet).</summary>
    public event Action<string, Esp3Packet>? OnTelegramReceived;

    /// <summary>Raised when a protocol packet is decoded by the active JSON protocol engine (passes serial number and decoded packet).</summary>
    public event Action<string, DecodedProtocolPacket>? OnProtocolPacketReceived;

    /// <summary>Raised when an unhandled exception occurs on a device's background read loop.</summary>
    public event Action<string, Exception>? OnDeviceError;

    /// <summary>Raised after <see cref="LoadProtocolDefinition"/> switches the active protocol.</summary>
    public event Action<ProtocolDefinition>? OnProtocolChanged;

    /// <summary>
    /// Initializes a new <see cref="FtdiUartManager"/> using real FTDI hardware adapters and default options.
    /// </summary>
    public FtdiUartManager()
        : this(() => new FtdiDeviceAdapter(), new FtdiDeviceEnumeratorAdapter(), new FtdiSnifferOptions(), null)
    { }

    /// <summary>
    /// Initializes a new <see cref="FtdiUartManager"/> with injectable FTDI factories/options for production or testing.
    /// </summary>
    /// <param name="ftdiFactory">Factory function returning a new <see cref="IFtdiDevice"/> instance per dongle.</param>
    /// <param name="enumerator">Optional FTDI bus enumerator (defaults to <see cref="FtdiDeviceEnumeratorAdapter"/>).</param>
    /// <param name="snifferOptions">Optional sniffer configuration (defaults to <see cref="FtdiSnifferOptions"/>).</param>
    /// <param name="protocol">Optional initial JSON protocol definition (defaults to <see cref="ProtocolDefinitionLoader.Default"/>).</param>
    public FtdiUartManager(
        Func<IFtdiDevice> ftdiFactory,
        IFtdiDeviceEnumerator? enumerator = null,
        FtdiSnifferOptions? snifferOptions = null,
        ProtocolDefinition? protocol = null)
    {
        _ftdiFactory = ftdiFactory ?? throw new ArgumentNullException(nameof(ftdiFactory));
        _enumerator = enumerator ?? new FtdiDeviceEnumeratorAdapter();
        _snifferOptions = snifferOptions ?? new FtdiSnifferOptions();
        _activeProtocol = protocol ?? ProtocolDefinitionLoader.Default;
    }

    /// <summary>
    /// Gets the number of USB UART devices currently open and tracked by this manager.
    /// </summary>
    public int ConnectedDeviceCount => _devices.Count;

    /// <summary>
    /// Returns a snapshot list of metadata objects for all currently connected devices.
    /// </summary>
    /// <returns>A read-only collection of <see cref="EnOceanDongleDevice"/> metadata.</returns>
    public IReadOnlyCollection<EnOceanDongleDevice> GetConnectedDevices()
    {
        // Project each ManagedDevice entry to its Info property using LINQ Select.
        return _devices.Values.Select(d => d.Info).ToList();
    }

    /// <summary>
    /// Looks up metadata for a connected device by its USB serial number.
    /// </summary>
    /// <param name="serial">The FTDI USB serial number.</param>
    /// <param name="device">Receives the device metadata if found; otherwise <c>null</c>.</param>
    /// <returns><c>true</c> if the device is currently managed; otherwise <c>false</c>.</returns>
    public bool TryGetDeviceInfo(string serial, out EnOceanDongleDevice? device)
    {
        if (!string.IsNullOrWhiteSpace(serial) && _devices.TryGetValue(serial, out var managed))
        {
            device = managed.Info;
            return true;
        }

        device = null;
        return false;
    }

    /// <summary>
    /// Hot-swaps the active JSON protocol definition, disconnecting currently open devices
    /// so subsequent scans probe and open dongles under the new protocol rules.
    /// </summary>
    /// <param name="definition">The new validated protocol definition to activate.</param>
    public void LoadProtocolDefinition(ProtocolDefinition definition)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(definition);
        ProtocolDefinitionLoader.ValidateOrThrow(definition);

        // Close all currently open devices first so none remain bound to the old protocol.
        // .Keys.ToList() takes a snapshot because RemoveDevice modifies _devices.
        foreach (var serial in _devices.Keys.ToList())
            RemoveDevice(serial);

        // Swap the active protocol and notify any UI/service listeners.
        _activeProtocol = definition;
        OnProtocolChanged?.Invoke(definition);
    }

    /// <summary>
    /// Discovers all connected FTDI USB devices matching <see cref="ActiveProtocol"/>,
    /// probes each using the protocol's JSON identification rules, and registers confirmed devices.
    /// </summary>
    /// <returns>A list of newly opened and verified <see cref="EnOceanDongleDevice"/> instances.</returns>
    public IReadOnlyList<EnOceanDongleDevice> DiscoverAndConnectAllDevices()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var protocol = _activeProtocol;
        var discovered = new List<EnOceanDongleDevice>();
        var ftdiDevices = _enumerator.GetDeviceList();

        // Check every enumerated FTDI device against the active protocol's hardware filter.
        foreach (var dev in ftdiDevices)
        {
            if (!protocol.Hardware.MatchesFtdiDevice(dev))
                continue;

            // Attempt to open and probe the device by serial number; skip if already open or unsupported.
            var opened = AddDevice(dev.SerialNumber);
            if (opened is not null)
                discovered.Add(opened);
        }

        return discovered;
    }

    /// <summary>
    /// Backward-compatible alias for <see cref="DiscoverAndConnectAllDevices"/>.
    /// </summary>
    /// <returns>A list of newly opened and verified <see cref="EnOceanDongleDevice"/> instances.</returns>
    public IReadOnlyList<EnOceanDongleDevice> DiscoverAndConnectAllEnOceanDevices() =>
        DiscoverAndConnectAllDevices();

    /// <summary>
    /// Opens, configures, probes, and registers a single FTDI device by its USB <paramref name="serial"/> number.
    /// </summary>
    /// <param name="serial">The FTDI USB serial number to open.</param>
    /// <returns>The populated <see cref="EnOceanDongleDevice"/> on success, or <c>null</c> if already added, invalid, or unsupported.</returns>
    public EnOceanDongleDevice? AddDevice(string serial)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(serial))
            return null;

        // Avoid opening the same serial number twice.
        if (_devices.ContainsKey(serial))
            return null;

        // Create a dedicated sniffer using the factory and try opening/probing the hardware.
        var sniffer = new FtdiUartSniffer(_ftdiFactory(), _snifferOptions, _activeProtocol);
        var device = sniffer.OpenBySerialNumber(serial);
        if (device is null)
        {
            // Clean up the sniffer immediately if opening or probing failed.
            sniffer.Dispose();
            return null;
        }

        var managed = new ManagedDevice
        {
            Sniffer = sniffer,
            Info = device
        };

        // TryAdd handles a rare race where another thread added the same serial simultaneously.
        if (!_devices.TryAdd(serial, managed))
        {
            sniffer.Dispose();
            return null;
        }

        return device;
    }

    /// <summary>
    /// Wires event forwarding and starts the background UART read loop for the specified device.
    /// </summary>
    /// <param name="serial">The USB serial number of a registered device.</param>
    /// <returns><c>true</c> if started (or already running); <c>false</c> if the serial is unknown.</returns>
    public bool StartDeviceCommunication(string serial)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(serial))
            return false;

        if (!_devices.TryGetValue(serial, out var managed))
            return false;

        // Lock per-device state so concurrent Start/Stop/Remove calls cannot double-subscribe events.
        lock (managed)
        {
            if (managed.IsStarted)
                return true;

            // Create forwarding lambdas capturing "serial" so listeners know which dongle produced each event.
            managed.DataReceivedHandler = data => OnDataReceived?.Invoke(serial, data);
            managed.DataSentHandler = data => OnDataSent?.Invoke(serial, data);
            managed.TelegramReceivedHandler = packet => OnTelegramReceived?.Invoke(serial, packet);
            managed.ProtocolPacketReceivedHandler = decoded => OnProtocolPacketReceived?.Invoke(serial, decoded);
            managed.ErrorHandler = ex => OnDeviceError?.Invoke(serial, ex);
            managed.DisconnectedHandler = () => RemoveDevice(serial);

            // Attach the handlers to the underlying FtdiUartSniffer.
            managed.Sniffer.OnDataReceived += managed.DataReceivedHandler;
            managed.Sniffer.OnDataSent += managed.DataSentHandler;
            managed.Sniffer.OnTelegramReceived += managed.TelegramReceivedHandler;
            managed.Sniffer.OnProtocolPacketReceived += managed.ProtocolPacketReceivedHandler;
            managed.Sniffer.OnError += managed.ErrorHandler;
            managed.Sniffer.OnDisconnected += managed.DisconnectedHandler;

            // Start the background serial polling loop.
            managed.Sniffer.Start();
            managed.IsStarted = true;
        }

        // Notify subscribers outside the lock to prevent potential deadlocks.
        OnDeviceStarted?.Invoke(serial);
        return true;
    }

    /// <summary>
    /// Stops background UART reading for a registered device without removing/closing it.
    /// </summary>
    /// <param name="serial">The USB serial number of the device to pause.</param>
    /// <returns><c>true</c> if the device was running and is now stopped; otherwise <c>false</c>.</returns>
    public bool StopDeviceCommunication(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
            return false;

        if (!_devices.TryGetValue(serial, out var managed))
            return false;

        lock (managed)
        {
            if (!managed.IsStarted)
                return false;

            // Unsubscribe handlers first, then stop the sniffer thread.
            DetachHandlers(managed);
            managed.Sniffer.Stop();
            managed.IsStarted = false;
        }

        OnDeviceStopped?.Invoke(serial);
        return true;
    }

    /// <summary>
    /// Unregisters, stops, and disposes a managed device, then raises <see cref="OnDeviceStopped"/> and <see cref="OnDeviceDisconnected"/>.
    /// </summary>
    /// <param name="serial">The USB serial number of the device to remove.</param>
    /// <returns><c>true</c> if the device was found and removed; otherwise <c>false</c>.</returns>
    public bool RemoveDevice(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
            return false;

        // TryRemove atomically removes the entry so only one thread cleans it up.
        if (_devices.TryRemove(serial, out var managed))
        {
            lock (managed)
            {
                DetachHandlers(managed);
                managed.IsStarted = false;
            }
            managed.Sniffer.Dispose();
            OnDeviceStopped?.Invoke(serial);
            OnDeviceDisconnected?.Invoke(serial);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Synchronously writes raw bytes to the specified connected device.
    /// </summary>
    /// <param name="serial">The target device's USB serial number.</param>
    /// <param name="payload">The raw byte array to write over UART.</param>
    /// <returns><c>true</c> if the device was found and the write was issued; otherwise <c>false</c>.</returns>
    public bool SendToDevice(string serial, byte[] payload)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(payload);

        if (!string.IsNullOrWhiteSpace(serial) && _devices.TryGetValue(serial, out var managed))
        {
            managed.Sniffer.SendCommand(payload);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Asynchronously transmits an <see cref="Esp3Packet"/> to the specified device without waiting for a response packet.
    /// </summary>
    /// <param name="serial">The target device's USB serial number.</param>
    /// <param name="packet">The ESP3 packet to send.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous write operation.</param>
    /// <returns>A <see cref="Task{TResult}"/> returning <c>true</c> if all bytes were written.</returns>
    public Task<bool> SendPacketAsync(string serial, Esp3Packet packet, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(packet);

        var managed = GetRequiredDevice(serial);
        return managed.Sniffer.SendPacketAsync(packet, cancellationToken);
    }

    /// <summary>
    /// Asynchronously executes a named command defined in the active JSON protocol on the specified device.
    /// </summary>
    /// <param name="serial">The target device's USB serial number.</param>
    /// <param name="commandId">The command identifier defined in the protocol JSON.</param>
    /// <param name="parameters">Optional command parameter bytes.</param>
    /// <param name="optionalData">Optional ESP3 metadata bytes.</param>
    /// <param name="awaitResponse">Optional override controlling whether to wait for a reply packet.</param>
    /// <param name="timeout">Optional reply timeout.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The decoded response packet, or <c>null</c> if no response was awaited.</returns>
    public Task<DecodedProtocolPacket?> SendProtocolCommandAsync(
        string serial,
        string commandId,
        byte[]? parameters = null,
        byte[]? optionalData = null,
        bool? awaitResponse = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var managed = GetRequiredDevice(serial);
        return managed.Sniffer.SendProtocolCommandAsync(commandId, parameters, optionalData, awaitResponse, timeout, cancellationToken);
    }

    /// <summary>
    /// Asynchronously sends a custom protocol frame (type, data, optional data) and optionally awaits a decoded response.
    /// </summary>
    /// <param name="serial">The target device's USB serial number.</param>
    /// <param name="packetType">Protocol packet type byte.</param>
    /// <param name="data">Main payload bytes.</param>
    /// <param name="optionalData">Optional metadata bytes.</param>
    /// <param name="awaitResponse"><c>true</c> to await a matching response frame.</param>
    /// <param name="timeout">Optional reply timeout.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The decoded response packet, or <c>null</c> if <paramref name="awaitResponse"/> is <c>false</c>.</returns>
    public Task<DecodedProtocolPacket?> SendProtocolFrameAsync(
        string serial,
        byte packetType,
        byte[] data,
        byte[]? optionalData = null,
        bool awaitResponse = true,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var managed = GetRequiredDevice(serial);
        return managed.Sniffer.SendProtocolFrameAsync(packetType, data, optionalData, awaitResponse, timeout, cancellationToken);
    }

    /// <summary>
    /// Asynchronously sends an already-framed raw byte buffer and optionally awaits a decoded response.
    /// </summary>
    /// <param name="serial">The target device's USB serial number.</param>
    /// <param name="rawFrame">Complete raw frame bytes ready for the wire.</param>
    /// <param name="awaitResponse"><c>true</c> to await a response packet.</param>
    /// <param name="timeout">Optional reply timeout.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The decoded response packet, or <c>null</c> if <paramref name="awaitResponse"/> is <c>false</c>.</returns>
    public Task<DecodedProtocolPacket?> SendRawFrameAsync(
        string serial,
        byte[] rawFrame,
        bool awaitResponse = true,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var managed = GetRequiredDevice(serial);
        return managed.Sniffer.SendRawFrameAsync(rawFrame, awaitResponse, timeout, cancellationToken);
    }

    /// <summary>
    /// Asynchronously sends an ESP3 command packet and awaits the transceiver's <see cref="Esp3PacketType.Response"/> packet.
    /// </summary>
    /// <param name="serial">The target device's USB serial number.</param>
    /// <param name="commandPacket">The command packet to send.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Token used to cancel waiting.</param>
    /// <returns>The <see cref="Esp3Packet"/> response from the dongle.</returns>
    public Task<Esp3Packet> SendCommandAndWaitResponseAsync(
        string serial,
        Esp3Packet commandPacket,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(commandPacket);

        var managed = GetRequiredDevice(serial);
        return managed.Sniffer.SendCommandAndWaitResponseAsync(commandPacket, timeout, cancellationToken);
    }

    /// <summary>
    /// Asynchronously sends an ESP3 Common Command (<c>0x05</c>) with optional parameters and awaits the response.
    /// </summary>
    /// <param name="serial">The target device's USB serial number.</param>
    /// <param name="command">The Common Command code.</param>
    /// <param name="parameters">Optional command parameter bytes.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Token used to cancel waiting.</param>
    /// <returns>The <see cref="Esp3Packet"/> response from the dongle.</returns>
    public Task<Esp3Packet> SendCommonCommandAsync(
        string serial,
        EnOceanCommonCommand command,
        byte[]? parameters = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var managed = GetRequiredDevice(serial);
        return managed.Sniffer.SendCommonCommandAsync(command, parameters, timeout, cancellationToken);
    }

    /// <summary>
    /// Asynchronously transmits an EnOcean ERP1 radio telegram via the specified dongle and awaits its ESP3 response.
    /// </summary>
    /// <param name="serial">The target dongle's USB serial number.</param>
    /// <param name="rorg">RORG byte (for example, <c>0xF6</c> for RPS or <c>0xD2</c> for VLD).</param>
    /// <param name="payload">Telegram payload bytes.</param>
    /// <param name="senderId">4-byte sender radio ID (typically within the dongle's Base ID range).</param>
    /// <param name="status">ERP1 status byte.</param>
    /// <param name="optionalData">Optional ESP3 metadata bytes.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Token used to cancel waiting.</param>
    /// <returns>The <see cref="Esp3Packet"/> response confirming transmit queueing.</returns>
    public Task<Esp3Packet> SendRadioErp1Async(
        string serial,
        byte rorg,
        byte[] payload,
        byte[] senderId,
        byte status = 0x00,
        byte[]? optionalData = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var managed = GetRequiredDevice(serial);
        return managed.Sniffer.SendRadioErp1Async(rorg, payload, senderId, status, optionalData, timeout, cancellationToken);
    }

    /// <summary>
    /// Asynchronously transmits an EnOcean ERP2 radio telegram via the specified dongle and awaits its ESP3 response.
    /// </summary>
    /// <param name="serial">The target dongle's USB serial number.</param>
    /// <param name="erp2Payload">Serialized ERP2 frame bytes.</param>
    /// <param name="optionalData">Optional ESP3 metadata bytes.</param>
    /// <param name="timeout">Optional response timeout.</param>
    /// <param name="cancellationToken">Token used to cancel waiting.</param>
    /// <returns>The <see cref="Esp3Packet"/> response confirming transmit queueing.</returns>
    public Task<Esp3Packet> SendRadioErp2Async(
        string serial,
        byte[] erp2Payload,
        byte[]? optionalData = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var managed = GetRequiredDevice(serial);
        return managed.Sniffer.SendRadioErp2Async(erp2Payload, optionalData, timeout, cancellationToken);
    }

    /// <summary>
    /// Retrieves a connected <see cref="ManagedDevice"/> by serial number or throws <see cref="KeyNotFoundException"/>.
    /// </summary>
    /// <param name="serial">The USB serial number to look up.</param>
    /// <returns>The matching <see cref="ManagedDevice"/>.</returns>
    private ManagedDevice GetRequiredDevice(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial) || !_devices.TryGetValue(serial, out var managed))
            throw new KeyNotFoundException($"UART FTDI device '{serial}' is not connected.");
        return managed;
    }

    /// <summary>
    /// Unsubscribes all stored event delegates from a <see cref="ManagedDevice"/>'s sniffer to prevent memory leaks.
    /// </summary>
    /// <param name="managed">The managed device record whose handlers should be detached.</param>
    private static void DetachHandlers(ManagedDevice managed)
    {
        // Only unsubscribe each delegate if it was previously attached, then null out the reference.
        if (managed.DataReceivedHandler is not null)
        {
            managed.Sniffer.OnDataReceived -= managed.DataReceivedHandler;
            managed.DataReceivedHandler = null;
        }
        if (managed.DataSentHandler is not null)
        {
            managed.Sniffer.OnDataSent -= managed.DataSentHandler;
            managed.DataSentHandler = null;
        }
        if (managed.TelegramReceivedHandler is not null)
        {
            managed.Sniffer.OnTelegramReceived -= managed.TelegramReceivedHandler;
            managed.TelegramReceivedHandler = null;
        }
        if (managed.ProtocolPacketReceivedHandler is not null)
        {
            managed.Sniffer.OnProtocolPacketReceived -= managed.ProtocolPacketReceivedHandler;
            managed.ProtocolPacketReceivedHandler = null;
        }
        if (managed.ErrorHandler is not null)
        {
            managed.Sniffer.OnError -= managed.ErrorHandler;
            managed.ErrorHandler = null;
        }
        if (managed.DisconnectedHandler is not null)
        {
            managed.Sniffer.OnDisconnected -= managed.DisconnectedHandler;
            managed.DisconnectedHandler = null;
        }
    }

    /// <summary>
    /// Closes and disposes every managed FTDI device and marks this manager as disposed.
    /// </summary>
    public void Dispose()
    {
        // Ensure Dispose() is idempotent.
        if (_disposed) return;
        _disposed = true;

        // Snapshot keys with ToList() before iterating so RemoveDevice can safely mutate _devices.
        foreach (var serial in _devices.Keys.ToList())
            RemoveDevice(serial);
    }
}
