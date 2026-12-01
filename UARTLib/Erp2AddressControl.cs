// ============================================================================
// File: Erp2AddressControl.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Erp2AddressControl enum representing the 3-bit Address Control
//   field (bits 7..5) inside an EnOcean Radio Protocol 2 (ERP2) header byte.
//
// Everyday Analogy:
//   Modern ERP2 packets save radio airtime by letting sensors choose shorter or
//   longer address blocks—either a compact 3-byte sender ID, a standard 4-byte
//   sender ID, a 4-byte sender + 4-byte destination ID for targeted commands,
//   or an extended 6-byte ID. Erp2AddressControl names those 4 address layouts.
//
// C# Language Notes for Beginners:
//   - "public enum Erp2AddressControl : byte": Stored as a 1-byte integer,
//     representing the 3-bit value unpacked via "(header >> 5) & 0x07"
//     (in prose: shifting right 5 bits and masking 3 bits).
// ============================================================================

namespace UARTLib;

/// <summary>
/// ERP2 Address Control field (Header bits 7..5).
/// </summary>
/// <remarks>
/// Indicates the byte length of the Originator (sender) ID and whether a Destination ID is included.
/// </remarks>
public enum Erp2AddressControl : byte
{
    /// <summary>3-byte (24-bit) Originator ID, no Destination ID.</summary>
    Originator24Bit = 0x00,
    /// <summary>4-byte (32-bit) Originator ID, no Destination ID (broadcast).</summary>
    Originator32Bit = 0x01,
    /// <summary>4-byte (32-bit) Originator ID plus 4-byte (32-bit) Destination ID.</summary>
    Originator32BitDestination32Bit = 0x02,
    /// <summary>6-byte (48-bit) Originator ID, no Destination ID.</summary>
    Originator48Bit = 0x03
}
