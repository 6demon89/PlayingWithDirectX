// ============================================================================
// File: FieldSliceDefinition.cs
// Role: Describes where an integer value lives inside a frame header: its
//       starting byte offset, byte count, and byte order (endianness).
//       Think of it like coordinates on a form ("start at box 0, read 2 boxes,
//       most-significant digit first") so the codec can read or write payload
//       lengths and packet types without hardcoding header byte positions.
// C# Keywords Used:
//   - public: Visible to codecs, parsers, and JSON serializers.
//   - sealed: Prevents inheritance from this lightweight config model.
//   - class: Reference type bound from JSON.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Locates an integer field inside a frame header by byte offset, byte length, and endianness (byte order).
/// </summary>
/// <remarks>
/// Used by <see cref="FramingDefinition"/> to locate data length, optional data length, and packet type fields.
/// </remarks>
public sealed class FieldSliceDefinition
{
    /// <summary>Zero-based byte offset from the start of the header.</summary>
    /// <remarks>Offset <c>0</c> is the first byte immediately after any sync bytes.</remarks>
    public int Offset { get; set; }

    /// <summary>Number of bytes occupied by the integer field (e.g., 1 or 2).</summary>
    /// <remarks>Defaults to <c>1</c> byte.</remarks>
    public int Length { get; set; } = 1;

    /// <summary>Byte order: "big" (most-significant byte first, network order) or "little" (least-significant byte first).</summary>
    /// <remarks>Defaults to <c>"big"</c>.</remarks>
    public string Endianness { get; set; } = "big";
}
