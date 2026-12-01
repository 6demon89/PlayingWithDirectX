// ============================================================================
// File: ProtocolFrameCodec.cs
// Role: Outgoing wire-frame encoder for the JSON-driven protocol engine.
//       Think of ProtocolFrameCodec like a "shipping &amp; packaging machine":
//       given a PacketType, payload bytes, or a high-level ProtocolCommandDefinition,
//       it wraps the data in sync bytes, header length/type fields, delimiters,
//       and checksums/CRCs so the resulting byte[] is ready to transmit over UART.
// C# Keywords Used:
//   - public: Visible to UART managers, probe runners, and unit tests.
//   - internal: Visible to sibling classes in UARTLib (e.g., ProtocolStreamParser
//               calling ReadIntField) but hidden outside the assembly.
//   - sealed: Prevents inheritance from this codec class.
//   - readonly: Fields assigned once in the constructor and never reassigned.
//   - ReadOnlySpan&lt;byte&gt; / Span&lt;byte&gt;: Zero-copy memory views over byte slices,
//     avoiding temporary heap allocations while assembling headers and payloads.
//   - Tuple return `(ProtocolFrame Frame, byte[] WireBytes)`: Returns both the
//     logical frame metadata and the raw wire bytes together without a wrapper class.
// ============================================================================

using System.Text;

namespace UARTLib.Protocols;

/// <summary>
/// Encodes outgoing frames and protocol commands according to <see cref="ProtocolDefinition"/>.
/// Supports header-based binary frames (with sync bytes and CRCs), delimited text lines,
/// fixed-length blocks, and raw passthrough.
/// </summary>
/// <remarks>
/// Pre-parses sync and delimiter hex strings in its constructor so every subsequent
/// frame encoding call avoids repeated hex parsing.
/// </remarks>
public sealed class ProtocolFrameCodec
{
    // Private readonly fields hold the active protocol rules and pre-parsed byte sequences
    // so we don't re-parse hex strings on every single packet transmission.
    private readonly ProtocolDefinition _definition;
    private readonly FramingDefinition _framing;
    private readonly byte[] _syncBytes;
    private readonly byte[] _delimiterBytes;

    /// <summary>
    /// Creates a frame encoder bound to <paramref name="definition"/>.
    /// </summary>
    /// <remarks>
    /// Validates <paramref name="definition"/> and pre-decodes <see cref="FramingDefinition.SyncBytesHex"/>
    /// and <see cref="FramingDefinition.DelimiterHex"/> into raw byte arrays.
    /// </remarks>
    /// <param name="definition">Protocol definition supplying framing rules and sync/delimiter bytes.</param>
    public ProtocolFrameCodec(ProtocolDefinition definition)
    {
        // Guard against null definition and extract framing rules + pre-parsed byte markers.
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _framing = _definition.Communication.Framing;
        _syncBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(_framing.SyncBytesHex);
        _delimiterBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(_framing.DelimiterHex);
    }

