// ============================================================================
// File: FakeAtFtdiDevice.cs
// Role in UART / EnOcean Hardware Test Layer:
//   An in-memory fake IFtdiDevice that behaves like a classic text-based
//   AT-command serial modem instead of a binary EnOcean ESP3 dongle.
//   Think of it as a "virtual Hayes/AT modem": when tests send ASCII lines
//   like "AT\r\n", "ATI\r\n", "AT+VER\r\n", or "AT+RESET\r\n", it buffers
//   characters until "\r\n" arrives and replies with "OK\r\n" or the configured
//   info/version strings.
//
// C# Keywords Used Here:
//   - "internal sealed class FakeAtFtdiDevice : IFtdiDevice": Implements
//     IFtdiDevice for test assemblies only.
//   - "StringBuilder": Efficient mutable text buffer for assembling partial
//     UTF-8 chunks until a full "\r\n" line is received.
//   - "current[..idx]" / "current[(idx + 2)..]": C# range-slice syntax
//     splitting a string before and after the "\r\n" delimiter.
// ============================================================================

using System.Text;
using FTD2XX_NET;
using UARTLib;

namespace UARTLib.Tests;

/// <summary>
/// In-memory fake <see cref="IFtdiDevice"/> simulating a text-based AT-command serial device
/// (responding to <c>AT</c>, <c>ATI</c>, <c>AT+VER</c>, and <c>AT+RESET</c> terminated by CRLF).
/// Used to test the <c>generic-at-uart</c> JSON protocol profile and protocol hot-swapping.
/// </summary>
/// <remarks>
/// Buffers incoming UTF-8 bytes in a <see cref="StringBuilder"/> across partial writes and
/// enqueues UTF-8 CRLF-terminated replies into an internal RX queue.
/// </remarks>
internal sealed class FakeAtFtdiDevice : IFtdiDevice
{
    private readonly object _lock = new();
    private readonly Queue<byte> _rx = new();
    private readonly StringBuilder _txLine = new();
    private readonly string _serial;
    private readonly string _infoText;
    private readonly string _versionText;

    /// <summary>Whether this fake AT device is open.</summary>
    public bool IsOpen { get; private set; }
    /// <summary>Last baud rate configured on this fake AT device.</summary>
    public uint ConfiguredBaudRate { get; private set; }

    /// <summary>
    /// Initializes the fake AT device with its serial number, ATI info text, and AT+VER response.
    /// </summary>
    /// <param name="serial">Simulated USB serial number.</param>
    /// <param name="infoText">Text returned when the host sends <c>ATI</c>.</param>
    /// <param name="versionText">Text returned when the host sends <c>AT+VER</c>.</param>
    public FakeAtFtdiDevice(string serial, string infoText, string versionText)
    {
        // Save the identity and reply text fields for later Open/ATI/AT+VER commands.
        _serial = serial;
        _infoText = infoText;
        _versionText = versionText;
    }

