// ============================================================================
// File: ProtocolCommandRequestDto.cs
// Role: Data Transfer Object (`ProtocolCommandRequestDto`) for sending a named
//       protocol-profile command, binary frame, or text command to a dongle.
//
// How Named Pipes IPC works in this solution:
//   Because CoreService supports multiple serial/radio protocols (not only
//   ESP3), DataGathering.WPF uses ProtocolCommandRequestDto with
//   `PipeActions.SendProtocolCommand` as a flexible "universal command form":
//   the caller can specify a named `CommandId` from the active protocol, raw
//   hex bytes (`DataHex` / `RawFrameHex`), or an ASCII/UTF-8 `TextCommand`.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   nullable `string?` and `byte?` (optional fields set to null when unused),
//   and default property initializers (`= true`, `= 1000`).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO for sending a protocol-defined, raw, or text command to a dongle.
/// </summary>
public sealed class ProtocolCommandRequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ID of a named command defined in the active protocol profile.</summary>
    public string? CommandId { get; set; }

    /// <summary>Gets or sets optional command parameters in hexadecimal.</summary>
    public string? ParametersHex { get; set; }

    /// <summary>Gets or sets optional ESP3 optional-data bytes in hex.</summary>
    public string? OptionalDataHex { get; set; }

    /// <summary>Gets or sets an optional explicit packet type byte.</summary>
    public byte? PacketType { get; set; }

    /// <summary>Gets or sets optional payload data bytes in hex.</summary>
    public string? DataHex { get; set; }

    /// <summary>Gets or sets an optional complete raw frame in hex.</summary>
    public string? RawFrameHex { get; set; }

    /// <summary>Gets or sets an optional ASCII/UTF-8 text command for line-based protocols.</summary>
    public string? TextCommand { get; set; }

    /// <summary>Gets or sets whether to wait for a response from the dongle.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets the response wait timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 1000;
}