    /// <summary>
    /// Encodes a packet type, main payload, and optional payload into wire-ready bytes
    /// according to the active <see cref="ProtocolFramingMode"/>.
    /// </summary>
    /// <remarks>
    /// Dispatches to header-based framing, delimiter termination, zero-padded fixed-length blocks,
    /// or raw concatenation depending on <see cref="FramingDefinition.Mode"/>.
    /// </remarks>
    /// <param name="packetType">Packet type byte (used in header-based modes).</param>
    /// <param name="data">Primary payload bytes as a zero-copy <c>ReadOnlySpan&lt;byte&gt;</c>.</param>
    /// <param name="optionalData">Optional secondary payload bytes (defaults to empty).</param>
    /// <returns>Complete wire-ready byte array.</returns>
    public byte[] EncodeFrame(byte packetType, ReadOnlySpan<byte> data, ReadOnlySpan<byte> optionalData = default)
    {
        // Choose the wire packaging format matching the active protocol's framing mode.
        switch (_framing.Mode)
        {
            case ProtocolFramingMode.SyncLengthCrc:
            case ProtocolFramingMode.LengthPrefixed:
                // Both modes construct a structured header with lengths and optional CRCs.
                return EncodeHeaderBasedFrame(packetType, data, optionalData);

            case ProtocolFramingMode.Delimiter:
            {
                // Concatenate data + optionalData + delimiter bytes (e.g., CR+LF "0D0A").
                var frame = new byte[data.Length + optionalData.Length + _delimiterBytes.Length];
                data.CopyTo(frame);
                optionalData.CopyTo(frame.AsSpan(data.Length));
                _delimiterBytes.CopyTo(frame.AsSpan(data.Length + optionalData.Length));
                return frame;
            }

            case ProtocolFramingMode.FixedLength:
            {
                // Allocate at least FixedFrameLength bytes; shorter payloads are zero-padded at the tail.
                int total = Math.Max(_framing.FixedFrameLength, data.Length);
                var frame = new byte[total];
                data.Slice(0, Math.Min(data.Length, total)).CopyTo(frame);
                return frame;
            }

            case ProtocolFramingMode.Raw:
            default:
            {
                // Raw mode sends data + optionalData as-is with no framing wrapper.
                var frame = new byte[data.Length + optionalData.Length];
                data.CopyTo(frame);
                optionalData.CopyTo(frame.AsSpan(data.Length));
                return frame;
            }
        }
    }

    /// <summary>
    /// Encodes a plain UTF-8 text command, appending the protocol delimiter when in <c>Delimiter</c> mode.
    /// </summary>
    /// <remarks>
    /// Used primarily by ASCII/AT command protocols where commands are sent as readable text lines.
    /// </remarks>
    /// <param name="text">Text command (e.g., "ATI").</param>
    /// <returns>Wire-ready UTF-8 bytes (with delimiter if applicable).</returns>
    public byte[] EncodeTextFrame(string text)
    {
        // Reject null text strings before converting to UTF-8 bytes.
        ArgumentNullException.ThrowIfNull(text);
        byte[] payload = Encoding.UTF8.GetBytes(text);

        // Append CR/LF (or configured delimiter) automatically when the protocol uses delimiter framing.
        if (_framing.Mode == ProtocolFramingMode.Delimiter)
            return EncodeFrame(0, payload);
        return payload;
    }

