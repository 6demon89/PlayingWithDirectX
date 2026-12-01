// ============================================================================
// File: ProtocolResponseMatchMode.cs
// Role: Enumeration determining how the stream parser recognizes an incoming
//       frame as a reply to a pending command.
//       Think of this as deciding whether to flag a message as "a reply" only
//       when it wears a specific "Response" badge (PacketType) or whether any
//       incoming line counts as a reply (typical for text/AT modems).
// C# Keywords Used:
//   - public: Visible to parsers and JSON serializers.
//   - enum: Named constant set representing matching strategies.
//   - [JsonConverter(typeof(JsonStringEnumConverter))]: Serializes and
//     deserializes enum names as readable JSON strings.
// ============================================================================

using System.Text.Json.Serialization;

namespace UARTLib.Protocols;

/// <summary>
/// Determines how the sniffer recognizes an incoming frame as a response to a pending command.
/// </summary>
/// <remarks>
/// Used by <see cref="ProtocolStreamParser"/> when setting <see cref="ProtocolFrame.IsResponse"/>.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProtocolResponseMatchMode
{
    /// <summary>Only frames whose <c>PacketType</c> equals <see cref="FramingDefinition.ResponsePacketType"/> count as responses.</summary>
    PacketType,

    /// <summary>Any parsed frame (common in AT/text protocols without binary packet type IDs) can satisfy a command wait.</summary>
    AnyPacket
}
