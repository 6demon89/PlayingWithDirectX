// ============================================================================
// File: ProtocolFramingMode.cs
// Role: Enumeration defining the five strategies used to split a continuous
//       serial byte stream into discrete packets (frames).
//       Think of serial communication as a continuous river of bytes without
//       natural pauses: this enum tells the parser whether packets are marked
//       by sync bytes + lengths, length prefixes, line delimiters (like CR+LF),
//       fixed byte sizes, or passed through raw.
// C# Keywords Used:
//   - public: Visible to framing codecs, stream parsers, and JSON serializers.
//   - enum: Value type representing a fixed set of named constants.
//   - [JsonConverter(typeof(JsonStringEnumConverter))]: Tells System.Text.Json
//     to read and write enum member names as strings (e.g., "SyncLengthCrc")
//     instead of raw integer numbers.
// ============================================================================

using System.Text.Json.Serialization;

namespace UARTLib.Protocols;

/// <summary>
/// Selects how raw serial bytes are split into discrete frames (packets).
/// </summary>
/// <remarks>
/// <c>[JsonConverter(typeof(JsonStringEnumConverter))]</c> allows JSON files to use readable strings
/// like <c>"SyncLengthCrc"</c> instead of integer enum numbers.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProtocolFramingMode
{
    /// <summary>Frame starts with sync byte(s) (e.g. 0x55), followed by a length/type header, optional header CRC, payload, and data CRC.</summary>
    SyncLengthCrc,

    /// <summary>Frame starts immediately with a header containing payload length (no leading sync byte).</summary>
    LengthPrefixed,

    /// <summary>Text or binary lines terminated by a delimiter sequence such as CR+LF ("0D0A").</summary>
    Delimiter,

    /// <summary>Every frame has the exact same fixed byte count.</summary>
    FixedLength,

    /// <summary>Each incoming USB read chunk is emitted directly as a frame without parsing boundaries.</summary>
    Raw
}