    /// <summary>
    /// Simulates opening by matching serial number case-insensitively.
    /// </summary>
    /// <param name="serialNumber">Target FTDI USB serial number.</param>
    /// <returns><see cref="FTDI.FT_STATUS.FT_OK"/> on match; otherwise <see cref="FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND"/>.</returns>
    public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber)
    {
        // Reject mismatched serial numbers just like the real driver.
        if (!string.Equals(serialNumber, _serial, StringComparison.OrdinalIgnoreCase))
            return FTDI.FT_STATUS.FT_DEVICE_NOT_FOUND;
        IsOpen = true;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Simulates opening the fake AT device by driver index.</summary>
    /// <param name="index">Zero-based device index.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS OpenByIndex(uint index) { IsOpen = true; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>Simulates opening the fake AT device by USB hub location.</summary>
    /// <param name="location">USB location identifier.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS OpenByLocation(uint location) { IsOpen = true; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>Marks the simulated AT device closed.</summary>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS Close() { IsOpen = false; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>Simulates resetting the AT adapter.</summary>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS ResetDevice() => FTDI.FT_STATUS.FT_OK;

    /// <summary>Clears queued RX bytes if the <c>FT_PURGE_RX</c> bit is set in <paramref name="mask"/>.</summary>
    /// <param name="mask">FTDI purge bitmask.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS Purge(uint mask)
    {
        // Clear pending RX bytes only when RX purge was requested.
        if ((mask & FTDI.FT_PURGE.FT_PURGE_RX) != 0)
        {
            lock (_lock) _rx.Clear();
        }
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Records the requested UART baud rate.</summary>
    /// <param name="baudRate">Baud rate in bits per second.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS SetBaudRate(uint baudRate) { ConfiguredBaudRate = baudRate; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>Accepts UART data characteristics without altering fake behavior.</summary>
    /// <param name="dataBits">Data bits per byte.</param>
    /// <param name="stopBits">Stop bits constant.</param>
    /// <param name="parity">Parity constant.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity) => FTDI.FT_STATUS.FT_OK;

    /// <summary>Accepts flow-control settings without altering fake behavior.</summary>
    /// <param name="flowControl">Flow-control mode.</param>
    /// <param name="xon">XON byte.</param>
    /// <param name="xoff">XOFF byte.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff) => FTDI.FT_STATUS.FT_OK;

    /// <summary>Accepts read and write timeouts without altering fake behavior.</summary>
    /// <param name="readTimeout">Read timeout in milliseconds.</param>
    /// <param name="writeTimeout">Write timeout in milliseconds.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout) => FTDI.FT_STATUS.FT_OK;

    /// <summary>Accepts USB latency settings without altering fake behavior.</summary>
    /// <param name="latency">Latency timer in milliseconds.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS SetLatency(byte latency) => FTDI.FT_STATUS.FT_OK;

    /// <summary>Returns the configured serial number for this fake AT device.</summary>
    /// <param name="serialNumber">Receives the device serial number.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS GetSerialNumber(out string serialNumber) { serialNumber = _serial; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>Returns a fixed description identifying this fake device as an AT serial adapter.</summary>
    /// <param name="description">Receives <c>"FTDI AT Serial Adapter"</c>.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS GetDescription(out string description) { description = "FTDI AT Serial Adapter"; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>Reports a standard FT232R chip type via <paramref name="deviceType"/>.</summary>
    /// <param name="deviceType">Updated with <see cref="FTDI.FT_DEVICE.FT_DEVICE_232R"/>.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType) { deviceType = FTDI.FT_DEVICE.FT_DEVICE_232R; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>
    /// Reports how many UTF-8 response bytes are waiting in the RX queue.
    /// </summary>
    /// <param name="rxQueue">Updated with the number of unread response bytes.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue)
    {
        // Lock the RX queue while reading its current byte count.
        lock (_lock) rxQueue = (uint)_rx.Count;
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>Reports zero pending TX bytes because fake writes complete immediately.</summary>
    /// <param name="txQueue">Updated with <c>0</c>.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue) { txQueue = 0; return FTDI.FT_STATUS.FT_OK; }

    /// <summary>
    /// Reads buffered UTF-8 AT response bytes into <paramref name="dataBuffer"/>.
    /// </summary>
    /// <param name="dataBuffer">Destination buffer to fill.</param>
    /// <param name="numBytesToRead">Maximum number of bytes requested by the caller.</param>
    /// <param name="numBytesRead">Updated with the actual number of bytes copied.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead)
    {
        // Dequeue up to the smaller of requested bytes and available RX bytes.
        lock (_lock)
        {
            int count = (int)Math.Min(numBytesToRead, (uint)_rx.Count);
            for (int i = 0; i < count; i++)
                dataBuffer[i] = _rx.Dequeue();
            numBytesRead = (uint)count;
        }
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>
    /// Buffers incoming UTF-8 bytes, splits on <c>\r\n</c> line delimiters (<c>current[..idx]</c> is C#
    /// range slice syntax), and dispatches each complete AT command line.
    /// </summary>
    /// <param name="dataBuffer">Source buffer containing outgoing UTF-8 bytes.</param>
    /// <param name="numBytesToWrite">Number of bytes from <paramref name="dataBuffer"/> to process.</param>
    /// <param name="numBytesWritten">Updated with <paramref name="numBytesToWrite"/>.</param>
    /// <returns>Always returns <see cref="FTDI.FT_STATUS.FT_OK"/>.</returns>
    public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten)
    {
        // Decode the incoming bytes as UTF-8 text and append to the line assembly buffer.
        string chunk = Encoding.UTF8.GetString(dataBuffer, 0, numBytesToWrite);
        numBytesWritten = (uint)numBytesToWrite;
        _txLine.Append(chunk);

        // Extract and handle every complete CRLF-terminated AT command line.
        string current = _txLine.ToString();
        int idx;
        while ((idx = current.IndexOf("\r\n", StringComparison.Ordinal)) >= 0)
        {
            string cmd = current[..idx].Trim();
            current = current[(idx + 2)..];
            HandleAtCommand(cmd);
        }

        // Preserve any trailing partial line fragment until the next Write supplies "\r\n".
        _txLine.Clear();
        _txLine.Append(current);
        return FTDI.FT_STATUS.FT_OK;
    }

    /// <summary>
    /// Generates the simulated AT reply line using a C# <see langword="switch"/> expression.
    /// </summary>
    /// <param name="cmd">Trimmed AT command line without trailing CRLF.</param>
    private void HandleAtCommand(string cmd)
    {
        // Map known AT commands to CRLF-terminated responses and fall back to ERROR\r\n.
        string response = cmd.ToUpperInvariant() switch
        {
            "AT" => "OK\r\n",
            "ATI" => $"{_infoText}\r\n",
            "AT+VER" => $"{_versionText}\r\n",
            "AT+RESET" => "OK\r\n",
            _ => "ERROR\r\n"
        };

        // Encode the reply as UTF-8 and enqueue every byte into the RX buffer.
        byte[] bytes = Encoding.UTF8.GetBytes(response);
        lock (_lock)
        {
            foreach (byte b in bytes)
                _rx.Enqueue(b);
        }
    }

    /// <summary>Closes the simulated AT device handle.</summary>
    public void Dispose() => Close();
}
