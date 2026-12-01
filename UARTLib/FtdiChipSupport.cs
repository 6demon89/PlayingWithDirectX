// ============================================================================
// File: FtdiChipSupport.cs
// Role in UART / EnOcean Hardware Layer:
//   A lookup helper that checks whether a detected FTDI silicon chip family
//   (such as FT232R, FT230X/X-Series, or FT2232H) is one of the USB-to-UART
//   chips known to be used by EnOcean USB dongles and programmer boards.
//   Think of it as a "compatibility whitelist" checked during hardware scan.
//
// C# Keywords Used Here:
//   - "public static class": Stateless utility class holding helper methods
//     called directly on the type name (no "new" needed).
//   - "switch { ... _ => false }": Modern C# switch expression that returns a
//     boolean directly; "_" is the default fallback arm for any other chip.
// ============================================================================

using FTD2XX_NET;

namespace UARTLib;

/// <summary>
/// Helper utilities for identifying FTDI chips used by EnOcean USB devices.
/// </summary>
/// <remarks>
/// Used during USB device enumeration and probing to filter out unrelated USB hardware
/// before attempting EnOcean ESP3 serial communication.
/// </remarks>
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