    /// <summary>
    /// Builds both a logical <see cref="ProtocolFrame"/> and its encoded wire bytes from a
    /// <see cref="ProtocolCommandDefinition"/> and optional caller-supplied parameter/optional byte arrays.
    /// </summary>
    /// <remarks>
    /// Returns a C# value tuple <c>(ProtocolFrame Frame, byte[] WireBytes)</c>.
    /// Supports three command styles: text commands, verbatim raw hex templates, and structured binary commands.
    /// </remarks>
    /// <param name="command">Command definition from the protocol JSON.</param>
    /// <param name="parameters">Optional parameter bytes overriding <c>DefaultParametersHex</c>.</param>
    /// <param name="optionalData">Optional secondary bytes overriding <c>DefaultOptionalDataHex</c>.</param>
    /// <returns>A tuple containing the logical frame and the exact wire bytes to transmit.</returns>
    public (ProtocolFrame Frame, byte[] WireBytes) BuildCommand(
        ProtocolCommandDefinition command,
        byte[]? parameters = null,
        byte[]? optionalData = null)
    {
        // Guard against null command definitions.
        ArgumentNullException.ThrowIfNull(command);

        // Path 1: Text/AT command (append any ASCII parameter text to the base command string).
        if (!string.IsNullOrWhiteSpace(command.TextCommand))
        {
            string text = command.TextCommand;
            // Pattern matching "is { Length: > 0 }" safely checks non-null and non-empty in one expression.
            if (parameters is { Length: > 0 })
            {
                string extra = Encoding.ASCII.GetString(parameters).Trim();
                if (!string.IsNullOrEmpty(extra))
                    text = $"{text}{extra}";
            }

            byte[] textBytes = Encoding.UTF8.GetBytes(text);
            byte[] wire = EncodeTextFrame(text);
            var frame = new ProtocolFrame
            {
                ProtocolId = _definition.Id,
                PacketType = command.PacketType,
                Data = textBytes,
                OptionalData = Array.Empty<byte>(),
                RawFrame = wire
            };
            return (frame, wire);
        }

        // Path 2: Pre-built raw hex template (sent verbatim without adding headers or CRCs).
        if (!string.IsNullOrWhiteSpace(command.RawTemplateHex))
        {
            byte[] raw = ProtocolDefinitionLoader.ParseHexOrEmpty(command.RawTemplateHex);
            var frame = new ProtocolFrame
            {
                ProtocolId = _definition.Id,
                PacketType = command.PacketType,
                Data = raw,
                OptionalData = Array.Empty<byte>(),
                RawFrame = raw
            };
            return (frame, raw);
        }

        // Path 3: Structured binary command = [CommandCodeHex] + [Parameters], then framed with header & CRCs.
        byte[] codeBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(command.CommandCodeHex);
        // "??" falls back to the command's JSON defaults when the caller passed null.
        byte[] effectiveParams = parameters ?? ProtocolDefinitionLoader.ParseHexOrEmpty(command.DefaultParametersHex);
        byte[] effectiveOpt = optionalData ?? ProtocolDefinitionLoader.ParseHexOrEmpty(command.DefaultOptionalDataHex);

        // Combine command opcode and parameter bytes into a single Data buffer.
        var data = new byte[codeBytes.Length + effectiveParams.Length];
        if (codeBytes.Length > 0)
            Buffer.BlockCopy(codeBytes, 0, data, 0, codeBytes.Length);
        if (effectiveParams.Length > 0)
            Buffer.BlockCopy(effectiveParams, 0, data, codeBytes.Length, effectiveParams.Length);

        // Frame the combined payload and package the result with a matching logical ProtocolFrame.
        byte[] encoded = EncodeFrame(command.PacketType, data, effectiveOpt);
        var protoFrame = new ProtocolFrame
        {
            ProtocolId = _definition.Id,
            PacketType = command.PacketType,
            Data = data,
            OptionalData = effectiveOpt,
            RawFrame = encoded
        };
        return (protoFrame, encoded);
    }

    /// <summary>
    /// Assembles a binary frame containing optional sync bytes, a header with encoded lengths/type,
    /// an optional header checksum, main/optional payloads, and an optional data checksum.
    /// </summary>
    /// <remarks>
    /// Allocates the exact output buffer once using precomputed section lengths and writes each section via spans.
    /// </remarks>
    /// <param name="packetType">Packet type byte written into <c>PacketTypeField</c>.</param>
    /// <param name="data">Primary payload bytes.</param>
    /// <param name="optionalData">Secondary payload bytes.</param>
    /// <returns>Complete binary wire frame.</returns>
    private byte[] EncodeHeaderBasedFrame(byte packetType, ReadOnlySpan<byte> data, ReadOnlySpan<byte> optionalData)
    {
        // Guard clause: enforce protocol rule forbidding zero-length frames when RequireNonZeroPayload is true.
        if (_framing.RequireNonZeroPayload && data.Length == 0 && optionalData.Length == 0)
            throw new ArgumentException("Frame must contain at least one data or optional data byte.");

        // Compute exact byte sizes of each section so we can allocate the final array once.
        int syncLen = _framing.Mode == ProtocolFramingMode.SyncLengthCrc ? _syncBytes.Length : 0;
        int headerLen = _framing.HeaderLength;
        int headerCrcLen = ChecksumEngine.GetChecksumByteLength(_framing.HeaderChecksum);
        int dataCrcLen = ChecksumEngine.GetChecksumByteLength(_framing.DataChecksum);

        int totalLen = syncLen + headerLen + headerCrcLen + data.Length + optionalData.Length + dataCrcLen;
        var frame = new byte[totalLen];

        // 1. Copy leading sync byte(s) (e.g., 0x55 for EnOcean ESP3).
        if (syncLen > 0)
            _syncBytes.CopyTo(frame);

        // 2. Write DataLength, OptionalLength, and PacketType into their configured header byte slices.
        var headerSpan = frame.AsSpan(syncLen, headerLen);
        if (_framing.DataLengthField is not null)
            WriteIntField(headerSpan, _framing.DataLengthField, data.Length);
        if (_framing.OptionalLengthField is not null)
            WriteIntField(headerSpan, _framing.OptionalLengthField, optionalData.Length);
        if (_framing.PacketTypeField is not null)
            WriteIntField(headerSpan, _framing.PacketTypeField, packetType);

        // 3. Compute and append the header checksum immediately after the header if configured.
        if (headerCrcLen > 0)
        {
            byte[] hCrc = ChecksumEngine.Compute(_framing.HeaderChecksum, headerSpan);
            hCrc.CopyTo(frame.AsSpan(syncLen + headerLen, headerCrcLen));
        }

        // 4. Copy main Data and OptionalData right after the header (and header CRC).
        int payloadOffset = syncLen + headerLen + headerCrcLen;
        if (data.Length > 0)
            data.CopyTo(frame.AsSpan(payloadOffset, data.Length));
        if (optionalData.Length > 0)
            optionalData.CopyTo(frame.AsSpan(payloadOffset + data.Length, optionalData.Length));

        // 5. Compute and append the trailing payload checksum if configured.
        if (dataCrcLen > 0)
        {
            // For SyncLengthCrc (ESP3), CRC8D covers Data + OptionalData; for LengthPrefixed without separate header CRC, cover Header + Data + OptionalData if headerChecksum is None.
            ReadOnlySpan<byte> crcInput = headerCrcLen == 0 && _framing.Mode == ProtocolFramingMode.LengthPrefixed
                ? frame.AsSpan(syncLen, headerLen + data.Length + optionalData.Length)
                : frame.AsSpan(payloadOffset, data.Length + optionalData.Length);
            byte[] dCrc = ChecksumEngine.Compute(_framing.DataChecksum, crcInput);
            dCrc.CopyTo(frame.AsSpan(payloadOffset + data.Length + optionalData.Length, dataCrcLen));
        }

        return frame;
    }

