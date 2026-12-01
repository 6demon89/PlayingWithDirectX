// ============================================================================
// File: SubProfileDefinition.cs
// Role: JSON data model for an optional protocol sub-profile (such as an EnOcean
//       Equipment Profile like "A5-02-05"), pairing a RORG byte and a sample
//       hex payload with field-extraction rules and a summary template.
//       Think of it like a "reference card" inside the protocol JSON used for
//       documenting or testing specialized sub-message layouts.
// C# Keywords Used:
//   - public: Visible to protocol loaders, tests, and JSON deserializers.
//   - sealed: Prevents inheritance from this data model.
//   - new(): Initializes the Fields list as an empty List&lt;PacketFieldDefinition&gt;.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Sub-profile definition (e.g., an EnOcean Equipment Profile) associating a RORG byte and sample payload with fields.
/// </summary>
/// <remarks>
/// Stored in <see cref="ProtocolDefinition.SubProfiles"/>.
/// </remarks>
public sealed class SubProfileDefinition
{
    /// <summary>Sub-profile identifier (e.g., "A5-02-05").</summary>
    /// <remarks>Uniquely names this sub-profile within the parent protocol definition.</remarks>
    public string ProfileId { get; set; } = string.Empty;

    /// <summary>RORG (radio telegram organization) byte in hex.</summary>
    /// <remarks>Identifies the radio telegram family associated with this sub-profile.</remarks>
    public string RorgHex { get; set; } = string.Empty;

    /// <summary>Human-readable sub-profile title.</summary>
    /// <remarks>Describes the sensor or actuator profile in plain English.</remarks>
    public string Title { get; set; } = string.Empty;

    /// <summary>Example payload hex bytes for documentation or testing.</summary>
    /// <remarks>Provides a known-good byte sequence to validate field extraction.</remarks>
    public string SamplePayloadHex { get; set; } = string.Empty;

    /// <summary>Field extraction rules for this sub-profile.</summary>
    /// <remarks>Uses the same <see cref="PacketFieldDefinition"/> schema as top-level packets.</remarks>
    public List<PacketFieldDefinition> Fields { get; set; } = new();

    /// <summary>One-line summary template for decoded sub-profile frames.</summary>
    /// <remarks>Formats extracted fields into a concise readable string.</remarks>
    public string SummaryTemplate { get; set; } = string.Empty;
}
