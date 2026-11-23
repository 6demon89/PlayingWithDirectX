using FTD2XX_NET;

namespace UARTLib;

/// <summary>
/// Metadata describing an enumerated FTDI USB device.
/// </summary>
public sealed record FtdiDeviceInfo(
    string SerialNumber,
    string Description,
    FTDI.FT_DEVICE DeviceType,
    uint Id,
    uint LocId,
    uint Flags)
{
    public bool IsOpen => (Flags & 0x01) != 0;
}

/// <summary>
/// Abstraction over FTD2XX_NET.FTDI for a single FTDI USB UART channel.
/// </summary>
public interface IFtdiDevice : IDisposable
{
    bool IsOpen { get; }
    FTDI.FT_STATUS OpenBySerialNumber(string serialNumber);
    FTDI.FT_STATUS OpenByIndex(uint index);
    FTDI.FT_STATUS OpenByLocation(uint location);
    FTDI.FT_STATUS Close();
    FTDI.FT_STATUS ResetDevice();
    FTDI.FT_STATUS Purge(uint mask);
    FTDI.FT_STATUS SetBaudRate(uint baudRate);
    FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity);
    FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff);
    FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout);
    FTDI.FT_STATUS SetLatency(byte latency);
    FTDI.FT_STATUS GetSerialNumber(out string serialNumber);
    FTDI.FT_STATUS GetDescription(out string description);
    FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType);
    FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue);
    FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue);
    FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead);
    FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten);
}

/// <summary>
/// Abstraction for discovering connected FTDI USB devices.
/// </summary>
public interface IFtdiDeviceEnumerator
{
    FTDI.FT_STATUS Rescan();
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
public sealed class FtdiDeviceAdapter : IFtdiDevice
{
    private readonly FTDI _ftdi;
    private bool _disposed;

    public FtdiDeviceAdapter() : this(new FTDI()) { }

    internal FtdiDeviceAdapter(FTDI ftdi)
    {
        _ftdi = ftdi ?? throw new ArgumentNullException(nameof(ftdi));
    }

    public bool IsOpen => _ftdi.IsOpen;

    public FTDI.FT_STATUS OpenBySerialNumber(string serialNumber) => _ftdi.OpenBySerialNumber(serialNumber);
    public FTDI.FT_STATUS OpenByIndex(uint index) => _ftdi.OpenByIndex(index);
    public FTDI.FT_STATUS OpenByLocation(uint location) => _ftdi.OpenByLocation(location);
    public FTDI.FT_STATUS Close() => _ftdi.Close();
    public FTDI.FT_STATUS ResetDevice() => _ftdi.ResetDevice();
    public FTDI.FT_STATUS Purge(uint mask) => _ftdi.Purge(mask);
    public FTDI.FT_STATUS SetBaudRate(uint baudRate) => _ftdi.SetBaudRate(baudRate);
    public FTDI.FT_STATUS SetDataCharacteristics(byte dataBits, byte stopBits, byte parity) =>
        _ftdi.SetDataCharacteristics(dataBits, stopBits, parity);
    public FTDI.FT_STATUS SetFlowControl(ushort flowControl, byte xon, byte xoff) =>
        _ftdi.SetFlowControl(flowControl, xon, xoff);
    public FTDI.FT_STATUS SetTimeouts(uint readTimeout, uint writeTimeout) =>
        _ftdi.SetTimeouts(readTimeout, writeTimeout);
    public FTDI.FT_STATUS SetLatency(byte latency) => _ftdi.SetLatency(latency);
    public FTDI.FT_STATUS GetSerialNumber(out string serialNumber) => _ftdi.GetSerialNumber(out serialNumber);
    public FTDI.FT_STATUS GetDescription(out string description) => _ftdi.GetDescription(out description);
    public FTDI.FT_STATUS GetDeviceType(ref FTDI.FT_DEVICE deviceType) => _ftdi.GetDeviceType(ref deviceType);
    public FTDI.FT_STATUS GetRxBytesAvailable(ref uint rxQueue) => _ftdi.GetRxBytesAvailable(ref rxQueue);
    public FTDI.FT_STATUS GetTxBytesWaiting(ref uint txQueue) => _ftdi.GetTxBytesWaiting(ref txQueue);
    public FTDI.FT_STATUS Read(byte[] dataBuffer, uint numBytesToRead, ref uint numBytesRead) =>
        _ftdi.Read(dataBuffer, numBytesToRead, ref numBytesRead);
    public FTDI.FT_STATUS Write(byte[] dataBuffer, int numBytesToWrite, ref uint numBytesWritten) =>
        _ftdi.Write(dataBuffer, numBytesToWrite, ref numBytesWritten);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ftdi.IsOpen)
            _ftdi.Close();
    }
}

/// <summary>
/// Production enumerator wrapping FTD2XX_NET.FTDI device listing.
/// </summary>
public sealed class FtdiDeviceEnumeratorAdapter : IFtdiDeviceEnumerator
{
    public FTDI.FT_STATUS Rescan()
    {
        var ftdi = new FTDI();
        return ftdi.Rescan();
    }

    public IReadOnlyList<FtdiDeviceInfo> GetDeviceList()
    {
        var ftdi = new FTDI();
        uint count = 0;
        var status = ftdi.GetNumberOfDevices(ref count);
        if (status != FTDI.FT_STATUS.FT_OK || count == 0)
            return Array.Empty<FtdiDeviceInfo>();

        var nodes = new FTDI.FT_DEVICE_INFO_NODE[count];
        status = ftdi.GetDeviceList(nodes);
        if (status != FTDI.FT_STATUS.FT_OK)
            return Array.Empty<FtdiDeviceInfo>();

        var result = new List<FtdiDeviceInfo>((int)count);
        foreach (var node in nodes)
        {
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