    /// <summary>
    /// Writes an integer <paramref name="value"/> into <paramref name="target"/> at the offset, byte width,
    /// and endianness specified by <paramref name="field"/>.
    /// </summary>
    /// <remarks>
    /// Supports both big-endian (network order) and little-endian byte layouts.
    /// </remarks>
    /// <param name="target">Writable <c>Span&lt;byte&gt;</c> covering the header bytes.</param>
    /// <param name="field">Header slice definition.</param>
    /// <param name="value">Integer value to encode.</param>
    internal static void WriteIntField(Span<byte> target, FieldSliceDefinition field, int value)
    {
        // Determine byte order once before iterating across the slice bytes.
        bool little = string.Equals(field.Endianness, "little", StringComparison.OrdinalIgnoreCase);

        // Extract one byte at a time by shifting right by multiples of 8 bits and masking with 0xFF.
        for (int i = 0; i < field.Length; i++)
        {
            int shift = little ? (i * 8) : ((field.Length - 1 - i) * 8);
            target[field.Offset + i] = (byte)((value >> shift) & 0xFF);
        }
    }

    /// <summary>
    /// Reads an unsigned integer from <paramref name="source"/> at the offset, byte width,
    /// and endianness specified by <paramref name="field"/>.
    /// </summary>
    /// <remarks>
    /// Shared by <see cref="ProtocolStreamParser"/> when extracting header lengths and packet types.
    /// </remarks>
    /// <param name="source">Read-only byte span covering the header bytes.</param>
    /// <param name="field">Header slice definition.</param>
    /// <returns>Decoded integer value.</returns>
    internal static int ReadIntField(ReadOnlySpan<byte> source, FieldSliceDefinition field)
    {
        // Determine byte order once before assembling the multi-byte integer.
        bool little = string.Equals(field.Endianness, "little", StringComparison.OrdinalIgnoreCase);
        int value = 0;

        // Shift each byte into its weighted bit position and combine using bitwise OR ("|=").
        for (int i = 0; i < field.Length; i++)
        {
            int shift = little ? (i * 8) : ((field.Length - 1 - i) * 8);
            value |= source[field.Offset + i] << shift;
        }
        return value;
    }
}

