// ============================================================================
// File: IPipeServer.cs
// Role: Defines the contract for a Named Pipe server that accepts clients and
//       exchanges messages.
//
// How Named Pipes IPC works in this solution:
//   DataGathering.CoreService hosts a Named Pipe server so one or more WPF UI
//   windows or CLI tools can connect, send commands, and subscribe to live
//   dongle/telemetry events. This interface defines the events, identifier,
//   and async SendMessage capability that any pipe server implementation exposes.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Contract for a Named Pipe server endpoint.
/// Inherits from <see cref="IPipeChannel"/> (Start/Stop lifecycle) and
/// <see cref="IDisposable"/> (standard .NET interface for releasing unmanaged OS
/// resources such as pipe handles via <c>Dispose()</c> or a <c>using</c> block).
/// </summary>
public interface IPipeServer : IPipeChannel, IDisposable
{
    /// <summary>
    /// Event raised whenever a complete message arrives from a connected pipe client.
    /// <see cref="EventHandler{TEventArgs}"/> (<c>EventHandler&lt;MessageReceivedEventArgs&gt;</c>)
    /// is a built-in generic delegate type for standard .NET events.
    /// </summary>
    event EventHandler<MessageReceivedEventArgs> MessageReceivedEvent;

    /// <summary>
    /// Event raised when a new client successfully connects to the pipe server.
    /// </summary>
    event EventHandler<ClientConnectedEventArgs> ClientConnectedEvent;

    /// <summary>
    /// Event raised when an existing client disconnects or its connection drops.
    /// </summary>
    event EventHandler<ClientDisconnectedEventArgs> ClientDisconnectedEvent;

    /// <summary>
    /// Gets the identifier for this server (for example, the Named Pipe name or an internal instance ID).
    /// Having only <c>get;</c> makes this a read-only property on the interface.
    /// </summary>
    /// <value>
    /// A string identifying the pipe server or server instance.
    /// </value>
    string ServerId { get; }

    /// <summary>
    /// Sends a text message asynchronously across the pipe to connected client(s).
    /// Returning <c>Task&lt;TaskResult&gt;</c> allows callers to <c>await</c> completion
    /// and check <see cref="TaskResult.IsSuccess"/>.
    /// </summary>
    /// <param name="message">The text payload (typically a serialized JSON envelope) to transmit.</param>
    /// <returns>A <see cref="Task{TResult}"/> that resolves to a <see cref="TaskResult"/> describing success or failure.</returns>
    Task<TaskResult> SendMessage(string message);
}
