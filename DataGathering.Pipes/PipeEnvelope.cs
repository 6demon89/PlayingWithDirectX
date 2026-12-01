// ============================================================================
// File: PipeEnvelope.cs
// Role: Unified JSON message wrapper (`PipeEnvelope`) for every request,
//       response, and push event sent over the Named Pipe.
//
// How Named Pipes IPC works in this solution:
//   Think of PipeEnvelope as a standardized postal envelope used by both
//   DataGathering.WPF and DataGathering.CoreService. On the outside of the
//   envelope you write the Action ("what is this message about?"), an
//   optional CorrelationId ("which request is this replying to?"), Success/Error
//   flags, and a TimestampUtc. Inside the envelope (`Payload`) sits a raw
//   JsonElement holding whichever DTO fits that Action — letting the receiver
//   inspect the Action first before unpacking the inner DTO.
//
// C# keywords used in this file:
//   `public sealed class` (visible everywhere, cannot be inherited from),
//   nullable `?` (such as `string?` and `JsonElement?`, meaning the value may
//   be null), `{ get; set; } = ...` (auto-property with default value), and
//   `=>` (expression-bodied computed read-only property).
// ============================================================================

using System.Text.Json;

namespace DataGathering.Pipes;

/// <summary>
/// Unified JSON message envelope used for every request, response, and streaming push event
/// traveling over the Named Pipe.
/// <c>sealed</c> prevents other classes from inheriting from this type.
/// </summary>
public sealed class PipeEnvelope
{
    /// <summary>Gets or sets the action name (one of the constants in <see cref="PipeActions"/>).</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the unique request ID used to pair a response back to the exact
    /// request awaiting it, or <c>null</c> for unsolicited push events.
    /// </summary>
    public string? CorrelationId { get; set; }

    /// <summary>Gets or sets the optional target/source dongle serial number associated with this message.</summary>
    public string? SerialNumber { get; set; }

    /// <summary>Gets or sets whether the requested operation succeeded (<c>true</c> by default).</summary>
    public bool Success { get; set; } = true;

    /// <summary>Gets or sets an error description when <see cref="Success"/> is <c>false</c> (or on error events).</summary>
    public string? Error { get; set; }

    /// <summary>
    /// Gets or sets the embedded JSON payload (<see cref="JsonElement"/>?) so the outer envelope
    /// can be parsed first before deserializing the inner DTO for the specific <see cref="Action"/>.
    /// </summary>
    public JsonElement? Payload { get; set; }

    /// <summary>Gets or sets the UTC timestamp when this envelope was created.</summary>
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets whether this envelope represents an unsolicited push event (actions starting with <c>"event."</c>)
    /// rather than a request/response message. Uses an expression-bodied property (<c>=&gt;</c>).
    /// </summary>
    public bool IsEvent => Action.StartsWith("event.", StringComparison.OrdinalIgnoreCase);
}
