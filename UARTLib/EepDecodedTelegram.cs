// ============================================================================
// File: EepDecodedTelegram.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the EepDecodedTelegram class, the complete human-readable result
//   returned after decoding an incoming ESP3, ERP1, or ERP2 EnOcean packet.
//
// Everyday Analogy:
//   If raw radio bytes are a sealed envelope written in Morse code, then
//   EepDecodedTelegram is the opened, translated letter sitting on your desk—
//   showing who sent it (SenderHex), who it was for (DestinationHex), how
//   loud the radio signal was (RssiDbm), a one-line summary, and a tidy list
//   of every measurement inside (Fields).
//
// C# Language Notes for Beginners:
//   - "public sealed class": A class that cannot be subclassed ("sealed").
//   - "{ get; init; }": Init-only properties can be set only when creating the
//     object (via object initializer syntax) and become read-only afterward.
//   - "IReadOnlyList<EepFieldValue>": Exposes a read-only view of the decoded
//     fields so callers can iterate them without accidentally modifying them.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Full decoded representation of any ESP3 / ERP1 / ERP2 / EEP telegram.
/// </summary>
/// <remarks>
/// Produced by <see cref="EepRegistry.DecodeEsp3"/> and <see cref="EepRegistry.DecodeRadio"/>
/// to give UI screens, loggers, and automation pipelines a unified, immutable snapshot
/// of both radio metadata and physical sensor readings.
/// </remarks>
public sealed class EepDecodedTelegram
{
    /// <summary>Gets the source protocol layer (<c>"ERP1"</c>, <c>"ERP2"</c>, or <c>"ESP3"</c>).</summary>
    public string Protocol { get; init; } = "ESP3";

    /// <summary>Gets the RORG or PacketType formatted as hex (for example, <c>"0xA5"</c>).</summary>
    public string RorgHex { get; init; } = string.Empty;

    /// <summary>Gets the friendly RORG or PacketType name (for example, <c>"FourBs"</c>).</summary>
    public string RorgName { get; init; } = string.Empty;

    /// <summary>Gets the resolved EEP profile identifier (for example, <c>"A5-04-01"</c>).</summary>
    public string ProfileId { get; init; } = string.Empty;

    /// <summary>Gets the human-readable title of the resolved profile.</summary>
    public string ProfileTitle { get; init; } = string.Empty;

    /// <summary>Gets the uppercase hexadecimal sender/originator radio ID.</summary>
    public string SenderHex { get; init; } = string.Empty;

    /// <summary>Gets the uppercase hexadecimal destination radio ID (<c>"FFFFFFFF"</c> for broadcast).</summary>
    public string DestinationHex { get; init; } = "FFFFFFFF";

    /// <summary>Gets the received radio signal strength in dBm (<c>null</c> for non-radio or unavailable).</summary>
    public int? RssiDbm { get; init; }

    /// <summary>Gets the trailing status byte from the packet.</summary>
    public byte StatusByte { get; init; }

    /// <summary>Gets a value indicating whether this packet was a Teach-In pairing telegram.</summary>
    public bool IsTeachIn { get; init; }

    /// <summary>Gets the EEP profile code learned from a 4BS or UTE Teach-In telegram, if any.</summary>
    public string? LearnedProfileId { get; init; }

    /// <summary>Gets a concise one-line human-readable summary of the decoded telegram.</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>Gets the structured list of individual decoded fields and measurements.</summary>
    public IReadOnlyList<EepFieldValue> Fields { get; init; } = Array.Empty<EepFieldValue>();
}
