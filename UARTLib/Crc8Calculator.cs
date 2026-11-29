// ============================================================================
// File: Crc8Calculator.cs
// Role in UART / EnOcean Hardware Layer:
//   Computes the 8-bit Cyclic Redundancy Check (CRC-8) checksum required by
//   the EnOcean Serial Protocol 3 (ESP3). Every ESP3 packet sent over UART
//   (Universal Asynchronous Receiver-Transmitter) includes two CRC-8 bytes:
//   one protecting the 4-byte header (CRC8H) and one protecting the payload
//   (CRC8D), ensuring corrupted bytes from electrical noise are detected.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Calculates EnOcean ESP3 CRC-8 checksums (polynomial 0x07, initial value 0x00).
/// </summary>
/// <remarks>
/// C# note: <c>public static class</c> means this class is accessible everywhere and
/// cannot be instantiated with <c>new</c>; you call its methods directly on the class name.
/// </remarks>
public static class Crc8Calculator
{
    /// <summary>
    /// Precomputed 256-entry lookup table used to calculate CRC-8 checksums one byte at a time
    /// instead of looping over every bit on each call.
    /// </summary>
    // C# note: "private static readonly" means only this class can see it, one copy exists
    // for the whole program, and the field reference cannot be reassigned after startup.
    private static readonly byte[] LookupTable = CreateLookupTable();

    /// <summary>
    /// Builds the 256-byte CRC-8 lookup table using the standard EnOcean polynomial (0x07).
    /// </summary>
    /// <returns>An array of 256 precomputed CRC-8 remainder bytes, indexed 0 through 255.</returns>
    private static byte[] CreateLookupTable()
    {
        // Allocate an array of 256 bytes (one slot for every possible 8-bit byte value 0x00..0xFF).
        var table = new byte[256];

        // Compute the 8-bit CRC remainder for every possible starting byte value.
        for (int i = 0; i < 256; i++)
        {
            // Cast the loop counter from 32-bit int to 8-bit byte.
            byte crc = (byte)i;

            // Process all 8 bits of the byte, from most-significant bit down to least-significant bit.
            for (int bit = 0; bit < 8; bit++)
            {
                // Check if the highest bit (0x80 = binary 1000_0000) is 1 using bitwise AND (&).
                // Shift left by 1 bit (crc << 1); if the top bit was 1, XOR (^ 0x07) with the polynomial.
                // C# note: "condition ? valueIfTrue : valueIfFalse" is a compact inline if/else (ternary).
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
            }

            // Store the finished CRC byte for input value i.
            table[i] = crc;
        }

        return table;
    }

    /// <summary>
    /// Calculates the EnOcean ESP3 CRC-8 checksum for a managed byte array.
    /// </summary>
    /// <param name="data">The byte array whose checksum should be computed.</param>
    /// <returns>The 8-bit CRC-8 checksum byte.</returns>
    public static byte CalculateCrc(byte[] data)
    {
        // Guard clause: throw an ArgumentNullException immediately if the caller passed null.
        ArgumentNullException.ThrowIfNull(data);

        // Cast the byte[] to ReadOnlySpan<byte> (a zero-allocation, read-only view of memory)
        // and forward to the span-based overload below so the logic is not duplicated.
        return CalculateCrc((ReadOnlySpan<byte>)data);
    }

    /// <summary>
    /// Calculates the EnOcean ESP3 CRC-8 checksum over a contiguous span of bytes without allocating memory.
    /// </summary>
    /// <param name="data">
    /// A <c>ReadOnlySpan&lt;byte&gt;</c> representing a read-only window into a byte array, stack buffer, or slice.
    /// </param>
    /// <returns>The 8-bit CRC-8 checksum byte.</returns>
    public static byte CalculateCrc(ReadOnlySpan<byte> data)
    {
        // ESP3 specifies an initial CRC seed value of 0x00.
        byte crc = 0;

        // Walk through every byte in the span, folding each byte into the running CRC via the lookup table.
        for (int i = 0; i < data.Length; i++)
        {
            // XOR (^) the running crc with the next input byte to get an index (0..255) into LookupTable.
            crc = LookupTable[crc ^ data[i]];
        }

        // Return the final 8-bit checksum.
        return crc;
    }
}

