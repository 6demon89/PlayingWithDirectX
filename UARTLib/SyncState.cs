// ============================================================================
// File: SyncState.cs
// Role in UART / EnOcean Hardware Layer:
//   The entry state of the ESP3 streaming packet parser. Think of it as a
//   "bouncer at the door" ignoring random line noise or leftover bytes until
//   it spots the official ESP3 start-of-frame marker (0x55), at which point
//   it hands control to HeaderState.
//
// C# Keywords Used Here:
//   - "public class SyncState : IEsp3State": Implements the IEsp3State contract.
//   - "?:": Ternary conditional operator ("condition ? whenTrue : whenFalse").
//   - "this": Refers to the current SyncState instance so it stays put when
//     non-sync bytes arrive without allocating a new object.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Initial parser state: discards bytes until the ESP3 start-of-frame sync byte (<c>0x55</c>) arrives.
/// </summary>
/// <remarks>
/// Implements <see cref="IEsp3State"/> as the idle/resync state of <see cref="Esp3ParserContext"/>.
/// </remarks>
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
        // Advance to HeaderState only when the ESP3 0x55 sync byte arrives; otherwise discard noise and stay here.
        return input == EnOceanConstants.SyncByte ? new HeaderState() : this;
    }
}
