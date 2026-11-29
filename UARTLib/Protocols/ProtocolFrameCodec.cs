// ============================================================================
// File: ProtocolFrameCodec.cs
// Role: Handles both directions of wire framing for the JSON-driven protocol
//       engine:
//         1. ProtocolFrame: data container for a single parsed/encoded frame.
//         2. ProtocolFrameCodec: builds outgoing byte arrays (headers, lengths,
//            delimiters, checksums) to transmit over UART.
//         3. ProtocolStreamParser: byte-by-byte state machine that slices an
//            incoming raw serial stream into validated ProtocolFrame events.
// ============================================================================

using System.Text;

namespace UARTLib.Protocols;

/// <summary>
/// Protocol-neutral frame emitted or transmitted by <see cref="ProtocolFrameCodec"/> and <see cref="ProtocolStreamParser"/>.
/// Uses <c>init</c>-only properties so fields can be set during object creation and remain read-only afterward.
/// </summary>
public sealed class ProtocolFrame
{
    /// <summary>Identifier of the protocol that produced or owns this frame.</summary>
    public string ProtocolId { get; init; } = string.Empty;
    /// <summary>Numeric packet type byte extracted from the header (0 for delimiter/fixed/raw modes).</summary>
    public byte PacketType { get; init; }
    /// <summary>Primary payload bytes.</summary>
    public byte[] Data { get; init; } = Array.Empty<byte>();
    /// <summary>Secondary/optional payload bytes (e.g., EnOcean ESP3 RSSI/sub-tel metadata).</summary>
    public byte[] OptionalData { get; init; } = Array.Empty<byte>();
    /// <summary>Exact raw bytes as seen on the UART wire (sync, header, payloads, delimiters, CRCs).</summary>
    public byte[] RawFrame { get; init; } = Array.Empty<byte>();
    /// <summary>UTC timestamp when the frame was emitted.</summary>
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    /// <summary>True when framing rules classify this frame as a command response.</summary>
    public bool IsResponse { get; init; }

    /// <summary>
    /// Converts this generic <see cref="ProtocolFrame"/> into an EnOcean <see cref="Esp3Packet"/> structure.
    /// </summary>
    /// <returns>An <see cref="Esp3Packet"/> sharing the packet type, data, and optional data.</returns>
    public Esp3Packet ToEsp3Packet() => new()
    {
        PacketType = PacketType,
        Data = Data,
        OptionalData = OptionalData
    };
}

