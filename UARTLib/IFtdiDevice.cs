// ============================================================================
// File: IFtdiDevice.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the hardware abstraction layer over FTDI's FTD2XX_NET USB-to-UART
//   driver. By putting interfaces (IFtdiDevice, IFtdiDeviceEnumerator) in front
//   of the real FTDI driver class, the rest of the library can open, configure,
//   read, write, and discover USB dongles cleanly—and unit tests can swap in
//   simulated devices without needing physical USB hardware plugged in.
// ============================================================================

using FTD2XX_NET;

namespace UARTLib;

/// <summary>
/// Metadata describing an enumerated FTDI USB device.
/// </summary>
/// <param name="SerialNumber">Unique USB serial number burned into the FTDI chip.</param>
/// <param name="Description">Human-readable product description from the USB descriptor.</param>
/// <param name="DeviceType">FTDI chip family enum (such as FT232R or X-Series).</param>
/// <param name="Id">Combined USB Vendor ID (VID) and Product ID (PID).</param>
/// <param name="LocId">Physical USB hub/port location identifier assigned by Windows.</param>
/// <param name="Flags">Driver status bitmask (bit 0 indicates whether the port is already open).</param>
/// <remarks>
/// C# note: <c>public sealed record</c> creates an immutable reference type meant for holding data.
/// <c>sealed</c> prevents other classes from inheriting from it.
/// </remarks>
public sealed record FtdiDeviceInfo(
    string SerialNumber,
    string Description,
    FTDI.FT_DEVICE DeviceType,
    uint Id,
    uint LocId,
    uint Flags)
{
    /// <summary>
    /// Gets a value indicating whether another process or handle currently has this FTDI port open.
    /// </summary>
    // C# note: "=>" defines a read-only computed property; "& 0x01" masks bit 0 of the Flags bitfield.
    public bool IsOpen => (Flags & 0x01) != 0;
}

/// <summary>
/// Abstraction over FTD2XX_NET.FTDI for a single FTDI USB UART channel.
/// </summary>
/// <remarks>
/// C# note: An <c>interface</c> defines a contract of methods and properties without implementation.
/// Inheriting <see cref="IDisposable"/> guarantees callers can close and release the USB handle via <c>Dispose()</c> or <c>using</c>.
/// </remarks>
public interface IFtdiDevice : IDisposable
{
    /// <summary>
    /// Gets a value indicating whether the FTDI USB serial handle is currently open.
    /// </summary>
    bool IsOpen { get; }

    /// <summary>
    /// Opens an FTDI device whose USB serial number matches <paramref name="serialNumber"/>.
    /// </summary>
    /// <param name="serialNumber">The target FTDI chip serial number.</param>
    /// <returns>An <c>FT_STATUS</c> code (<c>FT_OK</c> on success).</returns>
    FTDI.FT_STATUS OpenBySerialNumber(string serialNumber);

    /// <summary>
    /// Opens an FTDI device by its zero-based position in the driver's device table.
    /// </summary>
    /// <param name="index">Zero-based device index.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS OpenByIndex(uint index);

    /// <summary>
    /// Opens an FTDI device by its Windows USB port location ID.
    /// </summary>
    /// <param name="location">The USB bus/port location identifier.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS OpenByLocation(uint location);

    /// <summary>
    /// Closes the open FTDI device handle.
    /// </summary>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS Close();

    /// <summary>
    /// Sends a hardware reset command to the FTDI USB controller chip.
    /// </summary>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS ResetDevice();

    /// <summary>
    /// Clears unread receive (RX) and/or unsent transmit (TX) hardware buffers inside the FTDI chip.
    /// </summary>
    /// <param name="mask">Bitmask selecting RX purge, TX purge, or both.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS Purge(uint mask);

    /// <summary>
    /// Sets the serial communication speed (for example, 57600 bits per second for EnOcean ESP3).
    /// </summary>
    /// <param name="baudRate">Target UART baud rate in bits per second.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS SetBaudRate(uint baudRate);

    /// <summary>
    /// Configures the UART frame format (data bits per byte, stop bits, and parity check).
    /// </summary>
    /// <param name="dataBits">Number of data bits (typically 8).</param>
    /// <param name="stopBits">Stop bits constant from FTD2XX_NET (typically 1 stop bit).</param>
    /// <param name="parity">Parity mode constant from FTD2XX_NET (typically none).</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity);

