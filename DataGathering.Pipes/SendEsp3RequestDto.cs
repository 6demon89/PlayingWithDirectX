// ============================================================================
// File: SendEsp3RequestDto.cs
// Role: Data Transfer Object (`SendEsp3RequestDto`) requesting CoreService to
//       transmit an arbitrary ESP3 packet through a specific dongle.
//
// How Named Pipes IPC works in this solution:
//   When DataGathering.WPF (or a CLI tool) wants a dongle to send a low-level
//   ESP3 frame — either by specifying PacketType + DataHex or by providing an
//   entire pre-built RawFrameHex — it fills out SendEsp3RequestDto, wraps it
//   in a PipeEnvelope with action `PipeActions.SendEsp3`, and sends it over
//   the Named Pipe to CoreService, which writes the bytes to the hardware and
//   optionally returns the dongle's reply Esp3PacketDto.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   `byte` (0-255 integer), nullable `string?` (optional hex strings that can
//   be null), `bool` (true/false flag), and default property initializers
//   (`= true`, `= 1000`).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO for requesting CoreService to send an arbitrary ESP3 packet through a dongle.
/// </summary>
public sealed class SendEsp3RequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ESP3 packet type byte.</summary>
    public byte PacketType { get; set; }

    /// <summary>Gets or sets the optional main data payload in hex.</summary>
    public string? DataHex { get; set; }

    /// <summary>Gets or sets the optional ESP3 optional-data section in hex.</summary>
    public string? OptionalDataHex { get; set; }

    /// <summary>Gets or sets a complete pre-built raw ESP3 frame in hex (overrides DataHex/PacketType if supplied).</summary>
    public string? RawFrameHex { get; set; }

    /// <summary>Gets or sets whether CoreService should wait for a response packet from the dongle.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets how long in milliseconds to wait for the dongle response.</summary>
    public int TimeoutMs { get; set; } = 1000;
}
