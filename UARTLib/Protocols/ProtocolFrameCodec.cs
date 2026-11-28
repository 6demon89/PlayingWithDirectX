using System.Text;

namespace UARTLib.Protocols;

/// <summary>
/// Protocol-neutral frame emitted or transmitted by <see cref="ProtocolFrameCodec"/> and <see cref="ProtocolStreamParser"/>.
/// </summary>
public sealed class ProtocolFrame
{
    public string ProtocolId { get; init; } = string.Empty;
    public byte PacketType { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
    public byte[] OptionalData { get; init; } = Array.Empty<byte>();
    public byte[] RawFrame { get; init; } = Array.Empty<byte>();
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    public bool IsResponse { get; init; }

    public Esp3Packet ToEsp3Packet() => new()
    {
        PacketType = PacketType,
        Data = Data,
        OptionalData = OptionalData
    };
}

/// <summary>
/// Encodes outgoing frames and protocol commands according to <see cref="ProtocolDefinition"/>.
/// </summary>
public sealed class ProtocolFrameCodec
{
    private readonly ProtocolDefinition _definition;
    private readonly FramingDefinition _framing;
    private readonly byte[] _syncBytes;
    private readonly byte[] _delimiterBytes;

    public ProtocolFrameCodec(ProtocolDefinition definition)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _framing = _definition.Communication.Framing;
        _syncBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(_framing.SyncBytesHex);
        _delimiterBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(_framing.DelimiterHex);
    }

    public byte[] EncodeFrame(byte packetType, ReadOnlySpan<byte> data, ReadOnlySpan<byte> optionalData = default)
    {
        switch (_framing.Mode)
        {
            case ProtocolFramingMode.SyncLengthCrc:
            case ProtocolFramingMode.LengthPrefixed:
                return EncodeHeaderBasedFrame(packetType, data, optionalData);

            case ProtocolFramingMode.Delimiter:
            {
                var frame = new byte[data.Length + optionalData.Length + _delimiterBytes.Length];
                data.CopyTo(frame);
                optionalData.CopyTo(frame.AsSpan(data.Length));
                _delimiterBytes.CopyTo(frame.AsSpan(data.Length + optionalData.Length));
                return frame;
            }

            case ProtocolFramingMode.FixedLength:
            {
                int total = Math.Max(_framing.FixedFrameLength, data.Length);
                var frame = new byte[total];
                data.Slice(0, Math.Min(data.Length, total)).CopyTo(frame);
                return frame;
            }

            case ProtocolFramingMode.Raw:
            default:
            {
                var frame = new byte[data.Length + optionalData.Length];
                data.CopyTo(frame);
                optionalData.CopyTo(frame.AsSpan(data.Length));
                return frame;
            }
        }
    }

    public byte[] EncodeTextFrame(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        byte[] payload = Encoding.UTF8.GetBytes(text);
        if (_framing.Mode == ProtocolFramingMode.Delimiter)
            return EncodeFrame(0, payload);
        return payload;
    }

