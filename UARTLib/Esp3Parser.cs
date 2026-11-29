// ============================================================================
// File: Esp3Parser.cs
// Role in UART / EnOcean Hardware Layer:
//   Implements a streaming byte-by-byte State Machine parser for the EnOcean
//   Serial Protocol 3 (ESP3). Because UART serial reads can split a packet
//   across multiple chunks or contain line noise, this parser buffers bytes
//   through 6 sequential states (Sync -> Header -> Header CRC -> Data ->
//   Optional -> Data CRC) and raises PacketReceived for each valid frame.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Contract for a single step in the ESP3 streaming packet parser state machine.
/// </summary>
public interface IEsp3State
{
    /// <summary>
    /// Consumes one incoming byte from the serial stream and returns the next parser state.
    /// </summary>
    /// <param name="context">Shared parser state holding the byte queue, frame fields, and error counters.</param>
    /// <param name="input">The next raw byte read from the UART stream.</param>
    /// <returns>The state that should handle the following byte (often <c>this</c> until a section finishes).</returns>
    IEsp3State Handle(Esp3ParserContext context, byte input);
}

/// <summary>
/// Initial parser state: discards bytes until the ESP3 start-of-frame sync byte (<c>0x55</c>) arrives.
/// </summary>
public class SyncState : IEsp3State
{
    /// <summary>
    /// Waits for <see cref="EnOceanConstants.SyncByte"/> (<c>0x55</c>) and then transitions to <see cref="HeaderState"/>.
    /// </summary>
    /// <param name="ctx">The parser context.</param>
    /// <param name="input">Incoming serial byte.</param>
    /// <returns><see cref="HeaderState"/> if <paramref name="input"/> is <c>0x55</c>; otherwise stays in <see cref="SyncState"/>.</returns>
    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        return input == EnOceanConstants.SyncByte ? new HeaderState() : this;
    }
}

/// <summary>
/// Second parser state: collects the 4-byte ESP3 header (2-byte DataLength, 1-byte OptionalLength, 1-byte PacketType).
/// </summary>
public class HeaderState : IEsp3State
{
    // Temporary 4-byte buffer storing the raw header bytes as they arrive one by one.
    private readonly byte[] _header = new byte[4];
    private int _count;

    /// <summary>
    /// Stores up to 4 header bytes, unpacks lengths and packet type, and transitions to <see cref="CrcHeaderState"/>.
    /// </summary>
    /// <param name="ctx">The parser context to populate with parsed header metadata.</param>
    /// <param name="input">Next incoming header byte.</param>
    /// <returns><c>this</c> while fewer than 4 bytes have arrived; otherwise <see cref="CrcHeaderState"/>.</returns>
    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        // Append the byte and stay in HeaderState until all 4 header bytes are collected.
        _header[_count++] = input;
        if (_count < 4) return this;

        // Save the raw 4 header bytes in context so CrcHeaderState can verify CRC8H (and resync if corrupted).
        ctx.HeaderBytes[0] = _header[0];
        ctx.HeaderBytes[1] = _header[1];
        ctx.HeaderBytes[2] = _header[2];
        ctx.HeaderBytes[3] = _header[3];

        // Combine big-endian DataLength high byte (_header[0]) and low byte (_header[1]) into a 16-bit ushort.
        ctx.DataLength = (ushort)((_header[0] << 8) | _header[1]);
        ctx.OptionalLength = _header[2];
        ctx.PacketType = _header[3];
        return new CrcHeaderState();
    }
}

/// <summary>
/// Third parser state: validates the 1-byte header checksum (<c>CRC8H</c>) before allocating payload buffers.
/// </summary>
public class CrcHeaderState : IEsp3State
{
    /// <summary>
    /// Verifies <c>CRC8H</c> against the 4 header bytes and transitions to data, optional, or resync.
    /// </summary>
    /// <param name="ctx">The parser context.</param>
    /// <param name="input">The incoming <c>CRC8H</c> byte.</param>
    /// <returns>The next parser state (<see cref="DataState"/>, <see cref="OptionalState"/>, or <see cref="SyncState"/>).</returns>
    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        ctx.CRC8H = input;
        byte expectedCrc = Crc8Calculator.CalculateCrc(ctx.HeaderBytes);

        // ESP3 requires valid CRC8H and non-zero total payload (DataLength + OptionalLength > 0)
        if (expectedCrc != ctx.CRC8H || (ctx.DataLength == 0 && ctx.OptionalLength == 0))
        {
            ctx.HeaderCrcErrors++;
            // Replay header bytes + crc byte so any embedded 0x55 sync byte is not lost
            ctx.RequeueForResync(ctx.HeaderBytes, input);
            ctx.ClearCurrentFrameFields();
            return new SyncState();
        }

        // If the frame has main Data bytes, read them next.
        if (ctx.DataLength > 0)
            return new DataState(ctx.DataLength);

        // DataLength == 0 and OptionalLength > 0
        ctx.Data = Array.Empty<byte>();
        return new OptionalState(ctx.OptionalLength);
    }
}

