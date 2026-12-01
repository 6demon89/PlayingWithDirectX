// ============================================================================
// File: IFtdiDevice.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the core IFtdiDevice interface over FTDI's FTD2XX_NET USB-to-UART
//   driver for a single serial channel. Think of it as a "universal USB
//   socket": production code plugs in FtdiDeviceAdapter (real hardware), while
//   unit tests plug in FakeEnOceanFtdiDevice or FakeAtFtdiDevice without
//   needing physical USB dongles attached.
//
// C# Keywords Used Here:
//   - "public interface IFtdiDevice : IDisposable": Defines a contract of
//     methods and properties that also requires Dispose() resource cleanup.
//   - "out" / "ref": Parameter modifiers allowing driver methods to output or
//     update caller-supplied variables (such as serialNumber or numBytesRead).
// ============================================================================

using FTD2XX_NET;

namespace UARTLib;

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

