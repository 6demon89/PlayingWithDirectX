// ============================================================================
// File: ByteMatchRule.cs
// Role: Checks whether bytes at a specific offset inside a frame buffer match
//       an expected hex pattern (optionally masked by a bitmask).
//       Think of it like a "stencil test" over bytes: you pick a buffer
//       ("data", "optional", or "raw"), pick a starting offset (even negative to
//       count backward from the end), and verify `(actual &amp; mask) == (expected &amp; mask)`.
// C# Keywords Used:
//   - public: Visible to packet matchers and JSON deserializers.
//   - sealed: Prevents inheritance from this rule model.
//   - string?: Nullable MaskHex indicating an optional bitmask (defaults to 0xFF).
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Checks whether bytes at a specific offset match an expected hex pattern (optionally masked by bits).
/// </summary>
/// <remarks>
/// Evaluated by <see cref="ProtocolPacketDecoder.MatchesCondition"/>.
/// </remarks>
public sealed class ByteMatchRule
{
    /// <summary>Byte buffer to inspect: "data", "optional", or "raw".</summary>
    /// <remarks>Defaults to <c>"data"</c>.</remarks>
    public string Source { get; set; } = "data";

    /// <summary>Byte index (negative values count backward from the end of the buffer).</summary>
    /// <remarks>For example, <c>-1</c> selects the last byte in the buffer.</remarks>
    public int Offset { get; set; }

    /// <summary>Expected byte sequence in hex.</summary>
    /// <remarks>Defaults to <c>"00"</c>.</remarks>
    public string ValueHex { get; set; } = "00";

    /// <summary>Optional bitmask in hex (1 bits are compared, 0 bits are ignored; defaults to 0xFF per byte).</summary>
    /// <remarks>Allows matching specific flag bits inside a status byte while ignoring unrelated bits.</remarks>
    public string? MaskHex { get; set; }
}
