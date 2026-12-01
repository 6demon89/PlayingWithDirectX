// ============================================================================
// File: OptionalState.cs
// Role in UART / EnOcean Hardware Layer:
//   Collects the trailing OptionalData bytes declared by the ESP3 header
//   (such as sub-telegram count, destination radio ID, and RSSI signal
//   strength). Once all optional bytes are collected, it hands off to
//   CrcDataState to verify the final payload checksum.
//
// C# Keywords Used Here:
//   - "private readonly byte[] _optional": Pre-sized buffer matching the
//     header's OptionalLength (1..255 bytes).
//   - "public OptionalState(int length)": Constructor taking the expected
//     number of optional bytes.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Fifth parser state: reads the exact number of optional metadata bytes declared by <see cref="Esp3ParserContext.OptionalLength"/>.
/// </summary>
/// <remarks>
/// Entered after <see cref="DataState"/> (or directly from <see cref="CrcHeaderState"/> when <c>DataLength == 0</c>)
/// whenever <c>OptionalLength &gt; 0</c>.
/// </remarks>
public class OptionalState : IEsp3State
{
    // Exact-sized buffer for incoming OptionalData bytes and current write index.
    private readonly byte[] _optional;
    private int _index;

    /// <summary>
    /// Initializes a new <see cref="OptionalState"/> expecting <paramref name="length"/> optional bytes.
    /// </summary>
    /// <param name="length">Number of OptionalData bytes specified by the ESP3 header.</param>
    public OptionalState(int length)
    {
        // Allocate the exact optional-data buffer declared by the validated header.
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