    public (ProtocolFrame Frame, byte[] WireBytes) BuildCommand(
        ProtocolCommandDefinition command,
        byte[]? parameters = null,
        byte[]? optionalData = null)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (!string.IsNullOrWhiteSpace(command.TextCommand))
        {
            string text = command.TextCommand;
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

        byte[] codeBytes = ProtocolDefinitionLoader.ParseHexOrEmpty(command.CommandCodeHex);
        byte[] effectiveParams = parameters ?? ProtocolDefinitionLoader.ParseHexOrEmpty(command.DefaultParametersHex);
        byte[] effectiveOpt = optionalData ?? ProtocolDefinitionLoader.ParseHexOrEmpty(command.DefaultOptionalDataHex);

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

    private byte[] EncodeHeaderBasedFrame(byte packetType, ReadOnlySpan<byte> data, ReadOnlySpan<byte> optionalData)
    {
        if (_framing.RequireNonZeroPayload && data.Length == 0 && optionalData.Length == 0)
            throw new ArgumentException("Frame must contain at least one data or optional data byte.");

        int syncLen = _framing.Mode == ProtocolFramingMode.SyncLengthCrc ? _syncBytes.Length : 0;
        int headerLen = _framing.HeaderLength;
        int headerCrcLen = ChecksumEngine.GetChecksumByteLength(_framing.HeaderChecksum);
        int dataCrcLen = ChecksumEngine.GetChecksumByteLength(_framing.DataChecksum);

        int totalLen = syncLen + headerLen + headerCrcLen + data.Length + optionalData.Length + dataCrcLen;
        var frame = new byte[totalLen];

        if (syncLen > 0)
            _syncBytes.CopyTo(frame);

        var headerSpan = frame.AsSpan(syncLen, headerLen);
        if (_framing.DataLengthField is not null)
            WriteIntField(headerSpan, _framing.DataLengthField, data.Length);
        if (_framing.OptionalLengthField is not null)
            WriteIntField(headerSpan, _framing.OptionalLengthField, optionalData.Length);
        if (_framing.PacketTypeField is not null)
            WriteIntField(headerSpan, _framing.PacketTypeField, packetType);

        if (headerCrcLen > 0)
        {
            byte[] hCrc = ChecksumEngine.Compute(_framing.HeaderChecksum, headerSpan);
            hCrc.CopyTo(frame.AsSpan(syncLen + headerLen, headerCrcLen));
        }

        int payloadOffset = syncLen + headerLen + headerCrcLen;
        if (data.Length > 0)
            data.CopyTo(frame.AsSpan(payloadOffset, data.Length));
        if (optionalData.Length > 0)
            optionalData.CopyTo(frame.AsSpan(payloadOffset + data.Length, optionalData.Length));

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

    internal static void WriteIntField(Span<byte> target, FieldSliceDefinition field, int value)
    {
        bool little = string.Equals(field.Endianness, "little", StringComparison.OrdinalIgnoreCase);
        for (int i = 0; i < field.Length; i++)
        {
            int shift = little ? (i * 8) : ((field.Length - 1 - i) * 8);
            target[field.Offset + i] = (byte)((value >> shift) & 0xFF);
        }
    }

    internal static int ReadIntField(ReadOnlySpan<byte> source, FieldSliceDefinition field)
    {
        bool little = string.Equals(field.Endianness, "little", StringComparison.OrdinalIgnoreCase);
        int value = 0;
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
/// </summary>
public sealed class ProtocolStreamParser
{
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
    private readonly Queue<byte> _queue = new();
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

    public event EventHandler<ProtocolFrame>? FrameReceived;

    public int HeaderChecksumErrors { get; private set; }
    public int DataChecksumErrors { get; private set; }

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

    public void Feed(byte b)
    {
        _queue.Enqueue(b);
        ProcessQueue();
    }

    public void Feed(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Feed((ReadOnlySpan<byte>)data);
    }

    public void Feed(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        if (_framing.Mode == ProtocolFramingMode.Raw)
        {
            byte[] copy = data.ToArray();
            EmitFrame(0, copy, Array.Empty<byte>(), copy);
            return;
        }

        for (int i = 0; i < data.Length; i++)
            _queue.Enqueue(data[i]);
        ProcessQueue();
    }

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

        if (_state == State.Header)
            _headerBuffer = new byte[Math.Max(1, _framing.HeaderLength)];
    }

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

    private void HandleSync(byte input)
    {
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
            _syncMatched = input == _syncBytes[0] ? 1 : 0;
        }
    }

    private void HandleHeader(byte input)
    {
        _headerBuffer[_index++] = input;
        if (_index < _headerBuffer.Length)
            return;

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
            _headerCrcBuffer = new byte[_headerCrcLen];
            _index = 0;
            _state = State.HeaderChecksum;
        }
        else
        {
            if (!ValidatePayloadBounds())
            {
                HeaderChecksumErrors++;
                TransitionAfterHeaderError(ReadOnlySpan<byte>.Empty);
                return;
            }
            TransitionToPayloadStates();
        }
    }

    private void HandleHeaderChecksum(byte input)
    {
        _headerCrcBuffer[_index++] = input;
        if (_index < _headerCrcBuffer.Length)
            return;

        bool crcOk = ChecksumEngine.Verify(_framing.HeaderChecksum, _headerBuffer, _headerCrcBuffer);
        if (!crcOk || !ValidatePayloadBounds())
        {
            HeaderChecksumErrors++;
            TransitionAfterHeaderError(_headerCrcBuffer);
            return;
        }

        TransitionToPayloadStates();
    }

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

    private void TransitionAfterHeaderError(ReadOnlySpan<byte> headerCrcBytes)
    {
        if (_framing.ResyncOnHeaderChecksumError)
        {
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

    private void HandleDataChecksum(byte input)
    {
        _dataCrcBuffer[_index++] = input;
        if (_index < _dataCrcBuffer.Length)
            return;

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

        if (!ChecksumEngine.Verify(_framing.DataChecksum, crcInput, _dataCrcBuffer))
        {
            DataChecksumErrors++;
            ResetToStartOfFrame();
            return;
        }

        EmitCurrentHeaderFrame(_dataCrcBuffer);
        ResetToStartOfFrame();
    }

    private void HandleDelimiter(byte input)
    {
        _dynamicBuffer.Add(input);
        if (_dynamicBuffer.Count > _framing.MaxPayloadLength + _delimiterBytes.Length)
        {
            _dynamicBuffer.Clear();
            return;
        }

        if (_delimiterBytes.Length == 0 || _dynamicBuffer.Count < _delimiterBytes.Length)
            return;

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

    private void HandleFixed(byte input)
    {
        _dynamicBuffer.Add(input);
        if (_dynamicBuffer.Count < _framing.FixedFrameLength)
            return;

        byte[] raw = _dynamicBuffer.ToArray();
        _dynamicBuffer.Clear();
        EmitFrame(0, raw, Array.Empty<byte>(), raw);
    }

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

    private void EmitFrame(byte packetType, byte[] data, byte[] optional, byte[] raw)
    {
        bool isResponse = _framing.ResponseMatchMode == ProtocolResponseMatchMode.AnyPacket ||
                          (_framing.ResponsePacketType.HasValue && packetType == _framing.ResponsePacketType.Value);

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