    /// <summary>
    /// Configures hardware or software UART flow control (such as None or RTS/CTS).
    /// </summary>
    /// <param name="flowControl">Flow control constant from FTD2XX_NET.</param>
    /// <param name="xon">XON character used for software flow control.</param>
    /// <param name="xoff">XOFF character used for software flow control.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff);

    /// <summary>
    /// Sets how long blocking Read and Write calls wait before timing out.
    /// </summary>
    /// <param name="readTimeout">Read timeout in milliseconds.</param>
    /// <param name="writeTimeout">Write timeout in milliseconds.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout);

    /// <summary>
    /// Sets the FTDI USB bulk-transfer latency timer (lower values reduce packet delay).
    /// </summary>
    /// <param name="latency">Latency timer in milliseconds (for example, 2 ms).</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS SetLatency(byte latency);

    /// <summary>
    /// Reads the USB serial number string from the connected FTDI chip.
    /// </summary>
    /// <param name="serialNumber">Receives the device's serial number string (C# <c>out</c> parameter).</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS GetSerialNumber(out string serialNumber);

    /// <summary>
    /// Reads the USB product description string from the connected FTDI chip.
    /// </summary>
    /// <param name="description">Receives the product description string (C# <c>out</c> parameter).</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS GetDescription(out string description);

    /// <summary>
    /// Queries the specific FTDI chip hardware model (for example, FT232R or X-Series).
    /// </summary>
    /// <param name="deviceType">Updated by the driver with the chip model enum (C# <c>ref</c> parameter).</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType);

    /// <summary>
    /// Checks how many received bytes are currently waiting in the FTDI receive buffer.
    /// </summary>
    /// <param name="rxQueue">Updated with the number of unread bytes available.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue);

    /// <summary>
    /// Checks how many outgoing bytes are still waiting to be transmitted by the FTDI chip.
    /// </summary>
    /// <param name="txQueue">Updated with the number of queued transmit bytes.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue);

    /// <summary>
    /// Reads incoming bytes from the FTDI UART channel into <paramref name="dataBuffer"/>.
    /// </summary>
    /// <param name="dataBuffer">Destination byte array to fill with received bytes.</param>
    /// <param name="numBytesToRead">Maximum number of bytes to read.</param>
    /// <param name="numBytesRead">Updated with the actual count of bytes read.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead);

    /// <summary>
    /// Writes outgoing bytes from <paramref name="dataBuffer"/> to the FTDI UART channel.
    /// </summary>
    /// <param name="dataBuffer">Source byte array containing data to transmit.</param>
    /// <param name="numBytesToWrite">Number of bytes from the buffer to send.</param>
    /// <param name="numBytesWritten">Updated with the actual count of bytes transmitted.</param>
    /// <returns>An <c>FT_STATUS</c> code indicating success or failure.</returns>
    FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten);
}

/// <summary>
/// Abstraction for discovering connected FTDI USB devices.
/// </summary>
public interface IFtdiDeviceEnumerator
{
    /// <summary>
    /// Asks the Windows FTDI driver to rescan the USB bus for newly attached or removed devices.
    /// </summary>
    /// <returns>An <c>FT_STATUS</c> code indicating whether the rescan succeeded.</returns>
    FTDI.FT_STATUS Rescan();

    /// <summary>
    /// Returns metadata for all FTDI USB devices currently detected by the driver.
    /// </summary>
    /// <returns>A read-only list of <see cref="FtdiDeviceInfo"/> records.</returns>
    IReadOnlyList<FtdiDeviceInfo> GetDeviceList();
}

