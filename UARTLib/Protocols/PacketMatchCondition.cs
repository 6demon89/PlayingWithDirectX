// ============================================================================
// File: PacketMatchCondition.cs
// Role: Filter criteria checked against a parsed ProtocolFrame to decide if it
//       matches a PacketDefinition or a ProbeStepDefinition's expected reply.
//       Think of it like a checklist of constraints: packet type byte, minimum
//       or exact payload sizes, byte patterns at specific offsets, or a regex
//       for text-based AT replies. Every specified constraint must pass.
// C# Keywords Used:
//   - public: Visible to ProtocolPacketDecoder and JSON deserializers.
//   - sealed: Prevents inheritance from this condition model.
//   - byte? / int? / string?: Nullable value/reference types where null means
//     "do not filter on this constraint".
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Conditions checked against a <see cref="ProtocolFrame"/> to decide if it matches a packet or probe response.
/// </summary>
/// <remarks>
/// Evaluated by <see cref="ProtocolPacketDecoder.MatchesCondition"/>. Any property left <c>null</c> is ignored.
/// </remarks>
public sealed class PacketMatchCondition
{
    /// <summary>Required header <c>PacketType</c> byte, or null to match any type.</summary>
    /// <remarks>Compared against <see cref="ProtocolFrame.PacketType"/>.</remarks>
    public byte? PacketType { get; set; }

    /// <summary>Minimum allowed <c>Data.Length</c>.</summary>
    /// <remarks>Useful for variable-length packets that require at least a command/status byte.</remarks>
    public int? MinDataLength { get; set; }

    /// <summary>Maximum allowed <c>Data.Length</c>.</summary>
    /// <remarks>Frames with more primary payload bytes than this limit fail the match.</remarks>
    public int? MaxDataLength { get; set; }

    /// <summary>Exact required <c>Data.Length</c>.</summary>
    /// <remarks>Useful for fixed-size binary command replies.</remarks>
    public int? ExactDataLength { get; set; }

    /// <summary>Minimum allowed <c>OptionalData.Length</c>.</summary>
    /// <remarks>Checks the length of <see cref="ProtocolFrame.OptionalData"/>.</remarks>
    public int? MinOptionalLength { get; set; }

    /// <summary>Exact required <c>OptionalData.Length</c>.</summary>
    /// <remarks>Ensures optional metadata has an exact byte count when required.</remarks>
    public int? ExactOptionalLength { get; set; }

    /// <summary>Byte-pattern checks at specific offsets (with optional bitmasks).</summary>
    /// <remarks>Every <see cref="ByteMatchRule"/> in the list must pass.</remarks>
    public List<ByteMatchRule> MatchBytes { get; set; } = new();

    /// <summary>Optional regular expression matched against UTF-8 decoded <c>Data</c>.</summary>
    /// <remarks>Evaluated case-insensitively with invariant culture for text/AT protocols.</remarks>
    public string? TextRegex { get; set; }
}
