// ============================================================================
// File: SmartAckCommandCode.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the SmartAckCommandCode enum listing the command codes (Data[0])
//   for EnOcean ESP3 Smart Acknowledge packets (PacketType 0x06).
//
// Everyday Analogy:
//   Low-power battery or solar sensors sleep most of the time, so they cannot
//   stay awake waiting for commands from your PC. Instead, your USB dongle can
//   act as a "post office mailbox" (postmaster): it holds outgoing messages
//   until the sleeping sensor wakes up and checks its mailbox. SmartAckCommandCode
//   lists the commands used to configure and manage that mailbox service.
//
// C# Language Notes for Beginners:
//   - "public enum SmartAckCommandCode : byte": Stores each Smart Ack command
//     identifier as a single 8-bit byte matching the ESP3 wire format.
// ============================================================================

namespace UARTLib;

/// <summary>
/// EnOcean ESP3 Smart Ack Command codes (PacketType = 0x06).
/// </summary>
/// <remarks>
/// Placed in <c>Data[0]</c> of <see cref="Esp3PacketType.SmartAckCommand"/> frames built by
/// <see cref="Esp3CommandFactory.CreateSmartAckCommand"/>.
/// </remarks>
public enum SmartAckCommandCode : byte
{
    /// <summary>Enable or disable Smart Ack learn mode.</summary>
    SaWrLearnMode = 0x01,
    /// <summary>Read current Smart Ack learn mode state.</summary>
    SaRdLearnMode = 0x02,
    /// <summary>Send confirmation for a Smart Ack learn request.</summary>
    SaWrLearnConfirm = 0x03,
    /// <summary>Issue a Smart Ack client learn request.</summary>
    SaWrClientLearnReq = 0x04,
    /// <summary>Reset Smart Ack mailbox state for a client.</summary>
    SaWrReset = 0x05,
    /// <summary>Read the list of learned Smart Ack clients.</summary>
    SaRdLearnedClients = 0x06,
    /// <summary>Configure Smart Ack reclaim count.</summary>
    SaWrReclaims = 0x07,
    /// <summary>Enable or disable Smart Ack postmaster mailbox role on the dongle.</summary>
    SaWrPostmaster = 0x08
}
