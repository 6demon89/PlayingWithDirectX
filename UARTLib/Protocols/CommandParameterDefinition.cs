// ============================================================================
// File: CommandParameterDefinition.cs
// Role: JSON metadata describing a single input parameter accepted by a
//       ProtocolCommandDefinition (name, target buffer, input type, expected
//       byte length, default value, and optional dropdown choices).
//       Think of it like a form-field specification on a command screen so the
//       UI knows what inputs to ask the user for before building raw bytes.
// C# Keywords Used:
//   - public: Visible to UI form generators and JSON deserializers.
//   - sealed: Prevents inheritance from this parameter metadata class.
//   - int? / List&lt;int&gt;? / string? / Dictionary&lt;string, string&gt;?: Nullable
//     properties because many constraints (like dropdown options) are optional.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Metadata describing one parameter of a <see cref="ProtocolCommandDefinition"/>.
/// </summary>
/// <remarks>
/// Stored in <see cref="ProtocolCommandDefinition.Parameters"/>.
/// </remarks>
public sealed class CommandParameterDefinition
{
    /// <summary>Parameter name shown in UI forms.</summary>
    /// <remarks>Identifies the parameter to users and input builders.</remarks>
    public string Name { get; set; } = string.Empty;

    /// <summary>Help text explaining valid values.</summary>
    /// <remarks>Shown as tooltip or hint text alongside the input control.</remarks>
    public string Description { get; set; } = string.Empty;

    /// <summary>Where the parameter bytes go ("data" or "optional").</summary>
    /// <remarks>Defaults to <c>"data"</c>.</remarks>
    public string Target { get; set; } = "data";

    /// <summary>Input type hint ("hex", "uint", "enum", "text", etc.).</summary>
    /// <remarks>Defaults to <c>"hex"</c>.</remarks>
    public string Type { get; set; } = "hex";

    /// <summary>Expected fixed byte length if applicable.</summary>
    /// <remarks>Null when variable length or constrained by <see cref="AllowedByteLengths"/> instead.</remarks>
    public int? ByteLength { get; set; }

    /// <summary>List of permitted byte lengths if multiple sizes are valid.</summary>
    /// <remarks>For example, commands accepting either 1-byte or 4-byte IDs.</remarks>
    public List<int>? AllowedByteLengths { get; set; }

    /// <summary>Optional default value string.</summary>
    /// <remarks>Pre-fills UI fields when present.</remarks>
    public string? DefaultValue { get; set; }

    /// <summary>Whether the parameter must be supplied by the user.</summary>
    /// <remarks>If <c>true</c>, callers should validate that a value is provided before sending.</remarks>
    public bool Required { get; set; }

    /// <summary>Optional dropdown choices mapping label/key to value.</summary>
    /// <remarks>Used when <see cref="Type"/> represents a selectable enumeration.</remarks>
    public Dictionary<string, string>? Options { get; set; }
}
