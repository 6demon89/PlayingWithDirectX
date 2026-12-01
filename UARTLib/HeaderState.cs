// ============================================================================
// File: HeaderState.cs
// Role in UART / EnOcean Hardware Layer:
//   Collects the 4-byte ESP3 frame header immediately following the 0x55 sync
//   byte. Think of it as "reading the shipping label": bytes 0..1 declare how
//   many main Data bytes follow, byte 2 declares how many Optional bytes
//   follow, and byte 3 declares the PacketType. Once all 4 bytes arrive, it
//   hands off to CrcHeaderState to verify the label wasn't corrupted by noise.
//
// C# Keywords Used Here:
//   - "private readonly byte[] _header": A fixed 4-byte buffer owned by this
//     state instance; "readonly" prevents replacing the array reference.
//   - "<< 8" / "|": Bit-shift and bitwise-OR operators that combine two 8-bit
//     bytes (high byte and low byte) into one 16-bit big-endian length.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Second parser state: collects the 4-byte ESP3 header (2-byte DataLength, 1-byte OptionalLength, 1-byte PacketType).
/// </summary>
/// <remarks>
/// Saves the raw 4 header bytes onto <see cref="Esp3ParserContext.HeaderBytes"/> so
/// <see cref="CrcHeaderState"/> can verify <c>CRC8H</c> and resync if the header was a false <c>0x55</c>.
/// </remarks>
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

        // Move to header CRC validation before allocating any payload buffers.
        return new CrcHeaderState();
    }
}
