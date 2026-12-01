// ============================================================================
// File: SubscriptionRequestDto.cs
// Role: Data Transfer Object (`SubscriptionRequestDto`) specifying which
//       dongles a pipe client wants to subscribe to or unsubscribe from.
//
// How Named Pipes IPC works in this solution:
//   Think of SubscriptionRequestDto as a newsletter signup card: DataGathering.WPF
//   sends it to CoreService with `PipeActions.Subscribe` or `Unsubscribe` to
//   choose which dongle serial numbers should stream live push events over
//   the Named Pipe (defaulting to `"*"` for all dongles) and whether raw
//   unparsed UART bytes (`IncludeRawBytes`) should also be streamed.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   `string[]` (array of dongle serial numbers), and `new[] { ... }`
//   (implicitly typed array initializer defaulting to `["*"]`).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO specifying which dongles a pipe client wants to subscribe to or unsubscribe from.
/// </summary>
public sealed class SubscriptionRequestDto
{
    /// <summary>
    /// Gets or sets the list of dongle serial numbers to filter events for
    /// (defaults to <c>["*"]</c> for all dongles).
    /// </summary>
    public string[] SerialNumbers { get; set; } = new[] { PipeActions.AllDonglesWildcard };

    /// <summary>Gets or sets whether the client also wants raw unparsed UART byte events.</summary>
    public bool IncludeRawBytes { get; set; }
}
