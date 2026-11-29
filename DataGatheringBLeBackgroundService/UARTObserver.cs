// ============================================================================
// File: DataGatheringBLeBackgroundService/UARTObserver.cs
// Purpose: Discovers and monitors USB-to-serial FTDI UART dongles (such as
//          EnOcean USB gateways), reads raw serial bytes and decoded protocol
//          packets, and saves them into the database.
// Connections: Registered as a singleton in Program.cs, started by Worker.cs,
//              delegates hardware communication to UARTLib, and stores data in DataStorage.
// ============================================================================

using DataGathering.DataContext;
using UARTLib;
using UARTLib.Protocols;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Observes FTDI-based UART (Universal Asynchronous Receiver-Transmitter serial) dongles,
/// tracks USB plug/unplug events, and persists incoming serial data to <see cref="DataStorage"/>.
/// </summary>
public class UARTObserver
{
    /// <summary>Logger for recording device discovery, packet logs, and hardware errors.</summary>
    private readonly ILogger<UARTObserver> _logger;
    /// <summary>Database context for saving discovered FTDI devices and received UART bytes.</summary>
    private readonly DataStorage _dataStorage;
    /// <summary>UARTLib manager that opens FTDI connections and reads incoming serial frames.</summary>
    private readonly FtdiUartManager _ftdiManager;
    /// <summary>Background USB monitor that watches for FTDI devices being plugged in or unplugged.</summary>
    private readonly DeviceMonitorService _monitor;
    /// <summary>Lookup table mapping each connected dongle's serial string to its <see cref="EnOceanDongleDevice"/> info.</summary>
    private readonly Dictionary<string, EnOceanDongleDevice> _connectedDevices = new();

    /// <summary>
    /// Gets the protocol definition currently used to parse incoming serial packets.
    /// Uses <c>=&gt;</c> (expression-bodied property) to forward directly from <c>_ftdiManager</c>.
    /// </summary>
    public ProtocolDefinition ActiveProtocol => _ftdiManager.ActiveProtocol;

    /// <summary>
    /// Initializes a new <see cref="UARTObserver"/> with logging, database storage, and an optional protocol definition.
    /// </summary>
    /// <param name="logger">Injected logger instance.</param>
    /// <param name="storage">Injected <see cref="DataStorage"/> instance.</param>
    /// <param name="protocol">
    /// Optional <see cref="ProtocolDefinition"/> (<c>?</c> means nullable, defaulting to <c>null</c>);
    /// falls back to <see cref="ProtocolDefinitionLoader.Default"/> when omitted.
    /// </param>
    public UARTObserver(ILogger<UARTObserver> logger, DataStorage storage, ProtocolDefinition? protocol = null)
    {
        // Store the injected logger and database context.
        _logger = logger;
        _dataStorage = storage;

        // "??" (null-coalescing operator) uses the provided protocol, or Default if protocol is null.
        var activeProtocol = protocol ?? ProtocolDefinitionLoader.Default;
        // Create the FTDI manager, passing a factory lambda "() => new FtdiDeviceAdapter()" so it can create adapters per device.
        _ftdiManager = new FtdiUartManager(
            () => new FtdiDeviceAdapter(),
            new FtdiDeviceEnumeratorAdapter(),
            new FtdiSnifferOptions(),
            activeProtocol);
        // Create the USB device hot-plug monitor using the same protocol definition.
        _monitor = new DeviceMonitorService(new FtdiDeviceEnumeratorAdapter(), activeProtocol);
    }

    /// <summary>
    /// Replaces the active serial protocol definition on both the monitor and UART manager,
    /// and clears the cached connected-device dictionary.
    /// </summary>
    /// <param name="protocol">The new non-null <see cref="ProtocolDefinition"/> to apply.</param>
    public void LoadProtocol(ProtocolDefinition protocol)
    {
        // Guard clause: immediately throw an ArgumentNullException if caller passed null.
        ArgumentNullException.ThrowIfNull(protocol);
        // Apply the new protocol to both the hot-plug monitor and the UART communication manager.
        _monitor.SetProtocolDefinition(protocol);
        _ftdiManager.LoadProtocolDefinition(protocol);
        // Clear previously tracked devices since protocol rules have changed.
        _connectedDevices.Clear();
    }

    /// <summary>
    /// Scans for already-attached FTDI dongles, begins reading from them, and wires up
    /// hot-plug and data-received event handlers for ongoing UART observation.
    /// </summary>
    public void StartScan()
    {
        // Step 1: Loop through every FTDI serial number currently plugged into the PC.
        foreach (var serial in _monitor.GetConnectedFtdiSerials())
        {
            // Register the device with the UART manager to query its firmware/chip metadata.
            var device = _ftdiManager.AddDevice(serial);
            _logger.LogInformation("FTDI device found: {Serial}", serial);
            // Only proceed if the device opened and responded successfully.
            if (device != null)
            {
                // Save the device in our in-memory dictionary and persist its metadata to the database.
                _connectedDevices[serial] = device;
                // .Wait() blocks synchronously until the async AddFTDIDevice Task completes.
                _dataStorage.AddFTDIDevice(
                    serial,
                    device.AppName,
                    device.AppVersion,
                    device.Frequency,
                    device.EurID
                    ).Wait();
                _dataStorage.SaveChanges();

                _logger.LogInformation(
                    "Protocol '{ProtocolId}' Device found {AppName} {AppVersion} {EurID} {Info}",
                    device.ProtocolId,
                    device.AppName,
                    device.AppVersion,
                    device.EurID,
                    device.AdditionalSerialDeviceInfo);
                // Start reading serial data from this dongle inside a try/catch so hardware errors don't stop other dongles.
                try
                {
                    _ftdiManager.StartDeviceCommunication(serial);
                }
                catch (Exception ex)
                {
                    _logger.LogError("Could not manage to start observation of {Serial} UART device: {Message}", serial, ex.Message);
                }
            }
        }

        // Step 2: Subscribe a lambda (serial => { ... }) for USB dongles plugged in later while running.
        _monitor.OnDeviceConnected += serial =>
        {
            _logger.LogInformation("FTDI device connected: {Serial}", serial);
            var device = _ftdiManager.AddDevice(serial);
            if (device != null)
            {
                _connectedDevices[serial] = device;
                _ftdiManager.StartDeviceCommunication(serial);
            }
        };

        // Step 3: Subscribe a lambda to clean up tracking and close ports when a dongle is unplugged.
        _monitor.OnDeviceDisconnected += serial =>
        {
            _logger.LogInformation("FTDI device disconnected: {Serial}", serial);
            _connectedDevices.Remove(serial);
            _ftdiManager.RemoveDevice(serial);
        };

        // Step 4: Start the background USB hot-plug monitor.
        _monitor.Start();
        // Step 5: Subscribe an async lambda to store raw incoming UART byte chunks into the database.
        _ftdiManager.OnDataReceived += async (s, e) =>
        {
            _logger.LogInformation("Data on {Serial}: {Hex}", s, Convert.ToHexString(e));
            try
            {
                // Asynchronously write the raw bytes, dongle serial, and timestamp to DataStorage.
                await _dataStorage.AddUartData(e, s, DateTime.Now);
            }
            catch (Exception ex)
            {
                _logger.LogError("{Message}", ex.Message);
            }
        };
        // Step 6: Subscribe a lambda to log higher-level decoded protocol packets as they arrive.
        _ftdiManager.OnProtocolPacketReceived += (s, p) =>
        {
            _logger.LogInformation("Packet on {Serial} [{Protocol}]: {Summary}", s, p.ProtocolName, p.Summary);
        };
    }
}