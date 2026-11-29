// ============================================================================
// File: ChecksumEngine.cs
// Role: Generic checksum and CRC (Cyclic Redundancy Check) calculator/verifier
//       used by the JSON-driven protocol engine to protect serial frames
//       against transmission noise or corruption on the UART wire.
// ============================================================================

using System.Collections.Concurrent;
using System.Globalization;

namespace UARTLib.Protocols;

/// <summary>
/// Parameterized checksum and CRC engine supporting CRC-8, CRC-16/Modbus, CRC-16/CCITT, XOR-8, and Sum-8.
/// In serial protocols, a checksum or CRC is a short mathematical fingerprint appended to a packet
/// so the receiver can verify that no bytes were flipped or corrupted in transit.
/// Declared <c>public static class</c>: accessible everywhere, cannot be instantiated with <c>new</c>,
/// and holds only shared helper methods and thread-safe caches.
/// </summary>
public static class ChecksumEngine
{
    // Thread-safe lookup cache mapping (Polynomial, ReflectIn) pairs to precomputed 256-entry CRC-8 tables.
    // "private static readonly" means only this class can access it, one copy exists for the whole app,
    // and the dictionary reference itself cannot be reassigned.
    // The tuple key "(byte Poly, bool ReflectIn)" groups two values without needing a separate class.
    private static readonly ConcurrentDictionary<(byte Poly, bool ReflectIn), byte[]> Crc8Tables = new();

    /// <summary>
    /// Returns how many bytes a checksum occupies on the wire for the given <see cref="ChecksumDefinition"/>.
    /// Returns 0 when no checksum is configured or the algorithm is "None".
    /// </summary>
    /// <param name="def">Optional checksum configuration from a protocol JSON file ("?" means it may be null).</param>
    /// <returns>The checksum size in bytes (0, 1, or 2).</returns>
    public static int GetChecksumByteLength(ChecksumDefinition? def)
    {
        // Guard clause: if no checksum rule was provided or the algorithm name is blank, checksum length is 0 bytes.
        if (def is null || string.IsNullOrWhiteSpace(def.Algorithm))
            return 0;

        // Switch expression ("value switch { ... }"): normalizes the algorithm name to uppercase
        // and maps known names to their byte widths; "_" is the fallback arm for unknown names.
        return def.Algorithm.Trim().ToUpperInvariant() switch
        {
            "NONE" => 0,
            "CRC8" or "CRC-8" or "XOR8" or "SUM8" => 1,
            "CRC16" or "CRC16MODBUS" or "CRC-16-MODBUS" or "CRC16CCITT" or "CRC-16-CCITT" => 2,
            _ => 0
        };
    }

    /// <summary>
    /// Computes the checksum bytes for <paramref name="data"/> using the algorithm specified in <paramref name="def"/>.
    /// Accepts <see cref="ReadOnlySpan{T}"/> (<c>ReadOnlySpan&lt;byte&gt;</c>), a fast, read-only window over
    /// contiguous bytes that avoids copying arrays into new memory.
    /// </summary>
    /// <param name="def">Checksum settings (algorithm name, polynomial, initial value, XOR-out, reflection flags).</param>
    /// <param name="data">The payload or header bytes to compute the checksum over.</param>
    /// <returns>A newly allocated byte array containing the computed checksum (0, 1, or 2 bytes).</returns>
    public static byte[] Compute(ChecksumDefinition? def, ReadOnlySpan<byte> data)
    {
        // Guard clause: return an empty 0-byte array if no algorithm is configured.
        if (def is null || string.IsNullOrWhiteSpace(def.Algorithm))
            return Array.Empty<byte>();

        // Normalize whitespace and casing so JSON values like "crc-8" and "CRC8" match identically.
        string algo = def.Algorithm.Trim().ToUpperInvariant();
        // Dispatch to the specific checksum math routine; throw NotSupportedException for unrecognized names.
        return algo switch
        {
            "NONE" => Array.Empty<byte>(),
            "CRC8" or "CRC-8" => new[] { ComputeCrc8(def, data) },
            "XOR8" => new[] { ComputeXor8(def, data) },
            "SUM8" => new[] { ComputeSum8(def, data) },
            "CRC16" or "CRC16MODBUS" or "CRC-16-MODBUS" => ComputeCrc16Modbus(data),
            "CRC16CCITT" or "CRC-16-CCITT" => ComputeCrc16Ccitt(def, data),
            _ => throw new NotSupportedException($"Unsupported checksum algorithm '{def.Algorithm}'.")
        };
    }

