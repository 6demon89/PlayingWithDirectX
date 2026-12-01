// ============================================================================
// File: ConverterHelper.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the ConverterHelper static utility class for converting 4-byte
//   raw UART / EnOcean radio payloads into 32-bit unsigned integers (uint).
//
// Everyday Analogy:
//   Serial ports and wireless chips transmit numbers one single byte (8 bits)
//   at a time—like shipping a 4-digit passcode in four separate envelopes.
//   Depending on the device, envelope #1 might hold either the lowest digit
//   ("little-endian") or the highest digit ("big-endian"). ConverterHelper
//   glues those four envelopes back into a single 32-bit number.
//
// C# Language Notes for Beginners:
//   - "public static class": A utility container class that cannot be
//     instantiated with "new"; you call ConverterHelper.ConvertBytesToUint(...).
//   - "uint": A 32-bit unsigned integer (0 to 4,294,967,295).
//   - "ReadOnlySpan<byte>": A lightweight, zero-allocation window over 4 bytes
//     in memory without copying an array.
//   - Bitwise shift ("<<") and OR ("|"): Slide each byte into its 8-bit lane
//     (bits 0..7, 8..15, 16..23, 24..31) and merge them together.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Utility helpers for combining 4 raw bytes into a 32-bit unsigned integer (<c>uint</c>).
/// </summary>
/// <remarks>
/// Provides both little-endian and big-endian decoders so hardware drivers can parse
/// multi-byte counters, radio IDs, and chip versions consistently.
/// </remarks>
public static class ConverterHelper
{
    /// <summary>
    /// Converts a 4-byte little-endian array (least-significant byte at index 0) into a 32-bit <c>uint</c>.
    /// </summary>
    /// <remarks>
    /// Validates that <paramref name="bytes"/> is non-null and has length 4, then packs
    /// <c>bytes[0]</c> into the lowest 8 bits up to <c>bytes[3]</c> in the highest 8 bits.
    /// </remarks>
    /// <param name="bytes">A 4-byte array to convert.</param>
    /// <returns>The combined 32-bit unsigned integer.</returns>
    public static uint ConvertBytesToUint(byte[] bytes)
    {
        // Guard against null or wrong-length arrays before indexing bytes[0..3].
        if (bytes is null)
            throw new ArgumentNullException(nameof(bytes), "Provided arguments are empty.");
        if (bytes.Length != 4)
            throw new ArgumentException("Byte array length must be exactly 4.", nameof(bytes));

        // Shift each byte into its 8-bit lane (0, 8, 16, 24 bits left) and combine them with bitwise OR (|).
        return (uint)((bytes[0]) | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24));
    }

    /// <summary>
    /// Converts a 4-byte big-endian span (most-significant byte at index 0, standard in network/EnOcean IDs) into a <c>uint</c>.
    /// </summary>
    /// <remarks>
    /// Validates that <paramref name="bytes"/> has length 4, then places <c>bytes[0]</c> in bits 24..31
    /// down to <c>bytes[3]</c> in bits 0..7.
    /// </remarks>
    /// <param name="bytes">A 4-byte <c>ReadOnlySpan&lt;byte&gt;</c> in big-endian byte order.</param>
    /// <returns>The combined 32-bit unsigned integer.</returns>
    public static uint ConvertBytesToUintBigEndian(ReadOnlySpan<byte> bytes)
    {
        // Ensure exactly 4 bytes (32 bits) were provided.
        if (bytes.Length != 4)
            throw new ArgumentException("Byte span length must be exactly 4.", nameof(bytes));

        // Put bytes[0] in the highest bits (24..31) down to bytes[3] in the lowest bits (0..7).
        return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
    }
}
