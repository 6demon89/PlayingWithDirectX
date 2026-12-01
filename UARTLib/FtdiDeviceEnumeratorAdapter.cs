// ============================================================================
// File: FtdiDeviceEnumeratorAdapter.cs
// Role in UART / EnOcean Hardware Layer:
//   The production implementation of IFtdiDeviceEnumerator that talks to the
//   real Windows FTDI D2XX driver. It triggers USB bus rescans and translates
//   raw FTD2XX_NET device-info structs into clean FtdiDeviceInfo records.
//
// C# Keywords Used Here:
//   - "public sealed class FtdiDeviceEnumeratorAdapter : IFtdiDeviceEnumerator":
//     Implements the enumerator interface and cannot be subclassed ("sealed").
//   - "ref uint count": Passes a variable by reference so the unmanaged/driver
//     call can write the discovered device count back into "count".
//   - "?? string.Empty": Null-coalescing fallback ensuring null strings from
//     the native driver become safe empty strings.
// ============================================================================

using FTD2XX_NET;

namespace UARTLib;

/// <summary>
/// Production enumerator wrapping FTD2XX_NET.FTDI device listing.
/// </summary>
/// <remarks>
/// Translates raw <see cref="FTDI.FT_DEVICE_INFO_NODE"/> arrays returned by the D2XX driver
/// into immutable <see cref="FtdiDeviceInfo"/> records.
/// </remarks>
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
