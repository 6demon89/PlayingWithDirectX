// ============================================================================
// File: DeviceMonitorService.cs
// Role in UART / EnOcean Hardware Layer:
//   Watches Windows for USB Plug-and-Play (PnP) arrival and removal events
//   using WMI (Windows Management Instrumentation) so the application knows
//   immediately when an FTDI USB-to-serial dongle is plugged in or unplugged,
//   and provides helper methods to list currently connected supported dongles.
// ============================================================================

using System.Management;
using UARTLib.Protocols;

namespace UARTLib;

/// <summary>
/// Monitors Windows USB Plug-and-Play events for FTDI serial devices and notifies subscribers
/// when supported dongles are connected or disconnected.
/// </summary>
/// <remarks>
/// C# note: Implementing <see cref="IDisposable"/> means callers should call <see cref="Dispose"/>
/// (or wrap the service in a <c>using</c> block) so the background WMI event watchers are stopped cleanly.
/// </remarks>
public class DeviceMonitorService : IDisposable
{
    /// <summary>
    /// Raised when a supported FTDI USB device is plugged in; passes the extracted USB serial number.
    /// </summary>
    // C# note: "Action<string>?" is a nullable delegate event; "?" means there may be no subscribers yet.
    public event Action<string>? OnDeviceConnected;

    /// <summary>
    /// Raised when a supported FTDI USB device is unplugged; passes the extracted USB serial number.
    /// </summary>
    public event Action<string>? OnDeviceDisconnected;

    // Enumerator used to ask the FTDI driver to rescan the USB bus and list connected devices.
    private readonly IFtdiDeviceEnumerator _enumerator;

    // Currently active JSON protocol rules used to decide which USB IDs/FTDI chips are supported.
    // C# note: "volatile" ensures background WMI event threads always read the newest reference.
    private volatile ProtocolDefinition _protocol;

    // WMI watchers listening for Windows PnP device insertion and removal notifications.
    private ManagementEventWatcher? _insertWatcher;
    private ManagementEventWatcher? _removeWatcher;

    // Lifecycle state flags preventing duplicate starts or double disposal.
    private bool _started;
    private bool _disposed;

    /// <summary>
    /// Initializes a new <see cref="DeviceMonitorService"/> using the real FTDI USB enumerator and default protocol rules.
    /// </summary>
    // C# note: ": this(...)" chains to the main constructor below with default dependencies.
    public DeviceMonitorService() : this(new FtdiDeviceEnumeratorAdapter(), null) { }

    /// <summary>
    /// Initializes a new <see cref="DeviceMonitorService"/> with a custom device enumerator and optional protocol definition.
    /// </summary>
    /// <param name="enumerator">The FTDI device enumerator used to rescan and query connected hardware.</param>
    /// <param name="protocol">Optional JSON protocol definition; uses <see cref="ProtocolDefinitionLoader.Default"/> when <c>null</c>.</param>
    public DeviceMonitorService(IFtdiDeviceEnumerator enumerator, ProtocolDefinition? protocol = null)
    {
        // Null-coalescing throw ensures _enumerator is never null; falls back to Default protocol if null.
        _enumerator = enumerator ?? throw new ArgumentNullException(nameof(enumerator));
        _protocol = protocol ?? ProtocolDefinitionLoader.Default;
    }

    /// <summary>
    /// Gets the JSON protocol definition currently used to filter supported USB/FTDI hardware.
    /// </summary>
    public ProtocolDefinition ActiveProtocol => _protocol;

    /// <summary>
    /// Gets a value indicating whether WMI USB plug-and-play monitoring is currently active.
    /// </summary>
    public bool IsRunning => _started;

    /// <summary>
    /// Updates the active JSON protocol definition so hardware/FTDI filtering immediately adapts.
    /// </summary>
    /// <param name="protocol">The new validated protocol definition to activate.</param>
    public void SetProtocolDefinition(ProtocolDefinition protocol)
    {
        // Validate that the caller did not pass null and that the protocol definition is structurally valid.
        ArgumentNullException.ThrowIfNull(protocol);
        ProtocolDefinitionLoader.ValidateOrThrow(protocol);

        // Atomically swap the volatile field so incoming WMI events use the new rules immediately.
        _protocol = protocol;
    }

    /// <summary>
    /// Starts background Windows WMI watchers that listen for USB Plug-and-Play arrival and removal events.
    /// </summary>
    public void Start()
    {
        // Guard against calling Start() after Dispose(), or starting twice when already running.
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started) return;

        // WQL (WMI Query Language) queries asking Windows to poll Win32_PnPEntity changes every 2 seconds.
        const string queryInsert = "SELECT * FROM __InstanceCreationEvent WITHIN 2 WHERE TargetInstance ISA 'Win32_PnPEntity'";
        const string queryRemove = "SELECT * FROM __InstanceDeletionEvent WITHIN 2 WHERE TargetInstance ISA 'Win32_PnPEntity'";

        // Create WMI event watcher objects for insertion and deletion events.
        _insertWatcher = new ManagementEventWatcher(new WqlEventQuery(queryInsert));
        _removeWatcher = new ManagementEventWatcher(new WqlEventQuery(queryRemove));

        // Subscribe to arrival events using a lambda "(_, e) => { ... }" where "_" discards the unused sender parameter.
        _insertWatcher.EventArrived += (_, e) =>
        {
            // Extract the Win32_PnPEntity object from the WMI event payload and forward its DeviceID string.
            var device = (ManagementBaseObject)e.NewEvent["TargetInstance"];
            HandleDeviceArrival(device["DeviceID"]?.ToString());
        };

