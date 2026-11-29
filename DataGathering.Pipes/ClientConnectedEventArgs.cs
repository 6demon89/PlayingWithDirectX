// ============================================================================
// File: ClientConnectedEventArgs.cs
// Role: Carries data about a newly connected Named Pipe client.
//
// How Named Pipes IPC works in this solution:
//   DataGathering.CoreService runs quietly in the background (talking to USB
//   hardware dongles and storing data), while DataGathering.WPF is the visible
//   desktop window. Because they are two separate OS processes, they talk to
//   each other over a Windows "Named Pipe" — an in-memory two-way tunnel
//   provided by Windows for Inter-Process Communication (IPC).
//   When the WPF UI (or a diagnostic tool) connects to the server's pipe,
//   the server raises an event carrying this EventArgs object so listeners
//   know which client just joined.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Event payload sent when a Named Pipe client connects to the pipe server.
/// In C#, classes whose name ends in "EventArgs" inherit from <see cref="EventArgs"/>
/// (the standard .NET base class for passing extra details whenever an event fires).
/// </summary>
public class ClientConnectedEventArgs : EventArgs
{
    /// <summary>
    /// Gets or sets the unique identifier assigned to the client connection that just opened.
    /// The <c>{ get; set; }</c> syntax defines an auto-implemented property that stores
    /// a string value and lets callers both read (<c>get</c>) and update (<c>set</c>) it.
    /// </summary>
    public string ClientId { get; set; }
}
