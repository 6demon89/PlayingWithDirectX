// ============================================================================
// File: CrcHeaderState.cs
// Role in UART / EnOcean Hardware Layer:
//   Validates the 1-byte header checksum (CRC8H) right after the 4 header bytes.
//   Think of it as a "security checkpoint": if the checksum matches and the
//   frame isn't empty, it routes to DataState (or OptionalState if DataLength
//   is 0). If the checksum fails, it assumes the earlier 0x55 byte was random
//   noise or payload data, increments HeaderCrcErrors, replays the candidate
//   bytes so a real 0x55 inside them isn't skipped, and returns to SyncState.
//
// C# Keywords Used Here:
//   - "public class CrcHeaderState : IEsp3State": Implements IEsp3State.
//   - "Array.Empty<byte>()": Returns a shared zero-length byte array without
//     allocating new heap memory.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Third parser state: validates the 1-byte header checksum (<c>CRC8H</c>) before allocating payload buffers.
/// </summary>
/// <remarks>
/// Enforces ESP3 framing rules: <c>CRC8H</c> must match the 4 header bytes and total payload length
/// (<c>DataLength + OptionalLength</c>) must be greater than zero.
/// </remarks>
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
        // Record the received header CRC and compute the expected CRC-8 over the 4 header bytes.
        ctx.CRC8H = input;
        byte expectedCrc = Crc8Calculator.CalculateCrc(ctx.HeaderBytes);

        // ESP3 requires valid CRC8H and non-zero total payload (DataLength + OptionalLength > 0).
        if (expectedCrc != ctx.CRC8H || (ctx.DataLength == 0 && ctx.OptionalLength == 0))
        {
            ctx.HeaderCrcErrors++;
            // Replay header bytes + crc byte so any embedded 0x55 sync byte is not lost.
            ctx.RequeueForResync(ctx.HeaderBytes, input);
            ctx.ClearCurrentFrameFields();
            return new SyncState();
        }

        // If the frame has main Data bytes, read them next.
        if (ctx.DataLength > 0)
            return new DataState(ctx.DataLength);

        // DataLength == 0 and OptionalLength > 0: skip DataState and read OptionalData directly.
        ctx.Data = Array.Empty<byte>();
        return new OptionalState(ctx.OptionalLength);
    }
}
