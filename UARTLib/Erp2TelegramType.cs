// ============================================================================
// File: Erp2TelegramType.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the Erp2TelegramType enum representing the 4-bit Telegram Type
//   field (bits 3..0) inside an EnOcean Radio Protocol 2 (ERP2) header byte.
//
// Everyday Analogy:
//   Classic ERP1 spends a whole byte (8 bits) on RORG codes like 0xF6 or 0xA5.
//   Compact ERP2 squeezes the most common message types into just 4 bits
//   (numbers 0x00..0x0F) inside the main header byte, and Erp2TelegramType
//   maps each compact 4-bit number back to its familiar meaning (RPS, 1BS,
//   4BS, VLD, UTE, Secure, or Extended).
//
// C# Language Notes for Beginners:
//   - "public enum Erp2TelegramType : byte": Stores each 4-bit code in a byte
//     so it can be masked directly from the lower nibble ("header & 0x0F").
// ============================================================================

namespace UARTLib;

/// <summary>
/// ERP2 Telegram Type field (Header bits 3..0).
/// </summary>
/// <remarks>
/// Compact 4-bit category codes carried inside the first byte of every ERP2 radio frame.
/// </remarks>
public enum Erp2TelegramType : byte
{
    /// <summary>Repeated Switch Communication (maps to ERP1 RORG 0xF6).</summary>
    Rps = 0x00,
    /// <summary>1-Byte Sensor telegram (maps to ERP1 RORG 0xD5).</summary>
    OneBs = 0x01,
    /// <summary>4-Byte Sensor telegram (maps to ERP1 RORG 0xA5).</summary>
    FourBs = 0x02,
    /// <summary>Smart Ack Signal telegram (maps to ERP1 RORG 0xD0).</summary>
    SmartAckSignal = 0x03,
    /// <summary>Variable Length Data telegram (maps to ERP1 RORG 0xD2).</summary>
    Vld = 0x04,
    /// <summary>Universal Teach-In telegram (maps to ERP1 RORG 0xD4).</summary>
    Ute = 0x05,
    /// <summary>Generic ERP2 Teach-In telegram.</summary>
    TeachIn = 0x06,
    /// <summary>Secure telegram (maps to ERP1 RORG 0x30).</summary>
    Sec = 0x07,
    /// <summary>Secure Teach-In telegram (maps to ERP1 RORG 0x35).</summary>
    SecTeachIn = 0x08,
    /// <summary>Secure Encapsulated telegram (maps to ERP1 RORG 0x31).</summary>
    SecEncaps = 0x09,
    /// <summary>Extended telegram type (next byte specifies the extended type code).</summary>
    Extended = 0x0F
}