        // Subscribe to removal events in the same way.
        _removeWatcher.EventArrived += (_, e) =>
        {
            var device = (ManagementBaseObject)e.NewEvent["TargetInstance"];
            HandleDeviceRemoval(device["DeviceID"]?.ToString());
        };

        // Begin listening on background WMI threads and mark the service as started.
        _insertWatcher.Start();
        _removeWatcher.Start();
        _started = true;
    }

    /// <summary>
    /// Processes a Windows PnP device arrival event for the given <paramref name="deviceId"/>.
    /// </summary>
    /// <param name="deviceId">The Windows Plug-and-Play DeviceID string (for example, <c>USB\VID_0403&amp;PID_6001\FT123456</c>).</param>
    public void HandleDeviceArrival(string? deviceId)
    {
        // Ignore unrelated USB devices (mice, keyboards, etc.) that do not match the active protocol's hardware rules.
        if (!IsSupportedDeviceId(deviceId))
            return;

        // Refresh the FTDI driver's internal USB list before notifying listeners.
        _enumerator.Rescan();
        string serial = ExtractSerialFromDeviceId(deviceId);

        // Only raise the event if a non-empty FTDI serial number was extracted.
        // C# note: "?." safely invokes the event only if at least one subscriber is attached.
        if (!string.IsNullOrEmpty(serial))
            OnDeviceConnected?.Invoke(serial);
    }

    /// <summary>
    /// Processes a Windows PnP device removal event for the given <paramref name="deviceId"/>.
    /// </summary>
    /// <param name="deviceId">The Windows Plug-and-Play DeviceID string of the unplugged device.</param>
    public void HandleDeviceRemoval(string? deviceId)
    {
        // Ignore devices that are not part of the active protocol's supported hardware.
        if (!IsSupportedDeviceId(deviceId))
            return;

        // Refresh the FTDI driver list and notify subscribers if we identified the serial number.
        _enumerator.Rescan();
        string serial = ExtractSerialFromDeviceId(deviceId);
        if (!string.IsNullOrEmpty(serial))
            OnDeviceDisconnected?.Invoke(serial);
    }

    /// <summary>
    /// Checks whether a Windows PnP DeviceID matches the hardware filter rules of <see cref="ActiveProtocol"/>.
    /// </summary>
    /// <param name="deviceId">The Windows PnP DeviceID string to test.</param>
    /// <returns><c>true</c> if the DeviceID is supported; otherwise <c>false</c>.</returns>
    public bool IsSupportedDeviceId(string? deviceId) =>
        _protocol.Hardware.IsDeviceIdSupported(deviceId);

    /// <summary>
    /// Returns all connected FTDI USB devices supported by the currently loaded <see cref="ActiveProtocol"/>.
    /// </summary>
    /// <returns>A read-only list of matching <see cref="FtdiDeviceInfo"/> records.</returns>
    public IReadOnlyList<FtdiDeviceInfo> GetConnectedFtdiDevices()
    {
        // Capture the volatile reference in a local variable so it stays consistent for the entire loop.
        var protocol = _protocol;
        var devices = _enumerator.GetDeviceList();
        var supported = new List<FtdiDeviceInfo>();

        // Keep only FTDI devices whose VID/PID/chip type match the active protocol definition.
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
    /// <returns>A list of USB serial number strings.</returns>
    public List<string> GetConnectedFtdiSerials()
    {
        var devices = GetConnectedFtdiDevices();

        // Pre-size the list to avoid resizing allocations as we copy each serial number.
        var serials = new List<string>(devices.Count);
        foreach (var dev in devices)
            serials.Add(dev.SerialNumber);
        return serials;
    }

    /// <summary>
    /// Checks whether a Windows PnP DeviceID belongs to an FTDI chip (<c>VID_0403</c>).
    /// </summary>
    /// <param name="deviceId">The Windows PnP DeviceID string.</param>
    /// <returns><c>true</c> if the DeviceID contains FTDI's USB Vendor ID token; otherwise <c>false</c>.</returns>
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
    /// <param name="deviceId">The raw Windows PnP DeviceID string.</param>
    /// <returns>The extracted serial number, or <see cref="string.Empty"/> if the format is not recognized.</returns>
    public static string ExtractSerialFromDeviceId(string? deviceId)
    {
        // Guard against null or blank DeviceID strings.
        if (string.IsNullOrWhiteSpace(deviceId))
            return string.Empty;

        // Split the path by backslash '\', ignoring empty segments.
        var parts = deviceId.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return string.Empty;

        // Handle FTDIBUS\VID_0403+PID_6001+<SERIAL>\0000
        if (parts[0].Equals("FTDIBUS", StringComparison.OrdinalIgnoreCase))
        {
            // The middle segment separates VID, PID, and serial number with '+' signs.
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

    /// <summary>
    /// Stops the WMI USB plug-and-play watchers and releases their underlying system resources.
    /// </summary>
    public void Stop()
    {
        // Return immediately if monitoring is not currently running.
        if (!_started) return;
        _started = false;

        // Stopping a WMI watcher can throw if Windows already tore down the WMI session; ignore safely on shutdown.
        try { _insertWatcher?.Stop(); } catch { }
        try { _removeWatcher?.Stop(); } catch { }

        // Dispose both watchers and clear references so Start() can recreate them later if needed.
        _insertWatcher?.Dispose();
        _removeWatcher?.Dispose();
        _insertWatcher = null;
        _removeWatcher = null;
    }

    /// <summary>
    /// Stops monitoring and marks the service as disposed so it cannot be restarted.
    /// </summary>
    public void Dispose()
    {
        // Ensure Dispose() is safe to call more than once.
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
