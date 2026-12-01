// ============================================================================
// File: ChecksumDefinition.cs
// Role: JSON configuration describing how a frame checksum or CRC (Cyclic
//       Redundancy Check) should be calculated and verified.
//       Think of a checksum like a "tamper-evident seal" on a serial packet:
//       the sender runs a math formula over the bytes and attaches the result,
//       and the receiver runs the exact same formula to confirm no bits flipped.
// C# Keywords Used:
//   - public: Visible to ChecksumEngine, frame codecs, and JSON serializers.
//   - sealed: Prevents inheritance from this configuration class.
//   - bool: Boolean flags controlling bit-reflection options in CRC math.
// ============================================================================

namespace UARTLib.Protocols;

/// <summary>
/// Parameters configuring a checksum/CRC calculation in <see cref="ChecksumEngine"/>.
/// </summary>
/// <remarks>
/// Supports simple sums/XORs as well as parameterized CRC-8 and CRC-16 variants.
/// </remarks>
public sealed class ChecksumDefinition
{
    /// <summary>Algorithm identifier: "None", "CRC8", "XOR8", "Sum8", "CRC16Modbus", or "CRC16CCITT".</summary>
    /// <remarks>Defaults to <c>"None"</c>, meaning no checksum bytes are emitted or checked.</remarks>
    public string Algorithm { get; set; } = "None";

    /// <summary>Hexadecimal generator polynomial (for CRC algorithms).</summary>
    /// <remarks>Defaults to <c>"07"</c> (standard CRC-8-CCITT / EnOcean ESP3 polynomial).</remarks>
    public string PolynomialHex { get; set; } = "07";

    /// <summary>Hexadecimal initial seed value.</summary>
    /// <remarks>Loaded into the CRC register before processing the first input byte.</remarks>
    public string InitHex { get; set; } = "00";

    /// <summary>Hexadecimal final XOR mask applied to the finished checksum.</summary>
    /// <remarks>Defaults to <c>"00"</c> (no final inversion).</remarks>
    public string XorOutHex { get; set; } = "00";

    /// <summary>If <c>true</c>, input bytes have their bit order reversed before entering the CRC.</summary>
    /// <remarks>Required by LSB-first CRC standards such as Modbus CRC-16.</remarks>
    public bool ReflectIn { get; set; }

    /// <summary>If <c>true</c>, the final CRC register has its bit order reversed before XorOut.</summary>
    /// <remarks>Applied after processing all bytes and prior to applying <see cref="XorOutHex"/>.</remarks>
    public bool ReflectOut { get; set; }
}