/// <summary>
/// Helper utilities for identifying FTDI chips used by EnOcean USB devices.
/// </summary>
public static class FtdiChipSupport
{
    /// <summary>
    /// Returns true for all FTDI USB-to-UART chip types used by EnOcean USB dongles and programmer boards
    /// (FT232R, FT230X/FT-X series, FT2232/2232H, FT232H, FT4232H, FT232BM/AM, and HP/HA variants).
    /// </summary>
    /// <param name="deviceType">The FTDI chip model reported by the driver.</param>
    /// <returns><c>true</c> if the chip type is known to be used by EnOcean hardware; otherwise <c>false</c>.</returns>
    // C# note: "deviceType switch { ... _ => false }" is a switch expression returning a bool directly;
    // the underscore "_" acts as the default catch-all arm.
    public static bool IsSupportedEnOceanFtdiChip(FTDI.FT_DEVICE deviceType) => deviceType switch
    {
        FTDI.FT_DEVICE.FT_DEVICE_232R => true,       // USB 300, USB 300U, USB 300C, USB 310, TCM 310
        FTDI.FT_DEVICE.FT_DEVICE_X_SERIES => true,   // USB 300DB, USB 400J, USB 500U, USB 515, TCM 515 (FT230X/FT231X)
        FTDI.FT_DEVICE.FT_DEVICE_2232 => true,       // Legacy dual-channel EnOcean boards
        FTDI.FT_DEVICE.FT_DEVICE_2232H => true,      // EOP 350, EDK 350, multi-channel dev kits
        FTDI.FT_DEVICE.FT_DEVICE_232H => true,       // High-speed single-channel UART dongles
        FTDI.FT_DEVICE.FT_DEVICE_4232H => true,      // Quad-channel test/gateway bridges
        FTDI.FT_DEVICE.FT_DEVICE_BM => true,         // Legacy FT232BM UART bridges
        FTDI.FT_DEVICE.FT_DEVICE_AM => true,         // Legacy FT232AM UART bridges
        FTDI.FT_DEVICE.FT_DEVICE_232HP => true,      // FT232HP USB-C PD UART bridges
        FTDI.FT_DEVICE.FT_DEVICE_2232HP => true,     // FT2232HP USB-C PD dual UART bridges
        FTDI.FT_DEVICE.FT_DEVICE_4232HP => true,     // FT4232HP USB-C PD quad UART bridges
        FTDI.FT_DEVICE.FT_DEVICE_233HP => true,      // FT233HP USB-C PD UART bridges
        FTDI.FT_DEVICE.FT_DEVICE_2233HP => true,     // FT2233HP USB-C PD dual UART bridges
        FTDI.FT_DEVICE.FT_DEVICE_4233HP => true,     // FT4233HP USB-C PD quad UART bridges
        FTDI.FT_DEVICE.FT_DEVICE_2232HA => true,     // FT2232HA dual UART bridges
        FTDI.FT_DEVICE.FT_DEVICE_4232HA => true,     // FT4232HA quad UART bridges
        _ => false
    };
}

/// <summary>
/// Production adapter wrapping FTD2XX_NET.FTDI.
/// </summary>
/// <remarks>
/// Implements <see cref="IFtdiDevice"/> by forwarding every call to an underlying <see cref="FTDI"/> driver object.
/// </remarks>
public sealed class FtdiDeviceAdapter : IFtdiDevice
{
    // Holds the real FTD2XX_NET driver instance; "readonly" ensures it cannot be replaced after construction.
    private readonly FTDI _ftdi;

    // Tracks whether Dispose() has already closed the handle so cleanup is safe to call multiple times.
    private bool _disposed;

    /// <summary>
    /// Initializes a new <see cref="FtdiDeviceAdapter"/> with a fresh <see cref="FTDI"/> driver instance.
    /// </summary>
    // C# note: ": this(new FTDI())" delegates to the internal constructor below.
    public FtdiDeviceAdapter() : this(new FTDI()) { }

    /// <summary>
    /// Initializes a new <see cref="FtdiDeviceAdapter"/> wrapping an existing <see cref="FTDI"/> instance.
    /// </summary>
    /// <param name="ftdi">The <see cref="FTDI"/> instance to wrap.</param>
    internal FtdiDeviceAdapter(FTDI ftdi)
    {
        // Guard against null: if ftdi is null, throw ArgumentNullException immediately.
        _ftdi = ftdi ?? throw new ArgumentNullException(nameof(ftdi));
    }

    /// <inheritdoc />
    public bool IsOpen => _ftdi.IsOpen;

