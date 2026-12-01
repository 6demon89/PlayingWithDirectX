// ============================================================================
// File: IEsp3State.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the State Machine contract for the ESP3 streaming byte parser.
//   Think of it as a "relay baton interface": each state (Sync, Header,
//   Header CRC, Data, Optional, Data CRC) implements Handle(context, input)
//   to inspect one incoming byte and return whichever state should handle the
//   very next byte.
//
// C# Keywords Used Here:
//   - "public interface": Defines a method contract without implementation so
//     multiple parser state classes can be swapped seamlessly at runtime.
//   - "byte": An 8-bit unsigned integer (0..255) representing one raw UART byte.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Contract for a single step in the ESP3 streaming packet parser state machine.
/// </summary>
/// <remarks>
/// Each state consumes one byte at a time from <see cref="Esp3ParserContext"/> and returns either
/// itself (to keep collecting bytes in the same section) or the next state in the ESP3 frame sequence.
/// </remarks>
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
