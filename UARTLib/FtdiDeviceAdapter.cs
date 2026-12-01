// ============================================================================
// File: FtdiDeviceAdapter.cs
// Role in UART / EnOcean Hardware Layer:
//   The production "plug adapter" that connects our IFtdiDevice interface to
//   the real FTD2XX_NET.FTDI USB driver object. Every open, baud-rate, read,
//   write, and close call passes straight through to the underlying FTDI
//   driver instance, and Dispose() ensures an open USB handle is closed cleanly.
//
// C# Keywords Used Here:
//   - "public sealed class FtdiDeviceAdapter : IFtdiDevice": Implements the
//     IFtdiDevice contract and prevents inheritance ("sealed").
//   - "private readonly FTDI _ftdi": Stores the wrapped driver object;
//     "readonly" ensures the reference cannot be swapped after construction.
//   - ": this(new FTDI())": Constructor chaining so the parameterless public
//     constructor delegates to the internal constructor below.
// ============================================================================

using FTD2XX_NET;

namespace UARTLib;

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
