using System.Collections.Concurrent;
using UARTLib.Protocols;

namespace UARTLib;

public class FtdiUartManager : IDisposable
{
    private sealed class ManagedDevice
    {
        public required FtdiUartSniffer Sniffer { get; init; }
        public required EnOceanDongleDevice Info { get; init; }
        public bool IsStarted { get; set; }
        public Action<byte[]>? DataReceivedHandler { get; set; }
        public Action<byte[]>? DataSentHandler { get; set; }
        public Action<Esp3Packet>? TelegramReceivedHandler { get; set; }
        public Action<DecodedProtocolPacket>? ProtocolPacketReceivedHandler { get; set; }
        public Action<Exception>? ErrorHandler { get; set; }
        public Action? DisconnectedHandler { get; set; }
    }

    private readonly ConcurrentDictionary<string, ManagedDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<IFtdiDevice> _ftdiFactory;
    private readonly IFtdiDeviceEnumerator _enumerator;
    private readonly FtdiSnifferOptions _snifferOptions;
    private volatile ProtocolDefinition _activeProtocol;
    private bool _disposed;

    public ProtocolDefinition ActiveProtocol => _activeProtocol;

    public event Action<string>? OnDeviceStarted;
    public event Action<string>? OnDeviceStopped;
    public event Action<string>? OnDeviceDisconnected;
    public event Action<string, byte[]>? OnDataReceived;
    public event Action<string, byte[]>? OnDataSent;
    public event Action<string, Esp3Packet>? OnTelegramReceived;
    public event Action<string, DecodedProtocolPacket>? OnProtocolPacketReceived;
    public event Action<string, Exception>? OnDeviceError;
    public event Action<ProtocolDefinition>? OnProtocolChanged;

    public FtdiUartManager()
        : this(() => new FtdiDeviceAdapter(), new FtdiDeviceEnumeratorAdapter(), new FtdiSnifferOptions(), null)
    { }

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

    public int ConnectedDeviceCount => _devices.Count;

    public IReadOnlyCollection<EnOceanDongleDevice> GetConnectedDevices()
    {
        return _devices.Values.Select(d => d.Info).ToList();
    }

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
    public void LoadProtocolDefinition(ProtocolDefinition definition)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(definition);
        ProtocolDefinitionLoader.ValidateOrThrow(definition);

        foreach (var serial in _devices.Keys.ToList())
            RemoveDevice(serial);

        _activeProtocol = definition;
        OnProtocolChanged?.Invoke(definition);
    }

    /// <summary>
    /// Discovers all connected FTDI USB devices matching <see cref="ActiveProtocol"/>,
    /// probes each using the protocol's JSON identification rules, and registers confirmed devices.
    /// </summary>
    public IReadOnlyList<EnOceanDongleDevice> DiscoverAndConnectAllDevices()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var protocol = _activeProtocol;
        var discovered = new List<EnOceanDongleDevice>();
        var ftdiDevices = _enumerator.GetDeviceList();

        foreach (var dev in ftdiDevices)
        {
            if (!protocol.Hardware.MatchesFtdiDevice(dev))
                continue;

            var opened = AddDevice(dev.SerialNumber);
            if (opened is not null)
                discovered.Add(opened);
        }

        return discovered;
    }

    /// <summary>
    /// Backward-compatible alias for <see cref="DiscoverAndConnectAllDevices"/>.
    /// </summary>
    public IReadOnlyList<EnOceanDongleDevice> DiscoverAndConnectAllEnOceanDevices() =>
        DiscoverAndConnectAllDevices();

    public EnOceanDongleDevice? AddDevice(string serial)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(serial))
            return null;

        if (_devices.ContainsKey(serial))
            return null;

        var sniffer = new FtdiUartSniffer(_ftdiFactory(), _snifferOptions, _activeProtocol);
        var device = sniffer.OpenBySerialNumber(serial);
        if (device is null)
        {
            sniffer.Dispose();
            return null;
        }

        var managed = new ManagedDevice
        {
            Sniffer = sniffer,
            Info = device
        };

        if (!_devices.TryAdd(serial, managed))
        {
            sniffer.Dispose();
            return null;
        }

        return device;
    }

    public bool StartDeviceCommunication(string serial)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(serial))
            return false;

        if (!_devices.TryGetValue(serial, out var managed))
            return false;

        lock (managed)
        {
            if (managed.IsStarted)
                return true;

            managed.DataReceivedHandler = data => OnDataReceived?.Invoke(serial, data);
            managed.DataSentHandler = data => OnDataSent?.Invoke(serial, data);
            managed.TelegramReceivedHandler = packet => OnTelegramReceived?.Invoke(serial, packet);
            managed.ProtocolPacketReceivedHandler = decoded => OnProtocolPacketReceived?.Invoke(serial, decoded);
            managed.ErrorHandler = ex => OnDeviceError?.Invoke(serial, ex);
            managed.DisconnectedHandler = () => RemoveDevice(serial);

            managed.Sniffer.OnDataReceived += managed.DataReceivedHandler;
            managed.Sniffer.OnDataSent += managed.DataSentHandler;
            managed.Sniffer.OnTelegramReceived += managed.TelegramReceivedHandler;
            managed.Sniffer.OnProtocolPacketReceived += managed.ProtocolPacketReceivedHandler;
            managed.Sniffer.OnError += managed.ErrorHandler;
            managed.Sniffer.OnDisconnected += managed.DisconnectedHandler;

            managed.Sniffer.Start();
            managed.IsStarted = true;
        }

        OnDeviceStarted?.Invoke(serial);
        return true;
    }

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

            DetachHandlers(managed);
            managed.Sniffer.Stop();
            managed.IsStarted = false;
        }

        OnDeviceStopped?.Invoke(serial);
        return true;
    }

    public bool RemoveDevice(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial))
            return false;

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

    public Task<bool> SendPacketAsync(string serial, Esp3Packet packet, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(packet);

        var managed = GetRequiredDevice(serial);
        return managed.Sniffer.SendPacketAsync(packet, cancellationToken);
    }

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

    private ManagedDevice GetRequiredDevice(string serial)
    {
        if (string.IsNullOrWhiteSpace(serial) || !_devices.TryGetValue(serial, out var managed))
            throw new KeyNotFoundException($"UART FTDI device '{serial}' is not connected.");
        return managed;
    }

    private static void DetachHandlers(ManagedDevice managed)
    {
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var serial in _devices.Keys.ToList())
            RemoveDevice(serial);
    }
}