    /// <summary>
    /// Verifies that <paramref name="actualChecksum"/> received from the wire matches the checksum
    /// computed locally over <paramref name="data"/>.
    /// </summary>
    /// <param name="def">Checksum definition, or null if no checksum is used.</param>
    /// <param name="data">The received data bytes covered by the checksum.</param>
    /// <param name="actualChecksum">The checksum bytes read from the incoming frame.</param>
    /// <returns><c>true</c> if the checksum matches (or no checksum is required); otherwise <c>false</c>.</returns>
    public static bool Verify(ChecksumDefinition? def, ReadOnlySpan<byte> data, ReadOnlySpan<byte> actualChecksum)
    {
        // Determine how many checksum bytes are expected for this algorithm.
        int expectedLen = GetChecksumByteLength(def);
        // If 0 bytes are expected ("None"), verification automatically passes.
        if (expectedLen == 0)
            return true;
        // If the caller supplied the wrong number of checksum bytes, verification fails immediately.
        if (actualChecksum.Length != expectedLen)
            return false;

        // Compute what the checksum should be and compare byte-for-byte with SequenceEqual.
        byte[] expected = Compute(def, data);
        return actualChecksum.SequenceEqual(expected);
    }

    /// <summary>
    /// Computes an 8-bit CRC using configurable polynomial, initial seed, bit-reflection, and final XOR mask.
    /// </summary>
    /// <param name="def">CRC-8 parameter definition.</param>
    /// <param name="data">Input bytes to process.</param>
    /// <returns>The single-byte CRC-8 result.</returns>
    private static byte ComputeCrc8(ChecksumDefinition def, ReadOnlySpan<byte> data)
    {
        // Parse hex configuration strings with standard CRC-8 defaults (poly 0x07, init 0x00, xorOut 0x00).
        byte poly = ParseByteHex(def.PolynomialHex, 0x07);
        byte init = ParseByteHex(def.InitHex, 0x00);
        byte xorOut = ParseByteHex(def.XorOutHex, 0x00);

        // Fast path: standard EnOcean ESP3 CRC-8 (poly 0x07, no init, no xorOut, no reflection)
        // delegates to the precomputed Crc8Calculator lookup table.
        if (poly == 0x07 && init == 0x00 && xorOut == 0x00 && !def.ReflectIn && !def.ReflectOut)
            return Crc8Calculator.CalculateCrc(data);

        // Fetch or build (once per polynomial/reflection combination) a 256-byte lookup table.
        // The "static key => ..." lambda avoids allocating a closure object on every call.
        byte[] table = Crc8Tables.GetOrAdd((poly, def.ReflectIn), static key => BuildCrc8Table(key.Poly, key.ReflectIn));
        byte crc = init;
        // Feed each byte into the CRC state via table lookup: XOR current CRC with input byte (reversed if ReflectIn).
        for (int i = 0; i < data.Length; i++)
        {
            byte b = def.ReflectIn ? ReverseBits(data[i]) : data[i];
            crc = table[crc ^ b];
        }
        // Apply output bit reflection if ReflectOut differs from ReflectIn.
        if (def.ReflectOut != def.ReflectIn)
            crc = ReverseBits(crc);
        // Apply final XOR mask ("^" is bitwise exclusive-OR) and cast back to byte.
        return (byte)(crc ^ xorOut);
    }

