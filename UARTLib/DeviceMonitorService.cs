using System.Management;
using UARTLib.Protocols;

namespace UARTLib;

public class DeviceMonitorService : IDisposable
{
    public event Action<string>? OnDeviceConnected;
    public event Action<string>? OnDeviceDisconnected;

    private readonly IFtdiDeviceEnumerator _enumerator;
    private volatile ProtocolDefinition _protocol;
    private ManagementEventWatcher? _insertWatcher;
    private ManagementEventWatcher? _removeWatcher;
    private bool _started;
    private bool _disposed;

    public DeviceMonitorService() : this(new FtdiDeviceEnumeratorAdapter(), null) { }

    public DeviceMonitorService(IFtdiDeviceEnumerator enumerator, ProtocolDefinition? protocol = null)
    {
        _enumerator = enumerator ?? throw new ArgumentNullException(nameof(enumerator));
        _protocol = protocol ?? ProtocolDefinitionLoader.Default;
    }

    public ProtocolDefinition ActiveProtocol => _protocol;
    public bool IsRunning => _started;

    /// <summary>
    /// Updates the active JSON protocol definition so hardware/FTDI filtering immediately adapts.
    /// </summary>
    public void SetProtocolDefinition(ProtocolDefinition protocol)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        ProtocolDefinitionLoader.ValidateOrThrow(protocol);
        _protocol = protocol;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;

        const string queryInsert = "SELECT * FROM __InstanceCreationEvent WITHIN 2 WHERE TargetInstance ISA 'Win32_PnPEntity'";
        const string queryRemove = "SELECT * FROM __InstanceDeletionEvent WITHIN 2 WHERE TargetInstance ISA 'Win32_PnPEntity'";

        _insertWatcher = new ManagementEventWatcher(new WqlEventQuery(queryInsert));
        _removeWatcher = new ManagementEventWatcher(new WqlEventQuery(queryRemove));

        _insertWatcher.EventArrived += (_, e) =>
        {
            var device = (ManagementBaseObject)e.NewEvent["TargetInstance"];
            HandleDeviceArrival(device["DeviceID"]?.ToString());
        };

        _removeWatcher.EventArrived += (_, e) =>
        {
            var device = (ManagementBaseObject)e.NewEvent["TargetInstance"];
            HandleDeviceRemoval(device["DeviceID"]?.ToString());
        };

        _insertWatcher.Start();
        _removeWatcher.Start();
        _started = true;
    }

    public void HandleDeviceArrival(string? deviceId)
    {
        if (!IsSupportedDeviceId(deviceId))
            return;

        _enumerator.Rescan();
        string serial = ExtractSerialFromDeviceId(deviceId);
        if (!string.IsNullOrEmpty(serial))
            OnDeviceConnected?.Invoke(serial);
    }

    public void HandleDeviceRemoval(string? deviceId)
    {
        if (!IsSupportedDeviceId(deviceId))
            return;

        _enumerator.Rescan();
        string serial = ExtractSerialFromDeviceId(deviceId);
        if (!string.IsNullOrEmpty(serial))
            OnDeviceDisconnected?.Invoke(serial);
    }

    public bool IsSupportedDeviceId(string? deviceId) =>
        _protocol.Hardware.IsDeviceIdSupported(deviceId);

    /// <summary>
    /// Returns all connected FTDI USB devices supported by the currently loaded <see cref="ActiveProtocol"/>.
    /// </summary>
    public IReadOnlyList<FtdiDeviceInfo> GetConnectedFtdiDevices()
    {
        var protocol = _protocol;
        var devices = _enumerator.GetDeviceList();
        var supported = new List<FtdiDeviceInfo>();

        foreach (var dev in devices)
        {
            if (protocol.Hardware.MatchesFtdiDevice(dev))
                supported.Add(dev);
        }

        return supported;
    }

    /// <summary>
    /// Returns serial numbers of all connected FTDI USB devices supported by the currently loaded <see cref="ActiveProtocol"/>.
    /// </summary>
    public List<string> GetConnectedFtdiSerials()
    {
        var devices = GetConnectedFtdiDevices();
        var serials = new List<string>(devices.Count);
        foreach (var dev in devices)
            serials.Add(dev.SerialNumber);
        return serials;
    }

    public static bool IsFtdiDeviceId(string? deviceId)
    {
        return !string.IsNullOrWhiteSpace(deviceId) &&
               deviceId.Contains(EnOceanConstants.FtdiVendorIdToken, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Extracts the FTDI serial number from Windows PnP DeviceID strings such as:
    /// - USB\VID_0403&amp;PID_6001\FT123456
    /// - USB\VID_0403&amp;PID_6015\DN05ABCD
    /// - FTDIBUS\VID_0403+PID_6001+FT123456A\0000
    /// </summary>
    public static string ExtractSerialFromDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return string.Empty;

        var parts = deviceId.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return string.Empty;

        // Handle FTDIBUS\VID_0403+PID_6001+<SERIAL>\0000
        if (parts[0].Equals("FTDIBUS", StringComparison.OrdinalIgnoreCase))
        {
            var plusParts = parts[1].Split('+', StringSplitOptions.RemoveEmptyEntries);
            if (plusParts.Length >= 3)
                return plusParts[2];
            return string.Empty;
        }

        // Handle USB\VID_0403&PID_6001\<SERIAL>
        if (parts.Length >= 3)
            return parts[2];

        return string.Empty;
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;

        try { _insertWatcher?.Stop(); } catch { }
        try { _removeWatcher?.Stop(); } catch { }

        _insertWatcher?.Dispose();
        _removeWatcher?.Dispose();
        _insertWatcher = null;
        _removeWatcher = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