/// <summary>
/// Encodes outgoing frames and protocol commands according to <see cref="ProtocolDefinition"/>.
/// Supports header-based binary frames (with sync bytes and CRCs), delimited text lines,
/// fixed-length blocks, and raw passthrough.
/// </summary>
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
    /// <param name="definition">Protocol definition supplying framing rules and sync/delimiter bytes.</param>
    public ProtocolFrameCodec(ProtocolDefinition definition)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _framing = _definition.Communication.Framing;
        _syncBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(_framing.SyncBytesHex);
        _delimiterBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(_framing.DelimiterHex);
    }

    /// <summary>
    /// Encodes a packet type, main payload, and optional payload into wire-ready bytes
    /// according to the active <see cref="ProtocolFramingMode"/>.
    /// </summary>
    /// <param name="packetType">Packet type byte (used in header-based modes).</param>
    /// <param name="data">Primary payload bytes as a zero-copy <c>ReadOnlySpan&lt;byte&gt;</c>.</param>
    /// <param name="optionalData">Optional secondary payload bytes (defaults to empty).</param>
    /// <returns>Complete wire-ready byte array.</returns>
    public byte[] EncodeFrame(byte packetType, ReadOnlySpan<byte> data, ReadOnlySpan<byte> optionalData = default)
    {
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
    /// <param name="text">Text command (e.g., "ATI").</param>
    /// <returns>Wire-ready UTF-8 bytes (with delimiter if applicable).</returns>
    public byte[] EncodeTextFrame(string text)
    {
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
    /// Returns a C# value tuple <c>(ProtocolFrame Frame, byte[] WireBytes)</c>.
    /// </summary>
    /// <param name="command">Command definition from the protocol JSON.</param>
    /// <param name="parameters">Optional parameter bytes overriding <c>DefaultParametersHex</c>.</param>
    /// <param name="optionalData">Optional secondary bytes overriding <c>DefaultOptionalDataHex</c>.</param>
    /// <returns>A tuple containing the logical frame and the exact wire bytes to transmit.</returns>
    public (ProtocolFrame Frame, byte[] WireBytes) BuildCommand(
        ProtocolCommandDefinition command,
        byte[]? parameters = null,
        byte[]? optionalData = null)
    {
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
    /// <param name="target">Writable <c>Span&lt;byte&gt;</c> covering the header bytes.</param>
    /// <param name="field">Header slice definition.</param>
    /// <param name="value">Integer value to encode.</param>
    internal static void WriteIntField(Span<byte> target, FieldSliceDefinition field, int value)
    {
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
    /// <param name="source">Read-only byte span covering the header bytes.</param>
    /// <param name="field">Header slice definition.</param>
    /// <returns>Decoded integer value.</returns>
    internal static int ReadIntField(ReadOnlySpan<byte> source, FieldSliceDefinition field)
    {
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

/// <summary>
/// Streaming byte-by-byte protocol parser driven by <see cref="FramingDefinition"/>.
/// Supports Sync+Header+CRC (ESP3), Length-Prefixed binary frames, Delimiter-based (AT/ASCII/NMEA),
/// Fixed-Length frames, and Raw passthrough.
/// Operates as a state machine: each incoming byte advances the current <see cref="State"/> until a
/// complete, checksum-verified <see cref="ProtocolFrame"/> is ready to emit.
/// </summary>
public sealed class ProtocolStreamParser
{
    /// <summary>
    /// Internal stages of the streaming frame-assembly state machine.
    /// </summary>
    private enum State
    {
        Sync,
        Header,
        HeaderChecksum,
        Data,
        Optional,
        DataChecksum,
        DelimiterAccumulate,
        FixedAccumulate
    }

    private readonly FramingDefinition _framing;
    private readonly string _protocolId;
    private readonly byte[] _syncBytes;
    private readonly byte[] _delimiterBytes;
    private readonly int _headerCrcLen;
    private readonly int _dataCrcLen;
    // Byte queue allows failed header bytes to be re-queued ("resynced") if a false sync byte occurred inside noise.
    private readonly Queue<byte> _queue = new();
    // Growable buffer used by Delimiter and FixedLength modes whose frames are accumulated until a terminator or fixed size.
    private readonly List<byte> _dynamicBuffer = new(256);

    private State _state;
    private int _syncMatched;
    private byte[] _headerBuffer = Array.Empty<byte>();
    private byte[] _headerCrcBuffer = Array.Empty<byte>();
    private byte[] _dataBuffer = Array.Empty<byte>();
    private byte[] _optionalBuffer = Array.Empty<byte>();
    private byte[] _dataCrcBuffer = Array.Empty<byte>();
    private int _index;
    private int _currentDataLen;
    private int _currentOptionalLen;
    private byte _currentPacketType;

    /// <summary>
    /// Event raised synchronously on the feeding thread whenever a complete valid frame is parsed.
    /// </summary>
    public event EventHandler<ProtocolFrame>? FrameReceived;

    /// <summary>Total count of frames dropped because header checksum or payload length bounds failed.</summary>
    public int HeaderChecksumErrors { get; private set; }
    /// <summary>Total count of frames dropped because payload data checksum verification failed.</summary>
    public int DataChecksumErrors { get; private set; }

    /// <summary>
    /// Initializes a streaming parser from <paramref name="framing"/> and resets it to the initial state.
    /// </summary>
    /// <param name="framing">Framing configuration from the active protocol.</param>
    /// <param name="protocolId">Protocol ID stamped onto emitted <see cref="ProtocolFrame"/> instances.</param>
    public ProtocolStreamParser(FramingDefinition framing, string protocolId)
    {
        _framing = framing ?? throw new ArgumentNullException(nameof(framing));
        _protocolId = protocolId ?? string.Empty;
        _syncBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(_framing.SyncBytesHex);
        _delimiterBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(_framing.DelimiterHex);
        _headerCrcLen = ChecksumEngine.GetChecksumByteLength(_framing.HeaderChecksum);
        _dataCrcLen = ChecksumEngine.GetChecksumByteLength(_framing.DataChecksum);
        Reset();
    }

    /// <summary>
    /// Feeds a single incoming byte into the parser state machine.
    /// </summary>
    /// <param name="b">Next byte from the serial stream.</param>
    public void Feed(byte b)
    {
        _queue.Enqueue(b);
        ProcessQueue();
    }

    /// <summary>
    /// Feeds a byte array chunk into the parser state machine.
    /// </summary>
    /// <param name="data">Received bytes.</param>
    public void Feed(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Feed((ReadOnlySpan<byte>)data);
    }

    /// <summary>
    /// Feeds a <see cref="ReadOnlySpan{T}"/> (<c>ReadOnlySpan&lt;byte&gt;</c>) of received bytes into the parser.
    /// In <see cref="ProtocolFramingMode.Raw"/> mode, emits the chunk immediately as one frame without buffering.
    /// </summary>
    /// <param name="data">Span of received serial bytes.</param>
    public void Feed(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        // Raw passthrough emits the entire incoming chunk directly as a ProtocolFrame.
        if (_framing.Mode == ProtocolFramingMode.Raw)
        {
            byte[] copy = data.ToArray();
            EmitFrame(0, copy, Array.Empty<byte>(), copy);
            return;
        }

        // Enqueue every byte and run the state machine until the queue is drained.
        for (int i = 0; i < data.Length; i++)
            _queue.Enqueue(data[i]);
        ProcessQueue();
    }

    /// <summary>
    /// Clears all buffered bytes and resets the state machine back to its starting state for the active mode.
    /// </summary>
    public void Reset()
    {
        _queue.Clear();
        _dynamicBuffer.Clear();
        _syncMatched = 0;
        _index = 0;
        _currentDataLen = 0;
        _currentOptionalLen = 0;
        _currentPacketType = 0;
        _state = _framing.Mode switch
        {
            ProtocolFramingMode.Delimiter => State.DelimiterAccumulate,
            ProtocolFramingMode.FixedLength => State.FixedAccumulate,
            ProtocolFramingMode.LengthPrefixed => State.Header,
            _ => State.Sync
        };

        // LengthPrefixed mode starts directly at Header without a sync byte, so allocate the header buffer now.
        if (_state == State.Header)
            _headerBuffer = new byte[Math.Max(1, _framing.HeaderLength)];
    }

    /// <summary>
    /// Drains <see cref="_queue"/> byte by byte, dispatching each byte to the handler for the current <see cref="_state"/>.
    /// </summary>
    private void ProcessQueue()
    {
        while (_queue.Count > 0)
        {
            byte input = _queue.Dequeue();
            switch (_state)
            {
                case State.Sync:
                    HandleSync(input);
                    break;
                case State.Header:
                    HandleHeader(input);
                    break;
                case State.HeaderChecksum:
                    HandleHeaderChecksum(input);
                    break;
                case State.Data:
                    HandleData(input);
                    break;
                case State.Optional:
                    HandleOptional(input);
                    break;
                case State.DataChecksum:
                    HandleDataChecksum(input);
                    break;
                case State.DelimiterAccumulate:
                    HandleDelimiter(input);
                    break;
                case State.FixedAccumulate:
                    HandleFixed(input);
                    break;
            }
        }
    }

    /// <summary>
    /// Searches for the configured sync sequence (e.g. 0x55) before transitioning to <see cref="State.Header"/>.
    /// </summary>
    /// <param name="input">Next incoming byte.</param>
    private void HandleSync(byte input)
    {
        // If no sync bytes are configured, transition immediately and treat this byte as header[0].
        if (_syncBytes.Length == 0)
        {
            _headerBuffer = new byte[_framing.HeaderLength];
            _index = 0;
            _state = State.Header;
            HandleHeader(input);
            return;
        }

        if (input == _syncBytes[_syncMatched])
        {
            _syncMatched++;
            // Once all sync bytes match in order, prepare the header buffer and enter State.Header.
            if (_syncMatched >= _syncBytes.Length)
            {
                _syncMatched = 0;
                _headerBuffer = new byte[_framing.HeaderLength];
                _index = 0;
                _state = State.Header;
            }
        }
        else
        {
            // Mismatch: if this byte equals the first sync byte, start matching from index 1; otherwise reset to 0.
            _syncMatched = input == _syncBytes[0] ? 1 : 0;
        }
    }

    /// <summary>
    /// Collects header bytes until <see cref="_headerBuffer"/> is full, extracts payload lengths and packet type,
    /// and transitions either to <see cref="State.HeaderChecksum"/> or directly to payload states.
    /// </summary>
    /// <param name="input">Next incoming byte.</param>
    private void HandleHeader(byte input)
    {
        _headerBuffer[_index++] = input;
        if (_index < _headerBuffer.Length)
            return;

        // Decode data length, optional length, and packet type from the completed header.
        _currentDataLen = _framing.DataLengthField is not null
            ? ProtocolFrameCodec.ReadIntField(_headerBuffer, _framing.DataLengthField)
            : 0;
        _currentOptionalLen = _framing.OptionalLengthField is not null
            ? ProtocolFrameCodec.ReadIntField(_headerBuffer, _framing.OptionalLengthField)
            : 0;
        _currentPacketType = _framing.PacketTypeField is not null
            ? (byte)ProtocolFrameCodec.ReadIntField(_headerBuffer, _framing.PacketTypeField)
            : (byte)0;

        if (_headerCrcLen > 0)
        {
            // Header has its own checksum: read those bytes next before trusting the lengths.
            _headerCrcBuffer = new byte[_headerCrcLen];
            _index = 0;
            _state = State.HeaderChecksum;
        }
        else
        {
            // No header CRC: validate length bounds immediately before allocating payload buffers.
            if (!ValidatePayloadBounds())
            {
                HeaderChecksumErrors++;
                TransitionAfterHeaderError(ReadOnlySpan<byte>.Empty);
                return;
            }
            TransitionToPayloadStates();
        }
    }

    /// <summary>
    /// Collects header checksum bytes and verifies both the checksum and payload length bounds.
    /// </summary>
    /// <param name="input">Next incoming byte.</param>
    private void HandleHeaderChecksum(byte input)
    {
        _headerCrcBuffer[_index++] = input;
        if (_index < _headerCrcBuffer.Length)
            return;

        // Verify header CRC; if invalid or lengths look corrupted, count an error and resync.
        bool crcOk = ChecksumEngine.Verify(_framing.HeaderChecksum, _headerBuffer, _headerCrcBuffer);
        if (!crcOk || !ValidatePayloadBounds())
        {
            HeaderChecksumErrors++;
            TransitionAfterHeaderError(_headerCrcBuffer);
            return;
        }

        TransitionToPayloadStates();
    }

    /// <summary>
    /// Sanity-checks decoded payload lengths against negative values, <see cref="FramingDefinition.MaxPayloadLength"/>,
    /// and <see cref="FramingDefinition.RequireNonZeroPayload"/>.
    /// </summary>
    /// <returns><c>true</c> if the header's payload lengths are within legal bounds.</returns>
    private bool ValidatePayloadBounds()
    {
        if (_currentDataLen < 0 || _currentOptionalLen < 0)
            return false;
        if (_currentDataLen + _currentOptionalLen > _framing.MaxPayloadLength)
            return false;
        if (_framing.RequireNonZeroPayload && _currentDataLen == 0 && _currentOptionalLen == 0)
            return false;
        return true;
    }

    /// <summary>
    /// Recovers from a bad header checksum by optionally pushing the header bytes back to the front of
    /// <see cref="_queue"/> (so a real sync byte hidden inside the false header won't be skipped) and resetting state.
    /// </summary>
    /// <param name="headerCrcBytes">Any header checksum bytes already consumed for the failed frame.</param>
    private void TransitionAfterHeaderError(ReadOnlySpan<byte> headerCrcBytes)
    {
        if (_framing.ResyncOnHeaderChecksumError)
        {
            // Save any bytes still waiting behind the failed header, clear the queue,
            // then re-enqueue [header] + [headerCrc] + [remaining] so parsing resumes from byte 1 after the false sync.
            var remaining = _queue.Count > 0 ? _queue.ToArray() : Array.Empty<byte>();
            _queue.Clear();

            for (int i = 0; i < _headerBuffer.Length; i++)
                _queue.Enqueue(_headerBuffer[i]);
            for (int i = 0; i < headerCrcBytes.Length; i++)
                _queue.Enqueue(headerCrcBytes[i]);
            for (int i = 0; i < remaining.Length; i++)
                _queue.Enqueue(remaining[i]);
        }

        _syncMatched = 0;
        _index = 0;
        _state = _framing.Mode == ProtocolFramingMode.LengthPrefixed ? State.Header : State.Sync;
    }

    /// <summary>
    /// Allocates payload buffers based on the validated header lengths and selects the next state
    /// (Data, Optional, DataChecksum, or immediate frame emission if payload is empty).
    /// </summary>
    private void TransitionToPayloadStates()
    {
        _dataBuffer = _currentDataLen > 0 ? new byte[_currentDataLen] : Array.Empty<byte>();
        _optionalBuffer = _currentOptionalLen > 0 ? new byte[_currentOptionalLen] : Array.Empty<byte>();
        _index = 0;

        if (_currentDataLen > 0)
        {
            _state = State.Data;
        }
        else if (_currentOptionalLen > 0)
        {
            _state = State.Optional;
        }
        else if (_dataCrcLen > 0)
        {
            _dataCrcBuffer = new byte[_dataCrcLen];
            _state = State.DataChecksum;
        }
        else
        {
            EmitCurrentHeaderFrame(Array.Empty<byte>());
            ResetToStartOfFrame();
        }
    }

    /// <summary>
    /// Collects primary payload bytes into <see cref="_dataBuffer"/>, then advances to
    /// <see cref="State.Optional"/>, <see cref="State.DataChecksum"/>, or frame emission.
    /// </summary>
    /// <param name="input">Next incoming byte.</param>
    private void HandleData(byte input)
    {
        _dataBuffer[_index++] = input;
        if (_index < _dataBuffer.Length)
            return;

        _index = 0;
        if (_currentOptionalLen > 0)
        {
            _state = State.Optional;
        }
        else if (_dataCrcLen > 0)
        {
            _dataCrcBuffer = new byte[_dataCrcLen];
            _state = State.DataChecksum;
        }
        else
        {
            EmitCurrentHeaderFrame(Array.Empty<byte>());
            ResetToStartOfFrame();
        }
    }

    /// <summary>
    /// Collects secondary/optional payload bytes into <see cref="_optionalBuffer"/>, then advances to
    /// <see cref="State.DataChecksum"/> or emits the completed frame.
    /// </summary>
    /// <param name="input">Next incoming byte.</param>
    private void HandleOptional(byte input)
    {
        _optionalBuffer[_index++] = input;
        if (_index < _optionalBuffer.Length)
            return;

        _index = 0;
        if (_dataCrcLen > 0)
        {
            _dataCrcBuffer = new byte[_dataCrcLen];
            _state = State.DataChecksum;
        }
        else
        {
            EmitCurrentHeaderFrame(Array.Empty<byte>());
            ResetToStartOfFrame();
        }
    }

    /// <summary>
    /// Collects the trailing payload checksum bytes, verifies the checksum over payload (and header when
    /// applicable in <c>LengthPrefixed</c> mode), and emits the frame if valid.
    /// </summary>
    /// <param name="input">Next incoming byte.</param>
    private void HandleDataChecksum(byte input)
    {
        _dataCrcBuffer[_index++] = input;
        if (_index < _dataCrcBuffer.Length)
            return;

        // In LengthPrefixed mode without a separate header CRC, the data checksum protects Header + Data + OptionalData.
        bool includeHeader = _headerCrcLen == 0 && _framing.Mode == ProtocolFramingMode.LengthPrefixed;
        int crcInputLen = (includeHeader ? _headerBuffer.Length : 0) + _dataBuffer.Length + _optionalBuffer.Length;
        var crcInput = new byte[crcInputLen];
        int offset = 0;
        if (includeHeader)
        {
            Buffer.BlockCopy(_headerBuffer, 0, crcInput, offset, _headerBuffer.Length);
            offset += _headerBuffer.Length;
        }
        if (_dataBuffer.Length > 0)
        {
            Buffer.BlockCopy(_dataBuffer, 0, crcInput, offset, _dataBuffer.Length);
            offset += _dataBuffer.Length;
        }
        if (_optionalBuffer.Length > 0)
        {
            Buffer.BlockCopy(_optionalBuffer, 0, crcInput, offset, _optionalBuffer.Length);
        }

        // Drop the frame and increment DataChecksumErrors if verification fails.
        if (!ChecksumEngine.Verify(_framing.DataChecksum, crcInput, _dataCrcBuffer))
        {
            DataChecksumErrors++;
            ResetToStartOfFrame();
            return;
        }

        EmitCurrentHeaderFrame(_dataCrcBuffer);
        ResetToStartOfFrame();
    }

    /// <summary>
    /// Accumulates bytes in <see cref="_dynamicBuffer"/> until the configured <see cref="_delimiterBytes"/>
    /// suffix appears (e.g. CR+LF), then emits the line as a <see cref="ProtocolFrame"/>.
    /// </summary>
    /// <param name="input">Next incoming byte.</param>
    private void HandleDelimiter(byte input)
    {
        _dynamicBuffer.Add(input);
        // Guard against unbounded memory growth if a noisy line never sends a delimiter.
        if (_dynamicBuffer.Count > _framing.MaxPayloadLength + _delimiterBytes.Length)
        {
            _dynamicBuffer.Clear();
            return;
        }

        if (_delimiterBytes.Length == 0 || _dynamicBuffer.Count < _delimiterBytes.Length)
            return;

        // Check whether the tail of _dynamicBuffer matches _delimiterBytes byte-for-byte.
        int start = _dynamicBuffer.Count - _delimiterBytes.Length;
        for (int i = 0; i < _delimiterBytes.Length; i++)
        {
            if (_dynamicBuffer[start + i] != _delimiterBytes[i])
                return;
        }

        byte[] raw = _dynamicBuffer.ToArray();
        int payloadLen = _framing.StripDelimiter ? raw.Length - _delimiterBytes.Length : raw.Length;
        byte[] data = payloadLen > 0 ? raw.AsSpan(0, payloadLen).ToArray() : Array.Empty<byte>();
        _dynamicBuffer.Clear();

        if (!_framing.RequireNonZeroPayload || data.Length > 0)
            EmitFrame(0, data, Array.Empty<byte>(), raw);
    }

    /// <summary>
    /// Accumulates bytes until <see cref="FramingDefinition.FixedFrameLength"/> bytes have arrived,
    /// then emits the fixed block as a <see cref="ProtocolFrame"/>.
    /// </summary>
    /// <param name="input">Next incoming byte.</param>
    private void HandleFixed(byte input)
    {
        _dynamicBuffer.Add(input);
        if (_dynamicBuffer.Count < _framing.FixedFrameLength)
            return;

        byte[] raw = _dynamicBuffer.ToArray();
        _dynamicBuffer.Clear();
        EmitFrame(0, raw, Array.Empty<byte>(), raw);
    }

    /// <summary>
    /// Reconstructs the complete <c>RawFrame</c> byte array from sync, header, CRCs, and payloads,
    /// then emits the parsed frame.
    /// </summary>
    /// <param name="dataCrcBytes">Trailing data checksum bytes (empty if none).</param>
    private void EmitCurrentHeaderFrame(byte[] dataCrcBytes)
    {
        int syncLen = _framing.Mode == ProtocolFramingMode.SyncLengthCrc ? _syncBytes.Length : 0;
        var raw = new byte[syncLen + _headerBuffer.Length + _headerCrcBuffer.Length + _dataBuffer.Length + _optionalBuffer.Length + dataCrcBytes.Length];
        int pos = 0;
        if (syncLen > 0)
        {
            Buffer.BlockCopy(_syncBytes, 0, raw, pos, syncLen);
            pos += syncLen;
        }
        Buffer.BlockCopy(_headerBuffer, 0, raw, pos, _headerBuffer.Length);
        pos += _headerBuffer.Length;
        if (_headerCrcBuffer.Length > 0)
        {
            Buffer.BlockCopy(_headerCrcBuffer, 0, raw, pos, _headerCrcBuffer.Length);
            pos += _headerCrcBuffer.Length;
        }
        if (_dataBuffer.Length > 0)
        {
            Buffer.BlockCopy(_dataBuffer, 0, raw, pos, _dataBuffer.Length);
            pos += _dataBuffer.Length;
        }
        if (_optionalBuffer.Length > 0)
        {
            Buffer.BlockCopy(_optionalBuffer, 0, raw, pos, _optionalBuffer.Length);
            pos += _optionalBuffer.Length;
        }
        if (dataCrcBytes.Length > 0)
            Buffer.BlockCopy(dataCrcBytes, 0, raw, pos, dataCrcBytes.Length);

        EmitFrame(_currentPacketType, _dataBuffer, _optionalBuffer, raw);
    }

    /// <summary>
    /// Determines whether the parsed frame qualifies as a command response and invokes <see cref="FrameReceived"/>.
    /// </summary>
    /// <param name="packetType">Packet type byte.</param>
    /// <param name="data">Primary payload.</param>
    /// <param name="optional">Secondary payload.</param>
    /// <param name="raw">Complete wire bytes.</param>
    private void EmitFrame(byte packetType, byte[] data, byte[] optional, byte[] raw)
    {
        // Mark as response if ResponseMatchMode is AnyPacket, or if PacketType matches ResponsePacketType.
        bool isResponse = _framing.ResponseMatchMode == ProtocolResponseMatchMode.AnyPacket ||
                          (_framing.ResponsePacketType.HasValue && packetType == _framing.ResponsePacketType.Value);

        // "?." (null-conditional operator) invokes the event only if at least one subscriber is attached.
        FrameReceived?.Invoke(this, new ProtocolFrame
        {
            ProtocolId = _protocolId,
            PacketType = packetType,
            Data = data,
            OptionalData = optional,
            RawFrame = raw,
            TimestampUtc = DateTime.UtcNow,
            IsResponse = isResponse
        });
    }

    /// <summary>
    /// Resets per-frame indices and buffers after emitting or dropping a frame so the parser is ready for the next one.
    /// </summary>
    private void ResetToStartOfFrame()
    {
        _syncMatched = 0;
        _index = 0;
        _currentDataLen = 0;
        _currentOptionalLen = 0;
        _currentPacketType = 0;
        _headerCrcBuffer = Array.Empty<byte>();
        _dataCrcBuffer = Array.Empty<byte>();
        _state = _framing.Mode == ProtocolFramingMode.LengthPrefixed ? State.Header : State.Sync;
        if (_state == State.Header)
            _headerBuffer = new byte[Math.Max(1, _framing.HeaderLength)];
    }
}

