// ============================================================================
// File: FakeFtdiBus.cs
// Role in UART / EnOcean Hardware Test Layer:
//   Simulates an entire virtual USB hub containing multiple EnOcean dongles at
//   once. Think of it as a "virtual USB switchboard": tests register several
//   FakeEnOceanProfile dongles with distinct serial numbers, and each time
//   FtdiUartManager calls CreateRouter(), it gets a fresh RoutingFakeFtdiDevice
//   proxy that routes calls to whichever serial number is opened.
//
// C# Keywords Used Here:
//   - "ConcurrentDictionary<string, FakeEnOceanFtdiDevice>": Thread-safe
//     key-value lookup table keyed by USB serial number.
//   - "private sealed class RoutingFakeFtdiDevice": A nested helper class
//     hidden inside FakeFtdiBus that implements IFtdiDevice and forwards every
//     driver call to the bound target FakeEnOceanFtdiDevice.
// ============================================================================

using System.Collections.Concurrent;
using FTD2XX_NET;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// Virtual multi-dongle USB bus that pairs a <see cref="FakeFtdiDeviceEnumerator"/> with
/// per-serial <see cref="FakeEnOceanFtdiDevice"/> instances, routing each <see cref="IFtdiDevice"/>
/// handle to the correct virtual dongle when opened by serial number or index.
/// </summary>
/// <remarks>
/// Includes the nested <see cref="RoutingFakeFtdiDevice"/> proxy returned by <see cref="CreateRouter"/>
/// so multi-dongle manager tests can open multiple virtual devices concurrently.
/// </remarks>
internal sealed class FakeFtdiBus
{
    // ConcurrentDictionary allows multiple dongles/threads to look up devices simultaneously without locks.
    private readonly ConcurrentDictionary<string, FakeEnOceanFtdiDevice> _devicesBySerial = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Enumerator exposed to <see cref="FtdiUartManager"/> and <see cref="DeviceMonitorService"/>.</summary>
    public FakeFtdiDeviceEnumerator Enumerator { get; } = new();

    /// <summary>
    /// Creates a <see cref="FakeEnOceanFtdiDevice"/> for <paramref name="profile"/>, adds it to
    /// the bus lookup table and enumerator device list, and returns it so tests can inject RX packets or errors.
    /// </summary>
    /// <param name="profile">Simulated hardware profile to register on the virtual USB bus.</param>
    /// <returns>The created <see cref="FakeEnOceanFtdiDevice"/> instance for direct test interaction.</returns>
    public FakeEnOceanFtdiDevice Register(FakeEnOceanProfile profile)
    {
        // Create the simulated device, index it by serial number, and advertise it in Enumerator.Devices.
        var dev = new FakeEnOceanFtdiDevice(profile);
        _devicesBySerial[profile.SerialNumber] = dev;
        Enumerator.Devices.Add(new FtdiDeviceInfo(
            profile.SerialNumber,
            profile.FtdiDescription,
            profile.DeviceType,
            0x04036001,
            (uint)Enumerator.Devices.Count,
            0));
        return dev;
    }

    /// <summary>
    /// Factory method creating a fresh routing wrapper for <see cref="FtdiUartManager"/>.
    /// </summary>
    /// <returns>A new <see cref="IFtdiDevice"/> proxy bound to this virtual bus.</returns>
    public IFtdiDevice CreateRouter() => new RoutingFakeFtdiDevice(_devicesBySerial);

    /// <summary>
    /// Thin <see cref="IFtdiDevice"/> proxy that binds to a specific <see cref="FakeEnOceanFtdiDevice"/>
    /// once <see cref="OpenBySerialNumber"/> or <see cref="OpenByIndex"/> is called.
    /// </summary>
    private sealed class RoutingFakeFtdiDevice : IFtdiDevice
    {
        private readonly ConcurrentDictionary<string, FakeEnOceanFtdiDevice> _devices;
        private FakeEnOceanFtdiDevice? _target;

        /// <summary>
        /// Initializes the router with the bus's serial-to-device dictionary.
        /// </summary>
        /// <param name="devices">Thread-safe dictionary mapping USB serial numbers to fake devices.</param>
        public RoutingFakeFtdiDevice(ConcurrentDictionary<string, FakeEnOceanFtdiDevice> devices)
        {
            // Keep a reference to the shared bus lookup table for late binding on Open*.
            _devices = devices;
        }

        /// <summary>Gets whether the bound target device is open (<c>?.</c> is null-conditional; <c>??</c> falls back to false).</summary>
        public bool IsOpen => _target?.IsOpen ?? false;

        /// <summary>
        /// Looks up the target fake dongle by serial number and delegates opening to it.
        /// </summary>
        /// <param name="serialNumber">Target FTDI USB serial number.</param>
        /// <returns><see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND"/> if unknown; otherwise the target's status.</returns>
        public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
        {
            // Look up the virtual dongle by serial number and bind _target before opening.
            if (!_devices.TryGetValue(serialNumber, out var dev))
                return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;
            _target = dev;
            return dev.OpenBySerialNumber(serialNumber);
        }

