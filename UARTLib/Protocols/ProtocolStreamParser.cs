// ============================================================================
// File: ProtocolStreamParser.cs
// Role: Streaming byte-by-byte state machine that slices an incoming raw UART
//       byte stream into validated ProtocolFrame events according to a
//       FramingDefinition.
//       Think of it like a "conveyor-belt inspector": serial bytes arrive in
//       unpredictable chunks (1 byte at a time or 50 bytes at once). As each
//       byte enters, the parser steps through states (Sync -&gt; Header -&gt;
//       HeaderChecksum -&gt; Data -&gt; Optional -&gt; DataChecksum) and raises
//       FrameReceived only when a complete, checksum-verified packet arrives.
// C# Keywords Used:
//   - public: Visible to UART managers and unit tests.
//   - sealed: Prevents inheritance from this parser state machine.
//   - private enum State: Nested state-machine enum kept strictly internal to
//     ProtocolStreamParser so callers cannot misuse internal parser states.
//   - event EventHandler&lt;ProtocolFrame&gt;?: Nullable event raised on valid frames.
//   - ReadOnlySpan&lt;byte&gt;: Zero-copy view over incoming byte chunks.
//   - private set: Allows external callers to read error counters without
//     letting them mutate the counts directly.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Streaming byte-by-byte protocol parser driven by <see cref="FramingDefinition"/>.
/// Supports Sync+Header+CRC (ESP3), Length-Prefixed binary frames, Delimiter-based (AT/ASCII/NMEA),
/// Fixed-Length frames, and Raw passthrough.
/// </summary>
/// <remarks>
/// Operates as a state machine: each incoming byte advances the current <see cref="State"/> until a
/// complete, checksum-verified <see cref="ProtocolFrame"/> is ready to emit.
/// </remarks>
public sealed class ProtocolStreamParser
{
    /// <summary>
    /// Internal stages of the streaming frame-assembly state machine.
    /// </summary>
    /// <remarks>
    /// Kept nested and <c>private</c> because parser states are an implementation detail of <see cref="ProtocolStreamParser"/>.
    /// </remarks>
    private enum State
    {
        /// <summary>Waiting for the configured sync byte sequence (e.g., 0x55).</summary>
        Sync,
        /// <summary>Collecting header bytes (payload lengths and packet type).</summary>
        Header,
        /// <summary>Collecting and verifying the header checksum bytes.</summary>
        HeaderChecksum,
        /// <summary>Collecting primary payload bytes.</summary>
        Data,
        /// <summary>Collecting secondary/optional payload bytes.</summary>
        Optional,
        /// <summary>Collecting and verifying the trailing payload checksum bytes.</summary>
        DataChecksum,
        /// <summary>Accumulating bytes until a delimiter sequence (e.g., CR+LF) is matched.</summary>
        DelimiterAccumulate,
        /// <summary>Accumulating bytes until a fixed frame length is reached.</summary>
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
    /// <remarks>
    /// Subscribers receive <c>this</c> as sender and the newly constructed <see cref="ProtocolFrame"/>.
    /// </remarks>
    public event EventHandler<ProtocolFrame>? FrameReceived;

    /// <summary>Total count of frames dropped because header checksum or payload length bounds failed.</summary>
    /// <remarks>Useful for diagnosing baud-rate mismatches or noisy serial lines.</remarks>
    public int HeaderChecksumErrors { get; private set; }

    /// <summary>Total count of frames dropped because payload data checksum verification failed.</summary>
    /// <remarks>Incremented whenever a frame passes header validation but fails its trailing payload CRC.</remarks>
    public int DataChecksumErrors { get; private set; }

