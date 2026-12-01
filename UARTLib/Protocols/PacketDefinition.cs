// ============================================================================
// File: PacketDefinition.cs
// Role: Declarative rule describing how to recognize a specific packet type
//       from incoming or outgoing wire frames, slice out its fields, and format
//       a human-readable summary line.
//       Think of it like a "mail sorter + label reader": Match checks whether
//       an envelope belongs to this category (e.g., "Version Response"), and
//       Fields + SummaryTemplate read out the contents in plain English.
// C# Keywords Used:
//   - public: Visible to ProtocolPacketDecoder and JSON deserializers.
//   - sealed: Prevents inheritance from this rule definition.
//   - int: Signed integer priority where higher numbers are evaluated first.
//   - new(): Initializes child condition and field list with safe defaults.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Declarative rule describing how to recognize a specific packet type and extract its fields.
/// </summary>
/// <remarks>
/// Evaluated in descending <see cref="Priority"/> order by <see cref="ProtocolPacketDecoder"/>.
/// </remarks>
public sealed class PacketDefinition
{
    /// <summary>Unique packet definition ID.</summary>
    /// <remarks>Assigned to <see cref="DecodedProtocolPacket.PacketDefinitionId"/> on match.</remarks>
    public string Id { get; set; } = string.Empty;

    /// <summary>Human-readable packet name.</summary>
    /// <remarks>Assigned to <see cref="DecodedProtocolPacket.PacketName"/> and available as <c>{PacketName}</c> in summary templates.</remarks>
    public string Name { get; set; } = string.Empty;

    /// <summary>Description of when this packet occurs.</summary>
    /// <remarks>Documents the purpose of this packet within the protocol.</remarks>
    public string Description { get; set; } = string.Empty;

    /// <summary>Traffic direction filter: "RX", "TX", or "Both".</summary>
    /// <remarks>Defaults to <c>"Both"</c> so the rule applies to both received and transmitted frames.</remarks>
    public string Direction { get; set; } = "Both";

    /// <summary>Matching precedence (higher priority definitions are tested first).</summary>
    /// <remarks>Specific rules (matching exact opcodes) should have higher priority than generic fallback rules.</remarks>
    public int Priority { get; set; }

    /// <summary>Conditions a frame must satisfy to be classified as this packet.</summary>
    /// <remarks>Checked via <see cref="ProtocolPacketDecoder.MatchesCondition"/>.</remarks>
    public PacketMatchCondition Match { get; set; } = new();

    /// <summary>Fields to extract from matching frames.</summary>
    /// <remarks>Each <see cref="PacketFieldDefinition"/> produces a <see cref="DecodedFieldValue"/> when in bounds.</remarks>
    public List<PacketFieldDefinition> Fields { get; set; } = new();

    /// <summary>Template string (using <c>{FieldName}</c> placeholders) to format a one-line summary.</summary>
    /// <remarks>If blank, <see cref="ProtocolPacketDecoder"/> generates a default <c>Name · Field=Value</c> summary.</remarks>
    public string SummaryTemplate { get; set; } = string.Empty;
}
