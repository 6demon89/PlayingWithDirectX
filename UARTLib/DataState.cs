// ============================================================================
// File: DataState.cs
// Role in UART / EnOcean Hardware Layer:
//   Collects the exact number of main payload bytes promised by the validated
//   ESP3 header (DataLength). Think of it as "filling a pre-sized crate":
//   once every expected byte arrives, it saves the array on the context and
//   transitions to OptionalState (if OptionalLength > 0) or straight to
//   CrcDataState (if there is no optional metadata).
//
// C# Keywords Used Here:
//   - "private readonly byte[] _data": Pre-allocated array sized to the exact
//     DataLength declared in the ESP3 header.
//   - "public DataState(int length)": Constructor requiring the byte count
//     when entering this state.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Fourth parser state: reads the exact number of main payload bytes declared by <see cref="Esp3ParserContext.DataLength"/>.
/// </summary>
/// <remarks>
/// Allocates a single buffer of exact size <c>length</c> once <see cref="CrcHeaderState"/> has
/// verified the header checksum.
/// </remarks>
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
        // Allocate the exact payload buffer up front based on the validated header length.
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
