// ============================================================================
// File: EnOceanRorg.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the EnOceanRorg enum listing all EnOcean Radio Organization (RORG)
//   byte codes that identify what family of wireless message arrived over the air.
//
// Everyday Analogy:
//   When a radio message arrives at your EnOcean USB dongle, the very first
//   byte is the RORG—like the color of an envelope telling the mailroom
//   "this is a simple wall-switch click (Rps = 0xF6)", "this is a 1-byte
//   door contact (OneBs = 0xD5)", "this is a 4-byte climate sensor (FourBs =
//   0xA5)", or "this is a variable-length smart plug command (Vld = 0xD2)".
//
// C# Language Notes for Beginners:
//   - "public enum EnOceanRorg : byte": Each named value maps directly to a
//     1-byte (0x00..0xFF) hex code on the radio wire, so casting "(byte)rorg"
//     or "(EnOceanRorg)b" converts immediately without a lookup table.
// ============================================================================

namespace UARTLib;

/// <summary>
/// EnOcean Radio Organization (RORG) identifiers for ERP1 (and mapped ERP2) telegrams.
/// </summary>
/// <remarks>
/// The RORG byte tells the receiver what kind of wireless message arrived (for example,
/// a simple rocker switch press, a 4-byte sensor reading, or a variable-length smart-plug command).
/// </remarks>
public enum EnOceanRorg : byte
{
    /// <summary>Unrecognized or unmapped RORG value.</summary>
    Unknown = 0x00,
    /// <summary>Encrypted Secure Telegram (SEC).</summary>
    Sec = 0x30,
    /// <summary>Secure Telegram with Encapsulation (SEC_ENCAPS).</summary>
    SecEncaps = 0x31,
    /// <summary>Secure Teach-In pairing telegram (SEC_TEACH_IN).</summary>
    SecTeachIn = 0x35,
    /// <summary>4-Byte Sensor telegram (4BS) used by temperature, humidity, CO2, and light sensors.</summary>
    FourBs = 0xA5,
    /// <summary>Addressed Data Telegram (ADT).</summary>
    Adt = 0xA6,
    /// <summary>Smart Ack Reclaim telegram.</summary>
    SmRec = 0xA7,
    /// <summary>Manufacturer-specific System Exchange (SYS_EX).</summary>
    SysEx = 0xC5,
    /// <summary>Smart Ack Learn Request.</summary>
    SmLrReq = 0xC6,
    /// <summary>Smart Ack Learn Answer.</summary>
    SmLrAns = 0xC7,
    /// <summary>Smart Ack Signal telegram.</summary>
    Signal = 0xD0,
    /// <summary>Manufacturer Specific Communication (MSC).</summary>
    Msc = 0xD1,
    /// <summary>Variable Length Data (VLD) telegram used by multi-sensors and actuators.</summary>
    Vld = 0xD2,
    /// <summary>Universal Teach-In (UTE) bidirectional pairing telegram.</summary>
    Ute = 0xD4,
    /// <summary>1-Byte Sensor telegram (1BS) used by simple door/window contact sensors.</summary>
    OneBs = 0xD5,
    /// <summary>Repeated Switch Communication (RPS) used by batteryless wall switches and window handles.</summary>
    Rps = 0xF6
}