        /// <summary>
        /// Binds to the Nth device in the bus dictionary and delegates opening to it.
        /// </summary>
        /// <param name="index">Zero-based index into the registered device collection.</param>
        /// <returns><see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND"/> if out of range; otherwise the target's status.</returns>
        public FTDI.FT_STATUS OpenByIndex(uint index)
        {
            // Snapshot registered values and bind to the device at the requested zero-based index.
            var list = _devices.Values.ToList();
            if (index >= list.Count) return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;
            _target = list[(int)index];
            return _target.OpenByIndex(index);
        }

        /// <summary>Opens the fake device by location ID (forwarded to <see cref="OpenByIndex"/>).</summary>
        /// <param name="location">Simulated USB port location index.</param>
        /// <returns>The open status code.</returns>
        public FTDI.FT_STATUS OpenByLocation(uint location) => OpenByIndex(location);

        /// <summary>Closes the bound fake device if one has been opened.</summary>
        /// <returns>The target's close status, or <see cref="FTDI.FT_STATUS.FT_OK"/> when unbound.</returns>
        public FTDI.FT_STATUS Close() => _target?.Close() ?? FTDI.FT_STATUS.FT_OK;

        /// <summary>Forwards device reset to the bound target fake device.</summary>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS ResetDevice() => _target?.ResetDevice() ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Forwards buffer purge to the bound target fake device.</summary>
        /// <param name="mask">FTDI purge mask.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS Purge(uint mask) => _target?.Purge(mask) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Forwards baud-rate configuration to the bound target fake device.</summary>
        /// <param name="baudRate">Requested UART baud rate.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS SetBaudRate(uint baudRate) => _target?.SetBaudRate(baudRate) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Forwards UART data framing configuration to the bound target fake device.</summary>
        /// <param name="dataBits">Data bits per frame.</param>
        /// <param name="stopBits">Stop bits constant.</param>
        /// <param name="parity">Parity constant.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity) => _target?.SetDataCharacteristics(dataBits, stopBits, parity) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Forwards flow-control configuration to the bound target fake device.</summary>
        /// <param name="flowControl">Flow-control constant.</param>
        /// <param name="xon">XON byte.</param>
        /// <param name="xoff">XOFF byte.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff) => _target?.SetFlowControl(flowControl, xon, xoff) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Forwards read/write timeouts to the bound target fake device.</summary>
        /// <param name="readTimeout">Read timeout in milliseconds.</param>
        /// <param name="writeTimeout">Write timeout in milliseconds.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout) => _target?.SetTimeouts(readTimeout, writeTimeout) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Forwards USB latency timer configuration to the bound target fake device.</summary>
        /// <param name="latency">Latency timer in milliseconds.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS SetLatency(byte latency) => _target?.SetLatency(latency) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Reads the serial number from the bound target fake device.</summary>
        /// <param name="serialNumber">Receives the bound device's serial number, or empty string if unbound.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS GetSerialNumber(out string serialNumber)
        {
            // Return an empty string and FT_DEVICE_NOT_OPENED if no target dongle is bound yet.
            if (_target is null) { serialNumber = string.Empty; return FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED; }
            return _target.GetSerialNumber(out serialNumber);
        }

        /// <summary>Reads the USB product description from the bound target fake device.</summary>
        /// <param name="description">Receives the bound device's description, or empty string if unbound.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS GetDescription(out string description)
        {
            // Return an empty string and FT_DEVICE_NOT_OPENED if no target dongle is bound yet.
            if (_target is null) { description = string.Empty; return FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED; }
            return _target.GetDescription(out description);
        }

        /// <summary>Reads the FTDI chip model from the bound target fake device.</summary>
        /// <param name="deviceType">Updated with the bound device's chip type.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType)
        {
            // Fail cleanly if the router has not been opened yet.
            if (_target is null) return FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;
            return _target.GetDeviceType(ref deviceType);
        }

        /// <summary>Queries available RX bytes on the bound target fake device.</summary>
        /// <param name="rxQueue">Updated with unread byte count.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue) => _target?.GetRxBytesAvailable(ref rxQueue) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Queries pending TX bytes on the bound target fake device.</summary>
        /// <param name="txQueue">Updated with pending TX byte count.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue) => _target?.GetTxBytesWaiting(ref txQueue) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Reads incoming bytes from the bound target fake device.</summary>
        /// <param name="dataBuffer">Destination buffer.</param>
        /// <param name="numBytesToRead">Maximum bytes to read.</param>
        /// <param name="numBytesRead">Updated with actual bytes read.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead) => _target?.Read(dataBuffer, numBytesToRead, ref numBytesRead) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Writes outgoing bytes to the bound target fake device.</summary>
        /// <param name="dataBuffer">Source buffer.</param>
        /// <param name="numBytesToWrite">Byte count to write.</param>
        /// <param name="numBytesWritten">Updated with actual bytes written.</param>
        /// <returns>The target's status, or <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED"/> if unbound.</returns>
        public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten) => _target?.Write(dataBuffer, numBytesToWrite, ref numBytesWritten) ?? FTDI.FT_STATUS.FT_DEVICE_NOT_OPENED;

        /// <summary>Disposes the bound target fake device if one was opened.</summary>
        public void Dispose() => _target?.Dispose();
    }
}
