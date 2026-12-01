// ============================================================================
// File: Esp3ParserContext.cs
// Role in UART / EnOcean Hardware Layer:
//   The "workbench and conveyor belt" for the ESP3 streaming packet parser.
//   Callers feed raw UART byte chunks into Feed(...); Esp3ParserContext queues
//   them in FIFO order, steps them through CurrentState (Sync -> Header ->
//   Header CRC -> Data -> Optional -> Data CRC), tracks CRC error counters,
//   handles resynchronization on false 0x55 bytes, and raises PacketReceived
//   whenever a complete, verified Esp3Packet emerges.
//
// C# Keywords Used Here:
//   - "event EventHandler<Esp3Packet>?": A nullable publish/subscribe event
//     notifying listeners whenever a valid packet is parsed.
//   - "Queue<byte>": First-In-First-Out byte queue preserving stream order.
//   - "internal": Accessible across files in UARTLib (such as state classes),
//     but hidden from external projects.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Holds the active state machine, incoming byte queue, decoded frame fields, and error statistics
/// for parsing an ESP3 byte stream into <see cref="Esp3Packet"/> events.
/// </summary>
/// <remarks>
/// Coordinates the <see cref="IEsp3State"/> implementations (<see cref="SyncState"/>,
/// <see cref="HeaderState"/>, <see cref="CrcHeaderState"/>, <see cref="DataState"/>,
/// <see cref="OptionalState"/>, and <see cref="CrcDataState"/>) across fragmented UART reads.
/// </remarks>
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
        // Enqueue the single incoming byte and run the state machine until the queue empties.
        Buffer.Enqueue(b);
        ProcessBuffer();
    }

    /// <summary>
    /// Feeds a byte array chunk from the serial stream into the parser.
    /// </summary>
    /// <param name="data">The byte array received from UART.</param>
    public void Feed(byte[] data)
    {
        // Validate non-null input and forward to the ReadOnlySpan<byte> overload.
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
        // Feed one byte at a time to the active state and update CurrentState with each returned transition.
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
        // Preserve already queued bytes AFTER the replayed header/crc bytes.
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
        // Construct the verified Esp3Packet from the accumulated frame fields.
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
        // Reset frame-specific lengths, checksums, and payload references while leaving Buffer intact.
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
        // Wipe partial frame state, discard queued bytes, and return to the initial SyncState.
        ClearCurrentFrameFields();
        Buffer.Clear();
        CurrentState = new SyncState();
    }
}