    /// <summary>
    /// Initializes a streaming parser from <paramref name="framing"/> and resets it to the initial state.
    /// </summary>
    /// <remarks>
    /// Pre-parses sync/delimiter hex strings and caches checksum byte lengths for fast per-byte parsing.
    /// </remarks>
    /// <param name="framing">Framing configuration from the active protocol.</param>
    /// <param name="protocolId">Protocol ID stamped onto emitted <see cref="ProtocolFrame"/> instances.</param>
    public ProtocolStreamParser(FramingDefinition framing, string protocolId)
    {
        // Store configuration, pre-decode hex markers, and put the state machine in its starting state.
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
    /// <remarks>
    /// Enqueues the byte and immediately drains the queue through <see cref="ProcessQueue"/>.
    /// </remarks>
    /// <param name="b">Next byte from the serial stream.</param>
    public void Feed(byte b)
    {
        // Enqueue the byte so resync replays can prepend bytes cleanly if needed, then drain.
        _queue.Enqueue(b);
        ProcessQueue();
    }

    /// <summary>
    /// Feeds a byte array chunk into the parser state machine.
    /// </summary>
    /// <remarks>
    /// Delegates to <see cref="Feed(ReadOnlySpan{byte})"/> after checking for null.
    /// </remarks>
    /// <param name="data">Received bytes.</param>
    public void Feed(byte[] data)
    {
        // Reject null arrays and forward to the span-based overload.
        ArgumentNullException.ThrowIfNull(data);
        Feed((ReadOnlySpan<byte>)data);
    }

    /// <summary>
    /// Feeds a <see cref="ReadOnlySpan{T}"/> (<c>ReadOnlySpan&lt;byte&gt;</c>) of received bytes into the parser.
    /// In <see cref="ProtocolFramingMode.Raw"/> mode, emits the chunk immediately as one frame without buffering.
    /// </summary>
    /// <remarks>
    /// Empty spans are ignored as a no-op.
    /// </remarks>
    /// <param name="data">Span of received serial bytes.</param>
    public void Feed(ReadOnlySpan<byte> data)
    {
        // Nothing to do for an empty read chunk.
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
    /// <remarks>
    /// Preserves <see cref="HeaderChecksumErrors"/> and <see cref="DataChecksumErrors"/> telemetry counters.
    /// </remarks>
    public void Reset()
    {
        // Discard any partial frame bytes and reset indices to zero.
        _queue.Clear();
        _dynamicBuffer.Clear();
        _syncMatched = 0;
        _index = 0;
        _currentDataLen = 0;
        _currentOptionalLen = 0;
        _currentPacketType = 0;

        // Pick the initial state dictated by the active framing mode.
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
    /// <remarks>
    /// Continues looping until all queued bytes (including any resynced bytes) are consumed.
    /// </remarks>
    private void ProcessQueue()
    {
        // Process bytes sequentially while the queue has pending input.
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
    /// <remarks>
    /// Supports both single-byte and multi-byte sync markers.
    /// </remarks>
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

        // Advance sync match progress when the next expected sync byte arrives.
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
    /// <remarks>
    /// When no header checksum is configured, payload length bounds are validated immediately.
    /// </remarks>
    /// <param name="input">Next incoming byte.</param>
    private void HandleHeader(byte input)
    {
        // Store the incoming byte and keep waiting until the entire header has arrived.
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
    /// <remarks>
    /// Increments <see cref="HeaderChecksumErrors"/> and triggers resync recovery on failure.
    /// </remarks>
    /// <param name="input">Next incoming byte.</param>
    private void HandleHeaderChecksum(byte input)
    {
        // Accumulate expected header checksum bytes until complete.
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

        // Header passed verification; move on to reading payload bytes.
        TransitionToPayloadStates();
    }

    /// <summary>
    /// Sanity-checks decoded payload lengths against negative values, <see cref="FramingDefinition.MaxPayloadLength"/>,
    /// and <see cref="FramingDefinition.RequireNonZeroPayload"/>.
    /// </summary>
    /// <remarks>
    /// Prevents corrupted header bytes from triggering oversized payload allocations.
    /// </remarks>
    /// <returns><c>true</c> if the header's payload lengths are within legal bounds.</returns>
    private bool ValidatePayloadBounds()
    {
        // Reject negative lengths, lengths exceeding MaxPayloadLength, or forbidden zero-length frames.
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
    /// <remarks>
    /// Controlled by <see cref="FramingDefinition.ResyncOnHeaderChecksumError"/>.
    /// </remarks>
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

        // Reset tracking indices and return to Sync (or Header for LengthPrefixed mode).
        _syncMatched = 0;
        _index = 0;
        _state = _framing.Mode == ProtocolFramingMode.LengthPrefixed ? State.Header : State.Sync;
    }

    /// <summary>
    /// Allocates payload buffers based on the validated header lengths and selects the next state
    /// (Data, Optional, DataChecksum, or immediate frame emission if payload is empty).
    /// </summary>
    /// <remarks>
    /// Skips directly past zero-length sections so empty Data or Optional sections do not stall the parser.
    /// </remarks>
    private void TransitionToPayloadStates()
    {
        // Allocate exact payload buffers (reusing Array.Empty&lt;byte&gt;() for zero-length sections).
        _dataBuffer = _currentDataLen > 0 ? new byte[_currentDataLen] : Array.Empty<byte>();
        _optionalBuffer = _currentOptionalLen > 0 ? new byte[_currentOptionalLen] : Array.Empty<byte>();
        _index = 0;

        // Route to the first non-empty section, or emit immediately if neither payloads nor data CRC exist.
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
    /// <remarks>
    /// Emits the frame immediately when both optional data and data checksum have zero length.
    /// </remarks>
    /// <param name="input">Next incoming byte.</param>
    private void HandleData(byte input)
    {
        // Store the byte and continue reading until _dataBuffer is filled.
        _dataBuffer[_index++] = input;
        if (_index < _dataBuffer.Length)
            return;

        // Advance to OptionalData, trailing DataChecksum, or immediate frame emission.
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
    /// <remarks>
    /// Resets back to the start of the next frame if no trailing data checksum is configured.
    /// </remarks>
    /// <param name="input">Next incoming byte.</param>
    private void HandleOptional(byte input)
    {
        // Store the byte and continue reading until _optionalBuffer is filled.
        _optionalBuffer[_index++] = input;
        if (_index < _optionalBuffer.Length)
            return;

        // Either read the trailing data CRC or emit the frame right away.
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
    /// <remarks>
    /// Drops the frame and increments <see cref="DataChecksumErrors"/> when checksum verification fails.
    /// </remarks>
    /// <param name="input">Next incoming byte.</param>
    private void HandleDataChecksum(byte input)
    {
        // Collect all trailing checksum bytes before verifying.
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

        // Emit the verified frame and prepare for the next frame.
        EmitCurrentHeaderFrame(_dataCrcBuffer);
        ResetToStartOfFrame();
    }

    /// <summary>
    /// Accumulates bytes in <see cref="_dynamicBuffer"/> until the configured <see cref="_delimiterBytes"/>
    /// suffix appears (e.g. CR+LF), then emits the line as a <see cref="ProtocolFrame"/>.
    /// </summary>
    /// <remarks>
    /// Clears the buffer if bytes exceed <see cref="FramingDefinition.MaxPayloadLength"/> plus delimiter length.
    /// </remarks>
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

        // Wait until at least enough bytes have arrived to contain the delimiter suffix.
        if (_delimiterBytes.Length == 0 || _dynamicBuffer.Count < _delimiterBytes.Length)
            return;

        // Check whether the tail of _dynamicBuffer matches _delimiterBytes byte-for-byte.
        int start = _dynamicBuffer.Count - _delimiterBytes.Length;
        for (int i = 0; i < _delimiterBytes.Length; i++)
        {
            if (_dynamicBuffer[start + i] != _delimiterBytes[i])
                return;
        }

        // Copy raw line bytes, optionally strip the trailing delimiter from Data, and emit if non-empty.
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
    /// <remarks>
    /// Clears <see cref="_dynamicBuffer"/> after each complete fixed-length frame is emitted.
    /// </remarks>
    /// <param name="input">Next incoming byte.</param>
    private void HandleFixed(byte input)
    {
        // Append byte and wait until the configured fixed frame length is reached.
        _dynamicBuffer.Add(input);
        if (_dynamicBuffer.Count < _framing.FixedFrameLength)
            return;

        // Emit the fixed-size block as both Data and RawFrame.
        byte[] raw = _dynamicBuffer.ToArray();
        _dynamicBuffer.Clear();
        EmitFrame(0, raw, Array.Empty<byte>(), raw);
    }

    /// <summary>
    /// Reconstructs the complete <c>RawFrame</c> byte array from sync, header, CRCs, and payloads,
    /// then emits the parsed frame.
    /// </summary>
    /// <remarks>
    /// Preserves the exact byte-for-byte wire image alongside the separated payload buffers.
    /// </remarks>
    /// <param name="dataCrcBytes">Trailing data checksum bytes (empty if none).</param>
    private void EmitCurrentHeaderFrame(byte[] dataCrcBytes)
    {
        // Calculate total wire length and copy each frame section into raw in wire order.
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
    /// <remarks>
    /// Marks <see cref="ProtocolFrame.IsResponse"/> using <see cref="FramingDefinition.ResponseMatchMode"/>.
    /// </remarks>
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
    /// <remarks>
    /// Re-allocates <see cref="_headerBuffer"/> immediately when operating in <see cref="ProtocolFramingMode.LengthPrefixed"/> mode.
    /// </remarks>
    private void ResetToStartOfFrame()
    {
        // Reset per-frame state fields without clearing any bytes still waiting in _queue.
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
