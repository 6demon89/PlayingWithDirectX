// ============================================================================
// File: CrcDataState.cs
// Role in UART / EnOcean Hardware Layer:
//   The final checkpoint in the ESP3 streaming parser. It reads the trailing
//   CRC8D checksum byte and verifies it against the combined Data + Optional
//   bytes. If valid, it tells Esp3ParserContext to emit the completed
//   Esp3Packet; if corrupted, it counts a DataCrcError and discards the frame.
//   Either way, it returns to SyncState to watch for the next packet.
//
// C# Keywords Used Here:
//   - "Buffer.BlockCopy": Fast low-level byte array copy used to concatenate
//     Data and OptionalData into a single buffer for CRC calculation.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Final parser state: validates the trailing payload checksum (<c>CRC8D</c>) and emits the completed <see cref="Esp3Packet"/>.
/// </summary>
/// <remarks>
/// Computes CRC-8 across <see cref="Esp3ParserContext.Data"/> immediately followed by
/// <see cref="Esp3ParserContext.Optional"/>, then always returns a fresh <see cref="SyncState"/>.
/// </remarks>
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
        // Store the incoming CRC8D byte for diagnostics.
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
