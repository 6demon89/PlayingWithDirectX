// ============================================================================
// File: IFtdiDeviceEnumerator.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the hardware-discovery contract for scanning USB ports and listing
//   connected FTDI dongles. Think of it as the "reception desk directory":
//   production code uses FtdiDeviceEnumeratorAdapter to query Windows USB,
//   while unit tests plug in FakeFtdiDeviceEnumerator with virtual dongles.
//
// C# Keywords Used Here:
//   - "public interface": Defines a contract of methods without bodies so real
//     and fake implementations can be swapped via dependency injection.
//   - "IReadOnlyList<FtdiDeviceInfo>": A read-only indexed collection of
//     discovered device metadata records.
// ============================================================================

using FTD2XX_NET;

namespace UARTLib;

/// <summary>
/// Abstraction for discovering connected FTDI USB devices.
/// </summary>
/// <remarks>
/// Decouples device-discovery logic in <see cref="FtdiUartManager"/> and
/// <see cref="DeviceMonitorService"/> from direct calls to <c>FTD2XX_NET.FTDI</c>.
/// </remarks>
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
