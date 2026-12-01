// ============================================================================
// File: LoadProtocolRequestDto.cs
// Role: Data Transfer Object (`LoadProtocolRequestDto`) requesting CoreService
//       to load and activate a protocol profile from disk or inline JSON.
//
// How Named Pipes IPC works in this solution:
//   When a user selects a protocol profile file or pastes a custom JSON
//   protocol definition in DataGathering.WPF, the UI sends
//   LoadProtocolRequestDto over the Named Pipe with `PipeActions.LoadProtocol`.
//   CoreService loads the profile, optionally rescans connected dongles
//   (`RescanDevices`), and replies with ProtocolProfileInfoDto.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   nullable `string?` (either FilePath or ProtocolJson can be null when the
//   other is supplied), and `= true` (default value for RescanDevices).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO for requesting CoreService to load a protocol profile from a file path or inline JSON.
/// </summary>
public sealed class LoadProtocolRequestDto
{
    /// <summary>Gets or sets the path to a protocol JSON file on disk (optional if <see cref="ProtocolJson"/> is supplied).</summary>
    public string? FilePath { get; set; }

    /// <summary>Gets or sets raw protocol JSON content (optional if <see cref="FilePath"/> is supplied).</summary>
    public string? ProtocolJson { get; set; }

    /// <summary>Gets or sets whether CoreService should rescan connected dongles after loading the protocol.</summary>
    public bool RescanDevices { get; set; } = true;
}
