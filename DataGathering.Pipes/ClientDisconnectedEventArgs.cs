// ============================================================================
// File: ClientDisconnectedEventArgs.cs
// Role: Carries data about a Named Pipe client that has disconnected.
//
// How Named Pipes IPC works in this solution:
//   DataGathering.CoreService runs in the background and DataGathering.WPF runs
//   as the desktop user interface. They communicate across process boundaries
//   using Windows Named Pipes (Inter-Process Communication / IPC).
//   When a desktop window closes or drops its pipe connection, the server
//   notifies listeners with this EventArgs object so subscriptions and resources
//   for that specific client can be cleaned up.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Event payload sent when a Named Pipe client disconnects from the pipe server.
/// Inherits from <see cref="EventArgs"/>, the standard .NET base class for
/// packaging extra information passed to event handlers.
/// </summary>
public class ClientDisconnectedEventArgs : EventArgs
{
    /// <summary>
    /// Gets or sets the unique identifier of the client connection that just closed.
    /// <c>{ get; set; }</c> is an auto-implemented property allowing callers to
    /// read (<c>get</c>) and assign (<c>set</c>) the string identifier.
    /// </summary>
    public string ClientId { get; set; }
}
