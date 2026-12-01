// ============================================================================
// File: CommonCommandRequestDto.cs
// Role: Data Transfer Object (`CommonCommandRequestDto`) for sending an ESP3
//       Common Command (packet type 0x05) to configure or query a dongle.
//
// How Named Pipes IPC works in this solution:
//   ESP3 Common Commands are built-in chip instructions (such as reading the
//   dongle's firmware version, reading/writing its Base ID, or resetting it).
//   DataGathering.WPF fills out CommonCommandRequestDto with the opcode and
//   optional hex parameters, sends it via `PipeActions.SendCommonCommand`, and
//   CoreService executes it on the specified dongle and returns any response.
//
// C# keywords used in this file:
//   `public sealed class` (plain data container that cannot be subclassed),
//   `byte` (8-bit unsigned integer 0..255 for the command opcode), nullable
//   `string?` (optional hex parameter string), and default initializers
//   (`= true`, `= 1000`).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO for sending an ESP3 Common Command (type 0x05) to configure or query a dongle.
/// </summary>
public sealed class CommonCommandRequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ESP3 common command opcode byte.</summary>
    public byte CommandCode { get; set; }

    /// <summary>Gets or sets optional command parameter bytes in hex.</summary>
    public string? ParametersHex { get; set; }

    /// <summary>Gets or sets whether to wait for the dongle's response packet.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets the response wait timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 1000;
}