/// <summary>
/// Fourth parser state: reads the exact number of main payload bytes declared by <see cref="Esp3ParserContext.DataLength"/>.
/// </summary>
public class DataState : IEsp3State
{
    // Exact-sized buffer for the incoming payload bytes and write cursor.
    private readonly byte[] _data;
    private int _index;

    /// <summary>
    /// Initializes a new <see cref="DataState"/> expecting <paramref name="length"/> payload bytes.
    /// </summary>
    /// <param name="length">Number of Data bytes specified by the validated ESP3 header.</param>
    public DataState(int length)
    {
        _data = new byte[length];
    }

    /// <summary>
    /// Accumulates payload bytes until complete, then transitions to <see cref="OptionalState"/> or <see cref="CrcDataState"/>.
    /// </summary>
    /// <param name="ctx">The parser context.</param>
    /// <param name="input">Next payload byte.</param>
    /// <returns><c>this</c> until full; otherwise <see cref="OptionalState"/> or <see cref="CrcDataState"/>.</returns>
    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        // Store the byte and continue waiting if more Data bytes remain.
        _data[_index++] = input;
        if (_index < _data.Length) return this;

        // Save the completed Data array on the context.
        ctx.Data = _data;
        if (ctx.OptionalLength > 0)
            return new OptionalState(ctx.OptionalLength);

        // No optional bytes exist in this packet, so jump straight to verifying CRC8D.
        ctx.Optional = Array.Empty<byte>();
        return new CrcDataState();
    }
}

/// <summary>
/// Fifth parser state: reads the exact number of optional metadata bytes declared by <see cref="Esp3ParserContext.OptionalLength"/>.
/// </summary>
public class OptionalState : IEsp3State
{
    private readonly byte[] _optional;
    private int _index;

    /// <summary>
    /// Initializes a new <see cref="OptionalState"/> expecting <paramref name="length"/> optional bytes.
    /// </summary>
    /// <param name="length">Number of OptionalData bytes specified by the ESP3 header.</param>
    public OptionalState(int length)
    {
        _optional = new byte[length];
    }

    /// <summary>
    /// Accumulates optional bytes until complete, then transitions to <see cref="CrcDataState"/>.
    /// </summary>
    /// <param name="ctx">The parser context.</param>
    /// <param name="input">Next optional byte.</param>
    /// <returns><c>this</c> until full; otherwise <see cref="CrcDataState"/>.</returns>
    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        // Store the byte and stay in OptionalState until all optional bytes arrive.
        _optional[_index++] = input;
        if (_index < _optional.Length) return this;

        // Save OptionalData and move to the final payload checksum byte.
        ctx.Optional = _optional;
        return new CrcDataState();
    }
}

/// <summary>
/// Final parser state: validates the trailing payload checksum (<c>CRC8D</c>) and emits the completed <see cref="Esp3Packet"/>.
/// </summary>
public class CrcDataState : IEsp3State
{
    /// <summary>
    /// Verifies <c>CRC8D</c> over Data + OptionalData; emits the packet on success or records a CRC error on failure.
    /// </summary>
    /// <param name="ctx">The parser context.</param>
    /// <param name="input">The incoming <c>CRC8D</c> checksum byte.</param>
    /// <returns>Always returns a new <see cref="SyncState"/> to scan for the next ESP3 frame.</returns>
    public IEsp3State Handle(Esp3ParserContext ctx, byte input)
    {
        ctx.CRC8D = input;

        // ESP3 computes CRC8D across Data followed immediately by OptionalData.
        var combined = new byte[ctx.Data.Length + ctx.Optional.Length];
        Buffer.BlockCopy(ctx.Data, 0, combined, 0, ctx.Data.Length);
        Buffer.BlockCopy(ctx.Optional, 0, combined, ctx.Data.Length, ctx.Optional.Length);

        // If the checksum mismatches, discard the corrupted frame and record the error count.
        if (Crc8Calculator.CalculateCrc(combined) != ctx.CRC8D)
        {
            ctx.DataCrcErrors++;
            ctx.ClearCurrentFrameFields();
            return new SyncState();
        }

        // Valid frame! Emit the assembled Esp3Packet to listeners and return to SyncState.
        ctx.EmitPacket();
        return new SyncState();
    }
}

/// <summary>
/// Holds the active state machine, incoming byte queue, decoded frame fields, and error statistics
/// for parsing an ESP3 byte stream into <see cref="Esp3Packet"/> events.
/// </summary>
public class Esp3ParserContext
{
    /// <summary>
    /// Raised whenever a complete, CRC-verified <see cref="Esp3Packet"/> has been parsed from the stream.
    /// </summary>
    public event EventHandler<Esp3Packet>? PacketReceived;

    /// <summary>Gets or sets the active state machine step currently processing incoming bytes.</summary>
    public IEsp3State CurrentState { get; set; } = new SyncState();

    /// <summary>Gets the FIFO queue of pending bytes waiting to be processed by <see cref="CurrentState"/>.</summary>
    public Queue<byte> Buffer { get; } = new();

