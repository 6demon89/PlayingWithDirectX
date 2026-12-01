// ============================================================================
// File: ProtocolProfileInfoDto.cs
// Role: Data Transfer Object (`ProtocolProfileInfoDto`) describing metadata
//       for a serial/radio protocol profile loaded by CoreService.
//
// How Named Pipes IPC works in this solution:
//   CoreService supports pluggable JSON protocol profiles (not just ESP3,
//   but also custom UART framing modes and baud rates). CoreService sends
//   ProtocolProfileInfoDto over the Named Pipe in response to
//   `GetActiveProtocol`, `ListProtocols`, and `LoadProtocol` requests, or as
//   an `event.protocol_changed` push notification so DataGathering.WPF knows
//   which commands, baud rate, and framing rules are active.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   nullable `string?` (optional strings that may be null), `uint` (unsigned
//   32-bit integer for non-negative baud rates), and `string[]` initialized
//   to `Array.Empty&lt;string&gt;()` so arrays are never null by default.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO describing metadata for a serial/radio protocol profile loaded by CoreService.
/// </summary>
public sealed class ProtocolProfileInfoDto
{
    /// <summary>Gets or sets the unique identifier of the protocol profile.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the display name of the protocol profile.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the profile version string.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Gets or sets the hardware/protocol vendor name.</summary>
    public string Vendor { get; set; } = string.Empty;

    /// <summary>Gets or sets a human-readable description of the protocol.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Gets or sets the file path where this profile JSON lives on disk, if any.</summary>
    public string? FilePath { get; set; }

    /// <summary>Gets or sets FTDI chip types compatible with this protocol profile.</summary>
    public string[] SupportedFtdiChips { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the serial baud rate required by this protocol (<c>uint</c> = unsigned 32-bit integer).</summary>
    public uint BaudRate { get; set; }

    /// <summary>Gets or sets the packet framing mode name (e.g., ESP3, line-delimited).</summary>
    public string FramingMode { get; set; } = string.Empty;

    /// <summary>Gets or sets how many commands are defined in this profile.</summary>
    public int CommandCount { get; set; }

    /// <summary>Gets or sets how many packet definitions are included in this profile.</summary>
    public int PacketDefinitionCount { get; set; }

    /// <summary>Gets or sets descriptive tags associated with the protocol.</summary>
    public string[] Tags { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the optional raw protocol JSON definition text.</summary>
    public string? ProtocolJson { get; set; }
}
