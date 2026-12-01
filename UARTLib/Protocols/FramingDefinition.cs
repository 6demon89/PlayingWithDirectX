// ============================================================================
// File: FramingDefinition.cs
// Role: Blueprint describing the wire layout of a frame (sync bytes, header
//       length, length/type slices, header &amp; data checksums, or text delimiters).
//       Think of this like an envelope template: it tells both the sender
//       (ProtocolFrameCodec) how to wrap a message and the receiver
//       (ProtocolStreamParser) where to cut the incoming byte stream.
// C# Keywords Used:
//   - public: Visible across the library for JSON loading, encoding, and parsing.
//   - sealed: Prevents inheritance from this configuration class.
//   - byte? / FieldSliceDefinition? / ChecksumDefinition?: Nullable types
//     meaning those optional header fields or checksums may be omitted in JSON.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Describes the wire layout of frames so <see cref="ProtocolFrameCodec"/> and <see cref="ProtocolStreamParser"/>
/// can build outgoing frames and slice incoming byte streams.
/// </summary>
/// <remarks>
/// Maps to the <c>communication.framing</c> section in a <c>.protocol.json</c> file.
/// </remarks>
public sealed class FramingDefinition
{
    /// <summary>Overall framing strategy (SyncLengthCrc, LengthPrefixed, Delimiter, FixedLength, or Raw).</summary>
    /// <remarks>Defaults to <see cref="ProtocolFramingMode.SyncLengthCrc"/>.</remarks>
    public ProtocolFramingMode Mode { get; set; } = ProtocolFramingMode.SyncLengthCrc;

    /// <summary>Hex string of sync byte(s) marking the start of a frame (e.g. "55").</summary>
    /// <remarks>Used when <see cref="Mode"/> is <see cref="ProtocolFramingMode.SyncLengthCrc"/>.</remarks>
    public string SyncBytesHex { get; set; } = "55";

    /// <summary>Hex string of line/frame terminator bytes for Delimiter mode (e.g. "0D0A" for CR+LF).</summary>
    /// <remarks>Used when <see cref="Mode"/> is <see cref="ProtocolFramingMode.Delimiter"/>.</remarks>
    public string DelimiterHex { get; set; } = "0D0A";

    /// <summary>When <c>true</c>, delimiter bytes are removed from <c>ProtocolFrame.Data</c>.</summary>
    /// <remarks>The original unmodified bytes remain preserved in <see cref="ProtocolFrame.RawFrame"/>.</remarks>
    public bool StripDelimiter { get; set; } = true;

    /// <summary>Exact frame byte count used when <see cref="Mode"/> is <see cref="ProtocolFramingMode.FixedLength"/>.</summary>
    /// <remarks>Incoming bytes are accumulated until this exact count is reached.</remarks>
    public int FixedFrameLength { get; set; }

    /// <summary>Byte length of the header section (after sync bytes and before header checksum).</summary>
    /// <remarks>Defaults to <c>4</c> bytes (matching EnOcean ESP3 headers).</remarks>
    public int HeaderLength { get; set; } = 4;

    /// <summary>Slice inside the header storing the main payload length.</summary>
    /// <remarks>Optional for delimiter, fixed-length, or raw protocols.</remarks>
    public FieldSliceDefinition? DataLengthField { get; set; }

    /// <summary>Optional slice inside the header storing the secondary/optional payload length.</summary>
    /// <remarks>Used by protocols such as EnOcean ESP3 that carry separate optional metadata bytes.</remarks>
    public FieldSliceDefinition? OptionalLengthField { get; set; }

    /// <summary>Optional slice inside the header storing the packet type byte.</summary>
    /// <remarks>Defaults to packet type <c>0</c> when omitted.</remarks>
    public FieldSliceDefinition? PacketTypeField { get; set; }

    /// <summary>Checksum protecting the header bytes (optional).</summary>
    /// <remarks>Verified before allocating payload buffers so corrupt lengths are caught early.</remarks>
    public ChecksumDefinition? HeaderChecksum { get; set; }

    /// <summary>Checksum protecting the payload bytes (optional).</summary>
    /// <remarks>Verified at the end of a frame before emitting <see cref="ProtocolFrame"/>.</remarks>
    public ChecksumDefinition? DataChecksum { get; set; }

    /// <summary>When <c>true</c>, rejects frames where both Data and OptionalData are 0 bytes.</summary>
    /// <remarks>Helps prevent false-positive empty frames from serial line noise.</remarks>
    public bool RequireNonZeroPayload { get; set; } = true;

    /// <summary>When <c>true</c>, replays failed header bytes back into the parser queue to find a later sync byte.</summary>
    /// <remarks>Prevents skipping a real frame whose sync byte happened to appear inside a corrupted false header.</remarks>
    public bool ResyncOnHeaderChecksumError { get; set; } = true;

    /// <summary>Safety cap on total payload bytes to prevent malformed headers from allocating huge buffers.</summary>
    /// <remarks>Defaults to <c>65535</c> bytes.</remarks>
    public int MaxPayloadLength { get; set; } = 65535;

    /// <summary>Packet type byte value identifying command responses (e.g., 0x02 in EnOcean ESP3).</summary>
    /// <remarks>Checked when <see cref="ResponseMatchMode"/> is <see cref="ProtocolResponseMatchMode.PacketType"/>.</remarks>
    public byte? ResponsePacketType { get; set; } = 0x02;

    /// <summary>Strategy for identifying response frames (by PacketType or AnyPacket).</summary>
    /// <remarks>Defaults to <see cref="ProtocolResponseMatchMode.PacketType"/>.</remarks>
    public ProtocolResponseMatchMode ResponseMatchMode { get; set; } = ProtocolResponseMatchMode.PacketType;
}
