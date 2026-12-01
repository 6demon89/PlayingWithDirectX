// ============================================================================
// File: Esp3PacketType.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Esp3PacketType enum, listing the 1-byte packet type codes from
//   the EnOcean Serial Protocol 3 (ESP3) frame header.
//
// Everyday Analogy:
//   When a USB EnOcean dongle talks to your PC over UART, every message begins
//   with a shipping label saying what kind of box it is: "Wireless sensor data"
//   (RadioErp1 / RadioErp2), "Command from PC" (CommonCommand), "Reply from
//   dongle" (Response), or "Status alert" (Event). Esp3PacketType lists all of
//   those official label codes.
//
// C# Language Notes for Beginners:
//   - "public enum Esp3PacketType : byte": An enumeration whose underlying
//     storage type is a single 8-bit byte (0x00..0xFF) instead of the default
//     32-bit int, so enum values cast cleanly to and from raw UART bytes.
//   - "0x0A": Hexadecimal literal (10 in decimal) matching the ESP3 spec.
// ============================================================================

namespace UARTLib;

/// <summary>
/// EnOcean Serial Protocol 3 (ESP3) packet types.
/// </summary>
/// <remarks>
/// C# note: <c>: byte</c> means each named enum value is stored as a single 8-bit byte matching the ESP3 wire header.
/// </remarks>
public enum Esp3PacketType : byte
{
    /// <summary>Standard EnOcean Radio Protocol 1 (ERP1) wireless telegram.</summary>
    RadioErp1 = 0x01,
    /// <summary>Reply sent by the USB dongle after executing a command.</summary>
    Response = 0x02,
    /// <summary>Low-level sub-telegram radio diagnostic packet.</summary>
    RadioSubTel = 0x03,
    /// <summary>Unsolicited status notification emitted by the transceiver (e.g., reset ready, TX done).</summary>
    Event = 0x04,
    /// <summary>Command sent from the PC to configure or query the EnOcean dongle.</summary>
    CommonCommand = 0x05,
    /// <summary>Smart Acknowledge (bidirectional battery-powered sensor mailbox) command.</summary>
    SmartAckCommand = 0x06,
    /// <summary>Remote Management (ReMan) configuration packet sent over radio.</summary>
    RemoteManCommand = 0x07,
    /// <summary>Generic EnOcean radio message container.</summary>
    RadioMessage = 0x09,
    /// <summary>Modern EnOcean Radio Protocol 2 (ERP2) compact wireless telegram (used by 902/928 MHz &amp; TCM515).</summary>
    RadioErp2 = 0x0A,
    /// <summary>Configuration command packet.</summary>
    ConfigCommand = 0x0B,
    /// <summary>Acknowledgment confirming a command was accepted for processing.</summary>
    CommandAccepted = 0x0C,
    /// <summary>IEEE 802.15.4 radio packet.</summary>
    Radio802154 = 0x10,
    /// <summary>2.4 GHz command packet.</summary>
    Command24 = 0x11
}
