// ============================================================================
// File: DecodedProtocolPacket.cs
// Role: High-level decoded summary object produced by ProtocolPacketDecoder from
//       a raw ProtocolFrame.
//       Think of ProtocolFrame as the "raw envelope + bytes", whereas
//       DecodedProtocolPacket is the "translated dossier": it tells the UI
//       which protocol and packet rule matched, extracted sensor/command fields,
//       sender/destination addresses, RSSI signal strength, return codes, and
//       a human-readable one-line summary.
// C# Keywords Used:
//   - public: Visible to UI packet monitors, sniffer logs, and tests.
//   - sealed: Prevents subclassing.
//   - init: Allows properties to be populated during object initialization and
//           keeps them immutable afterward.
//   - required: C# 11+ modifier forcing callers to assign `Frame` at object
//               creation time (`new DecodedProtocolPacket { Frame = ... }`).
//   - IReadOnlyList&lt;DecodedFieldValue&gt;: Read-only view of extracted fields.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Complete decoded representation of a received or transmitted <see cref="ProtocolFrame"/>,
/// combining protocol metadata, extracted fields, optional EnOcean radio info, and a summary line.
/// </summary>
/// <remarks>
/// Always retains the original unparsed <see cref="Frame"/> via a <c>required</c> property so
/// callers can inspect raw wire bytes alongside human-readable decoded fields.
/// </remarks>
public sealed class DecodedProtocolPacket
{
    /// <summary>Identifier of the <see cref="ProtocolDefinition"/> that decoded this frame.</summary>
    /// <remarks>Matches <see cref="ProtocolDefinition.Id"/>.</remarks>
    public string ProtocolId { get; init; } = string.Empty;

    /// <summary>Display name of the active protocol.</summary>
    /// <remarks>Matches <see cref="ProtocolDefinition.Name"/>.</remarks>
    public string ProtocolName { get; init; } = string.Empty;

    /// <summary>ID of the matched <see cref="PacketDefinition"/> (or "raw", "radio_erp1", "radio_erp2").</summary>
    /// <remarks>Identifies which rule or fallback path produced this decoded packet.</remarks>
    public string PacketDefinitionId { get; init; } = string.Empty;

    /// <summary>Human-readable name of the matched packet type.</summary>
    /// <remarks>Used as the main packet label in packet logs.</remarks>
    public string PacketName { get; init; } = string.Empty;

    /// <summary>Numeric packet type byte from the frame header.</summary>
    /// <remarks>Copied from <see cref="ProtocolFrame.PacketType"/>.</remarks>
    public byte PacketType { get; init; }

    /// <summary>Friendly name resolved for <see cref="PacketType"/>.</summary>
    /// <remarks>Resolved via <c>packetTypes</c> lookup table or <see cref="Esp3PacketType"/>.</remarks>
    public string PacketTypeName { get; init; } = string.Empty;

    /// <summary>Optional response return code byte (common in command replies).</summary>
    /// <remarks>Populated from a field with role <c>"returncode"</c> or inferred from <c>Data[0]</c> on response frames.</remarks>
    public byte? ReturnCode { get; init; }

    /// <summary>Human-readable label for <see cref="ReturnCode"/>.</summary>
    /// <remarks>Translated via the protocol's <c>returnCodes</c> lookup table when available.</remarks>
    public string? ReturnCodeName { get; init; }

    /// <summary>Radio organization (RORG) or packet type byte in hex (e.g., "0xA5").</summary>
    /// <remarks>Populated by EEP decoding for radio frames or formatted from <see cref="PacketType"/>.</remarks>
    public string RorgHex { get; init; } = string.Empty;

    /// <summary>Friendly name of the RORG or packet type.</summary>
    /// <remarks>Updated if an extracted field carries role <c>"rorg"</c>.</remarks>
    public string RorgName { get; init; } = string.Empty;

    /// <summary>Matched EnOcean EEP profile ID or packet definition ID.</summary>
    /// <remarks>For example, <c>"A5-02-05"</c> for an EEP temperature sensor telegram.</remarks>
    public string ProfileId { get; init; } = string.Empty;

    /// <summary>Human-readable title for the matched profile.</summary>
    /// <remarks>Provides descriptive profile context in UI displays.</remarks>
    public string ProfileTitle { get; init; } = string.Empty;

    /// <summary>Sender device address in hex (if present).</summary>
    /// <remarks>Populated from EEP telegram metadata or a field with role <c>"sender"</c>.</remarks>
    public string SenderHex { get; init; } = string.Empty;

    /// <summary>Destination address in hex ("FFFFFFFF" denotes broadcast).</summary>
    /// <remarks>Defaults to <c>"FFFFFFFF"</c> unless overridden by EEP metadata or a <c>"destination"</c> field.</remarks>
    public string DestinationHex { get; init; } = "FFFFFFFF";

    /// <summary>Protocol status byte (often the last byte of payload).</summary>
    /// <remarks>Populated from EEP metadata, a field with role <c>"status"</c>, or <c>Data[^1]</c>.</remarks>
    public byte StatusByte { get; init; }

    /// <summary>Received Signal Strength Indicator in dBm (negative integer), if available.</summary>
    /// <remarks>Populated from EEP metadata or a field with role <c>"rssi"</c>.</remarks>
    public int? RssiDbm { get; init; }

    /// <summary>True if the frame is an EnOcean teach-in (device pairing) telegram.</summary>
    /// <remarks>Set by <see cref="EepRegistry"/> when decoding radio teach-in packets.</remarks>
    public bool IsTeachIn { get; init; }

    /// <summary>Formatted one-line summary describing the packet.</summary>
    /// <remarks>Rendered from <see cref="PacketDefinition.SummaryTemplate"/> or generated from decoded fields.</remarks>
    public string Summary { get; init; } = string.Empty;

    /// <summary>Read-only list of individual decoded fields.</summary>
    /// <remarks>Contains one <see cref="DecodedFieldValue"/> entry per successfully extracted field.</remarks>
    public IReadOnlyList<DecodedFieldValue> Fields { get; init; } = Array.Empty<DecodedFieldValue>();

    /// <summary>
    /// Original unparsed frame.
    /// </summary>
    /// <remarks>
    /// The <c>required</c> modifier enforces at compile time that callers
    /// must set <c>Frame</c> in the object initializer (<c>new DecodedProtocolPacket { Frame = ... }</c>).
    /// </remarks>
    public required ProtocolFrame Frame { get; init; }
}
