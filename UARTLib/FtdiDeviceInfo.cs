// ============================================================================
// File: FtdiDeviceInfo.cs
// Role in UART / EnOcean Hardware Layer:
//   Represents a snapshot "ID badge" for one FTDI USB dongle detected on the
//   system (its USB serial number, product description, FTDI silicon chip
//   family, USB VID/PID ID, port location, and driver open-state flags).
//
// C# Keywords Used Here:
//   - "public sealed record": Defines an immutable reference-type data model
//     with built-in value equality and concise positional constructor syntax;
//     "sealed" prevents subclassing.
//   - "uint": 32-bit unsigned integer (0..4,294,967,295).
//   - "=>": Expression-bodied computed property (IsOpen checks bit 0 of Flags).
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