    // Raw 4-byte header stored for CRC8H computation and resynchronization on header error.
    internal byte[] HeaderBytes { get; } = new byte[4];

    /// <summary>Number of main Data bytes expected in the frame currently being parsed.</summary>
    public ushort DataLength;

    /// <summary>Number of OptionalData bytes expected in the frame currently being parsed.</summary>
    public byte OptionalLength;

    /// <summary>ESP3 PacketType byte of the frame currently being parsed.</summary>
    public byte PacketType;

    /// <summary>Header CRC-8 byte (<c>CRC8H</c>) received for the current frame.</summary>
    public byte CRC8H;

    /// <summary>Data CRC-8 byte (<c>CRC8D</c>) received for the current frame.</summary>
    public byte CRC8D;

    /// <summary>Main payload buffer collected for the current frame.</summary>
    public byte[] Data = Array.Empty<byte>();

    /// <summary>Optional metadata buffer collected for the current frame.</summary>
    public byte[] Optional = Array.Empty<byte>();

    /// <summary>Gets the total count of header CRC mismatches or zero-length header errors seen so far.</summary>
    public int HeaderCrcErrors { get; internal set; }

    /// <summary>Gets the total count of payload (<c>CRC8D</c>) mismatches seen so far.</summary>
    public int DataCrcErrors { get; internal set; }

    /// <summary>
    /// Feeds a single byte from the serial stream into the parser and advances the state machine.
    /// </summary>
    /// <param name="b">The byte to parse.</param>
    public void Feed(byte b)
    {
        Buffer.Enqueue(b);
        ProcessBuffer();
    }

    /// <summary>
    /// Feeds a byte array chunk from the serial stream into the parser.
    /// </summary>
    /// <param name="data">The byte array received from UART.</param>
    public void Feed(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Feed((ReadOnlySpan<byte>)data);
    }

    /// <summary>
    /// Feeds a read-only span of bytes into the parser queue and drains all queued bytes through the state machine.
    /// </summary>
    /// <param name="data">The span of incoming serial bytes.</param>
    public void Feed(ReadOnlySpan<byte> data)
    {
        // Enqueue all bytes first so any resync re-queueing preserves exact stream ordering.
        for (int i = 0; i < data.Length; i++)
            Buffer.Enqueue(data[i]);
        ProcessBuffer();
    }

    /// <summary>
    /// Dequeues and processes every byte in <see cref="Buffer"/> until the queue is empty.
    /// </summary>
    private void ProcessBuffer()
    {
        while (Buffer.Count > 0)
        {
            var nextByte = Buffer.Dequeue();
            CurrentState = CurrentState.Handle(this, nextByte);
        }
    }

    /// <summary>
    /// Puts failed header and CRC bytes back at the front of <see cref="Buffer"/> so any real <c>0x55</c>
    /// sync byte hiding inside a false header is re-examined.
    /// </summary>
    /// <param name="headerBytes">The 4 bytes previously read as a candidate header.</param>
    /// <param name="crcByte">The byte read as <c>CRC8H</c>.</param>
    internal void RequeueForResync(byte[] headerBytes, byte crcByte)
    {
        // Preserve already queued bytes AFTER the replayed header/crc bytes
        var remaining = Buffer.Count > 0 ? Buffer.ToArray() : Array.Empty<byte>();
        Buffer.Clear();

        // Replay the candidate header and CRC bytes first, followed by any bytes that arrived after them.
        for (int i = 0; i < headerBytes.Length; i++)
            Buffer.Enqueue(headerBytes[i]);
        Buffer.Enqueue(crcByte);

        for (int i = 0; i < remaining.Length; i++)
            Buffer.Enqueue(remaining[i]);
    }

    /// <summary>
    /// Packages the completed frame fields into an <see cref="Esp3Packet"/>, raises <see cref="PacketReceived"/>,
    /// and clears per-frame temporary fields for the next packet.
    /// </summary>
    public void EmitPacket()
    {
        var packet = new Esp3Packet
        {
            PacketType = PacketType,
            Data = Data,
            OptionalData = Optional
        };
        // C# note: "?." safely fires the event only if at least one listener is subscribed.
        PacketReceived?.Invoke(this, packet);
        ClearCurrentFrameFields();
    }

    /// <summary>
    /// Resets per-frame fields back to empty defaults without clearing buffered unread bytes.
    /// </summary>
    internal void ClearCurrentFrameFields()
    {
        DataLength = 0;
        OptionalLength = 0;
        PacketType = 0;
        CRC8H = 0;
        CRC8D = 0;
        Data = Array.Empty<byte>();
        Optional = Array.Empty<byte>();
        Array.Clear(HeaderBytes);
    }

    /// <summary>
    /// Completely resets the parser state machine, clears any buffered bytes, and returns to <see cref="SyncState"/>.
    /// </summary>
    public void Reset()
    {
        ClearCurrentFrameFields();
        Buffer.Clear();
        CurrentState = new SyncState();
    }
}

