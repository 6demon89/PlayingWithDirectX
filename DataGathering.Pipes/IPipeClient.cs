// ============================================================================
// File: IPipeClient.cs
// Role: Defines the contract for a Named Pipe client that can send messages.
//
// How Named Pipes IPC works in this solution:
//   The WPF desktop UI connects as a client to the background CoreService's
//   Named Pipe. Implementing this interface guarantees that a pipe client can
//   be started/stopped (via IPipeChannel) and can asynchronously send text
//   messages (such as JSON requests) across the pipe to CoreService.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Contract for a Named Pipe client endpoint.
/// Notice <c>: IPipeChannel</c> — in C#, one interface can inherit from another,
/// meaning any class implementing <see cref="IPipeClient"/> must also implement
/// <see cref="IPipeChannel.Start"/> and <see cref="IPipeChannel.Stop"/>.
/// </summary>
public interface IPipeClient : IPipeChannel
{
    /// <summary>
    /// Sends a text message asynchronously across the Named Pipe to the server.
    /// Returning <c>Task&lt;TaskResult&gt;</c> means this operation runs without blocking
    /// the caller's thread (suitable for <c>await</c>) and produces a <see cref="TaskResult"/>
    /// indicating whether the write succeeded.
    /// </summary>
    /// <param name="message">The text payload (typically a serialized JSON envelope) to transmit.</param>
    /// <returns>A <see cref="Task{TResult}"/> that resolves to a <see cref="TaskResult"/> describing success or failure.</returns>
    Task<TaskResult> SendMessage(string message);
}
