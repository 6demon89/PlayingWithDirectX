// ============================================================================
// File: PacketFieldDefinition.cs
// Role: Declarative recipe explaining how to slice, interpret, scale, and format
//       a single field from a packet buffer (such as a temperature reading,
//       firmware version, RSSI value, return code, or sender ID).
//       Think of it like a "field extractor spec": it tells ProtocolPacketDecoder
//       which buffer to read, which bytes/bits to slice, how to decode them
//       ("uint", "scaled", "ascii", "enum", etc.), and what unit or role to attach.
// C# Keywords Used:
//   - public: Visible to packet decoders and JSON deserializers.
//   - sealed: Prevents subclassing.
//   - int? / string?: Nullable properties for optional bit slicing, fixed
//     lengths, lookup tables, formats, and semantic roles.
//   - double: 64-bit floating-point type for linear Scale and Offset math.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Describes how to slice, decode, scale, and format a single field from a packet buffer.
/// </summary>
/// <remarks>
/// Processed by <see cref="ProtocolPacketDecoder.TryExtractField"/>.
/// </remarks>
public sealed class PacketFieldDefinition
{
    /// <summary>Field name used in decoded output and summary templates.</summary>
    /// <remarks>Populates <see cref="DecodedFieldValue.Name"/> and summary template placeholders.</remarks>
    public string Name { get; set; } = string.Empty;

    /// <summary>Source buffer: "data", "optional", or "raw".</summary>
    /// <remarks>Defaults to <c>"data"</c>.</remarks>
    public string Source { get; set; } = "data";

    /// <summary>Starting byte offset (negative values index from the end of the buffer).</summary>
    /// <remarks>For example, <c>-1</c> starts at the final byte of the selected buffer.</remarks>
    public int ByteOffset { get; set; }

    /// <summary>Number of bytes to read (null reads until the end minus <see cref="EndTrimBytes"/>).</summary>
    /// <remarks>Clamped automatically to the available remaining bytes in the buffer.</remarks>
    public int? ByteLength { get; set; }

    /// <summary>Number of trailing bytes to exclude when <see cref="ByteLength"/> is omitted.</summary>
    /// <remarks>Useful when a variable-length payload ends with a known fixed-size trailer.</remarks>
    public int EndTrimBytes { get; set; }

    /// <summary>Optional bit offset inside the sliced integer (0 = least-significant bit).</summary>
    /// <remarks>Used together with <see cref="BitLength"/> for bit-packed fields.</remarks>
    public int? BitOffset { get; set; }

    /// <summary>Optional bit width to mask out after shifting by <see cref="BitOffset"/>.</summary>
    /// <remarks>Clamped to <c>1..64</c> bits during extraction.</remarks>
    public int? BitLength { get; set; }

    /// <summary>Decoder type: "hex", "ascii", "utf8", "version4", "bool", "uint", "int", "scaled", "neg_dbm", or "enum".</summary>
    /// <remarks>Defaults to <c>"hex"</c>.</remarks>
    public string Encoding { get; set; } = "hex";

    /// <summary>Multi-byte order: "big" or "little".</summary>
    /// <remarks>Defaults to <c>"big"</c> (most-significant byte first).</remarks>
    public string Endianness { get; set; } = "big";

    /// <summary>Optional lookup table name in <see cref="ProtocolDefinition.Lookups"/>.</summary>
    /// <remarks>Translates numeric or hex codes into human-readable labels.</remarks>
    public string? LookupTable { get; set; }

    /// <summary>Multiplier applied when <see cref="Encoding"/> is "scaled".</summary>
    /// <remarks>Computes <c>raw * Scale + Offset</c>; defaults to <c>1.0</c>.</remarks>
    public double Scale { get; set; } = 1.0;

    /// <summary>Additive offset applied after <see cref="Scale"/> when <see cref="Encoding"/> is "scaled".</summary>
    /// <remarks>Defaults to <c>0.0</c>.</remarks>
    public double Offset { get; set; }

    /// <summary>.NET numeric format string (e.g., "F2", "X4").</summary>
    /// <remarks>Formatted with <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</remarks>
    public string? Format { get; set; }

    /// <summary>Engineering unit string (e.g., "dBm", "°C", "V").</summary>
    /// <remarks>Copied to <see cref="DecodedFieldValue.Unit"/>.</remarks>
    public string Unit { get; set; } = string.Empty;

    /// <summary>Semantic role hint ("returncode", "sender", "destination", "status", "rssi", "rorg").</summary>
    /// <remarks>Allows <see cref="ProtocolPacketDecoder"/> to promote key fields onto top-level <see cref="DecodedProtocolPacket"/> properties.</remarks>
    public string? Role { get; set; }

    /// <summary>Display text when a "bool" field is non-zero.</summary>
    /// <remarks>Defaults to <c>"True"</c>.</remarks>
    public string TrueLabel { get; set; } = "True";

    /// <summary>Display text when a "bool" field is zero.</summary>
    /// <remarks>Defaults to <c>"False"</c>.</remarks>
    public string FalseLabel { get; set; } = "False";

    /// <summary>If <c>true</c>, skips emitting the field when every byte in the slice equals 0xFF (sentinel for "not present").</summary>
    /// <remarks>Common in flash-memory or telemetry protocols where <c>0xFF</c> bytes mean an unused slot.</remarks>
    public bool IgnoreIfAllFF { get; set; }
}