    /// <summary>
    /// Builds a 256-entry lookup table for fast byte-at-a-time CRC-8 calculation.
    /// </summary>
    /// <param name="poly">8-bit generator polynomial (e.g., 0x07).</param>
    /// <param name="reflect">Reserved flag carried in the cache key.</param>
    /// <returns>A 256-byte CRC-8 table.</returns>
    private static byte[] BuildCrc8Table(byte poly, bool reflect)
    {
        // "var" lets the compiler infer the type (byte[]) from the right-hand side.
        var table = new byte[256];
        // Precompute the CRC remainder for every possible 8-bit byte value (0..255).
        for (int i = 0; i < 256; i++)
        {
            byte crc = (byte)i;
            // Process all 8 bits from MSB (most-significant bit, 0x80) to LSB.
            for (int bit = 0; bit < 8; bit++)
                // If the top bit (0x80) is 1, shift left by 1 and XOR with the polynomial; otherwise just shift left.
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ poly) : (byte)(crc << 1);
            table[i] = crc;
        }
        // Discard parameter cleanly ("_" discard) to avoid unused-parameter warnings while keeping cache key signature.
        _ = reflect;
        return table;
    }

    /// <summary>
    /// Computes an 8-bit XOR checksum by XORing every byte together starting from <c>InitHex</c>.
    /// </summary>
    /// <param name="def">Checksum definition supplying optional InitHex and XorOutHex.</param>
    /// <param name="data">Input bytes to XOR.</param>
    /// <returns>Single-byte XOR-8 checksum.</returns>
    private static byte ComputeXor8(ChecksumDefinition def, ReadOnlySpan<byte> data)
    {
        byte acc = ParseByteHex(def.InitHex, 0x00);
        // Combine every byte using bitwise XOR (^=).
        for (int i = 0; i < data.Length; i++)
            acc ^= data[i];
        return (byte)(acc ^ ParseByteHex(def.XorOutHex, 0x00));
    }

    /// <summary>
    /// Computes an 8-bit modular arithmetic sum checksum (wrapping around 256) over all bytes.
    /// </summary>
    /// <param name="def">Checksum definition supplying optional InitHex and XorOutHex.</param>
    /// <param name="data">Input bytes to sum.</param>
    /// <returns>Single-byte Sum-8 checksum.</returns>
    private static byte ComputeSum8(ChecksumDefinition def, ReadOnlySpan<byte> data)
    {
        byte sum = ParseByteHex(def.InitHex, 0x00);
        // Add each byte modulo 256; "unchecked" tells C# that 8-bit overflow wraparound is intentional.
        for (int i = 0; i < data.Length; i++)
            sum = unchecked((byte)(sum + data[i]));
        return (byte)(sum ^ ParseByteHex(def.XorOutHex, 0x00));
    }

    /// <summary>
    /// Computes the standard 16-bit CRC-16/Modbus checksum (polynomial 0xA001 reflected, init 0xFFFF,
    /// returned in little-endian byte order: low byte first, high byte second).
    /// </summary>
    /// <param name="data">Input bytes to process.</param>
    /// <returns>2-byte CRC-16/Modbus array in little-endian order.</returns>
    private static byte[] ComputeCrc16Modbus(ReadOnlySpan<byte> data)
    {
        // "ushort" is an unsigned 16-bit integer (0..65535); Modbus seeds it to all 1s (0xFFFF).
        ushort crc = 0xFFFF;
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            // Process 8 bits LSB-first (checking bit 0 with mask 0x0001 and shifting right ">> 1").
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x0001) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        // Modbus standard transmits CRC16 little-endian (low byte first)
        return new[] { (byte)(crc & 0xFF), (byte)(crc >> 8) };
    }

    /// <summary>
    /// Computes a 16-bit CRC-16/CCITT checksum (default polynomial 0x1021, init 0xFFFF,
    /// returned in big-endian byte order: high byte first, low byte second).
    /// </summary>
    /// <param name="def">Checksum definition supplying optional PolynomialHex, InitHex, and XorOutHex.</param>
    /// <param name="data">Input bytes to process.</param>
    /// <returns>2-byte CRC-16/CCITT array in big-endian order.</returns>
    private static byte[] ComputeCrc16Ccitt(ChecksumDefinition def, ReadOnlySpan<byte> data)
    {
        ushort crc = ParseUInt16Hex(def.InitHex, 0xFFFF);
        ushort poly = ParseUInt16Hex(def.PolynomialHex, 0x1021);
        for (int i = 0; i < data.Length; i++)
        {
            // Align the incoming byte with the upper 8 bits of the 16-bit CRC register ("<< 8").
            crc ^= (ushort)(data[i] << 8);
            // Process 8 bits MSB-first (checking top bit 0x8000 and shifting left "<< 1").
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ poly) : (ushort)(crc << 1);
        }
        crc ^= ParseUInt16Hex(def.XorOutHex, 0x0000);
        // Return big-endian: high byte (crc >> 8) followed by low byte (crc & 0xFF).
        return new[] { (byte)(crc >> 8), (byte)(crc & 0xFF) };
    }

    /// <summary>
    /// Parses a hex string (e.g. "07" or "0x07") into an 8-bit <c>byte</c>, returning <paramref name="fallback"/> if invalid.
    /// </summary>
    /// <param name="hex">Hexadecimal string, possibly null or containing spaces/separators.</param>
    /// <param name="fallback">Default byte value used when parsing fails.</param>
    /// <returns>Parsed byte or fallback.</returns>
    private static byte ParseByteHex(string? hex, byte fallback)
    {
        string clean = ProtocolDefinitionLoader.CleanHex(hex);
        // TryParse writes the parsed value into "out byte val" and returns true on success.
        return byte.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte val) ? val : fallback;
    }

    /// <summary>
    /// Parses a hex string (e.g. "1021") into a 16-bit <c>ushort</c>, returning <paramref name="fallback"/> if invalid.
    /// </summary>
    /// <param name="hex">Hexadecimal string, possibly null or containing spaces/separators.</param>
    /// <param name="fallback">Default 16-bit value used when parsing fails.</param>
    /// <returns>Parsed <c>ushort</c> or fallback.</returns>
    private static ushort ParseUInt16Hex(string? hex, ushort fallback)
    {
        string clean = ProtocolDefinitionLoader.CleanHex(hex);
        return ushort.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort val) ? val : fallback;
    }

    /// <summary>
    /// Reverses the bit order of an 8-bit byte (bit 0 swaps with bit 7, bit 1 with bit 6, etc.),
    /// used for reflected CRC variants.
    /// </summary>
    /// <param name="b">Input byte.</param>
    /// <returns>Bit-reversed byte.</returns>
    private static byte ReverseBits(byte b)
    {
        byte res = 0;
        // Shift result left to make room, copy the lowest bit of b (b & 1), then shift b right to advance.
        for (int i = 0; i < 8; i++)
        {
            res = (byte)((res << 1) | (b & 1));
            b >>= 1;
        }
        return res;
    }
}