    /// <inheritdoc />
    public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber) => _ftdi.OpenBySerialNumber(serialNumber);

    /// <inheritdoc />
    public FTDI.FT_STATUS OpenByIndex(uint index) => _ftdi.OpenByIndex(index);

    /// <inheritdoc />
    public FTDI.FT_STATUS OpenByLocation(uint location) => _ftdi.OpenByLocation(location);

    /// <inheritdoc />
    public FTDI.FT_STATUS Close() => _ftdi.Close();

    /// <inheritdoc />
    public FTDI.FT_STATUS ResetDevice() => _ftdi.ResetDevice();

    /// <inheritdoc />
    public FTDI.FT_STATUS Purge(uint mask) => _ftdi.Purge(mask);

    /// <inheritdoc />
    public FTDI.FT_STATUS SetBaudRate(uint baudRate) => _ftdi.SetBaudRate(baudRate);

    /// <inheritdoc />
    public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity) =>
        _ftdi.SetDataCharacteristics(dataBits, stopBits, parity);

    /// <inheritdoc />
    public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff) =>
        _ftdi.SetFlowControl(flowControl, xon, xoff);

    /// <inheritdoc />
    public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout) =>
        _ftdi.SetTimeouts(readTimeout, writeTimeout);

    /// <inheritdoc />
    public FTDI.FT_STATUS SetLatency(byte latency) => _ftdi.SetLatency(latency);

    /// <inheritdoc />
    public FTDI.FT_STATUS GetSerialNumber(out string serialNumber) => _ftdi.GetSerialNumber(out serialNumber);

    /// <inheritdoc />
    public FTDI.FT_STATUS GetDescription(out string description) => _ftdi.GetDescription(out description);

    /// <inheritdoc />
    public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType) => _ftdi.GetDeviceType(ref deviceType);

    /// <inheritdoc />
    public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue) => _ftdi.GetRxBytesAvailable(ref rxQueue);

    /// <inheritdoc />
    public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue) => _ftdi.GetTxBytesWaiting(ref txQueue);

    /// <inheritdoc />
    public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead) =>
        _ftdi.Read(dataBuffer, numBytesToRead, ref numBytesRead);

    /// <inheritdoc />
    public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten) =>
        _ftdi.Write(dataBuffer, numBytesToWrite, ref numBytesWritten);

    /// <summary>
    /// Closes the underlying FTDI USB handle if it is still open.
    /// </summary>
    public void Dispose()
    {
        // Idempotent guard: return early if already disposed.
        if (_disposed) return;
        _disposed = true;

        // Only close the FTDI port if it was successfully opened.
        if (_ftdi.IsOpen)
            _ftdi.Close();
    }
}

/// <summary>
/// Production enumerator wrapping FTD2XX_NET.FTDI device listing.
/// </summary>
public sealed class FtdiDeviceEnumeratorAdapter : IFtdiDeviceEnumerator
{
    /// <summary>
    /// Prompts the FTDI driver to rescan USB ports for attached hardware.
    /// </summary>
    /// <returns>An <c>FT_STATUS</c> code from the driver.</returns>
    public FTDI.FT_STATUS Rescan()
    {
        // Create a temporary FTDI helper object to issue the bus rescan command.
        var ftdi = new FTDI();
        return ftdi.Rescan();
    }

    /// <summary>
    /// Queries the FTDI driver for all connected FTDI USB devices and converts them to <see cref="FtdiDeviceInfo"/> records.
    /// </summary>
    /// <returns>A list of connected FTDI devices, or an empty list if none are present or the query fails.</returns>
    public IReadOnlyList<FtdiDeviceInfo> GetDeviceList()
    {
        var ftdi = new FTDI();

        // Step 1: Ask the driver how many FTDI devices are currently connected.
        uint count = 0;
        var status = ftdi.GetNumberOfDevices(ref count);
        if (status != FTDI.FT_STATUS.FT_OK || count == 0)
            return Array.Empty<FtdiDeviceInfo>();

        // Step 2: Allocate an array sized to hold all discovered device info nodes and populate it.
        var nodes = new FTDI.FT_DEVICE_INFO_NODE[count];
        status = ftdi.GetDeviceList(nodes);
        if (status != FTDI.FT_STATUS.FT_OK)
            return Array.Empty<FtdiDeviceInfo>();

        // Step 3: Convert each raw driver node into our immutable FtdiDeviceInfo record.
        var result = new List<FtdiDeviceInfo>((int)count);
        foreach (var node in nodes)
        {
            // Skip empty slots in case the driver returned fewer nodes than expected.
            if (node is null) continue;
            result.Add(new FtdiDeviceInfo(
                node.SerialNumber ?? string.Empty,
                node.Description ?? string.Empty,
                node.Type,
                node.ID,
                node.LocId,
                node.Flags));
        }

        return result;
    }
}

