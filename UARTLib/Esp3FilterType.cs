// ============================================================================
// File: Esp3FilterType.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Esp3FilterType enum specifying which packet attribute a
//   hardware radio filter inspects inside CO_WR_FILTER_ADD / CO_WR_FILTER_DEL.
//
// Everyday Analogy:
//   In a busy building with hundreds of EnOcean sensors, you might want your
//   USB dongle to filter out noisy neighbors right inside its hardware chip.
//   Esp3FilterType chooses *what* to check on each incoming packet—the sender's
//   Device ID, the RORG message family, the signal strength (dBm), or the
//   Destination ID.
//
// C# Language Notes for Beginners:
//   - "public enum Esp3FilterType : byte": Stores the 1-byte filter criterion
//     code sent to the transceiver via CO_WR_FILTER_ADD / CO_WR_FILTER_DEL.
// ============================================================================

namespace UARTLib;

/// <summary>
/// EnOcean ESP3 Filter types for CO_WR_FILTER_ADD / CO_WR_FILTER_DEL.
/// </summary>
/// <remarks>
/// Passed to <see cref="Esp3CommandFactory.AddFilter"/> and
/// <see cref="Esp3CommandFactory.DeleteFilter"/> to choose which packet field is compared.
/// </remarks>
public enum Esp3FilterType : byte
{
    /// <summary>Filter matching the 4-byte sender radio ID.</summary>
    DeviceId = 0x00,
    /// <summary>Filter matching the RORG telegram type byte.</summary>
    Rorg = 0x01,
    /// <summary>Filter matching signal strength (RSSI dBm threshold).</summary>
    Dbm = 0x02,
    /// <summary>Filter matching the 4-byte destination radio ID.</summary>
    DestinationId = 0x03
}
