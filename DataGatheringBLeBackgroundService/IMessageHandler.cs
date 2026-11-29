// ============================================================================
// File: DataGatheringBLeBackgroundService/IMessageHandler.cs
// Purpose: Defines the IMessageHandler contract (interface) for processing
//          incoming messages received over the Named Pipe IPC server.
// Connections: Implemented by PipeMessageHandler in Program.cs and used by
//              PipeComService to handle client commands.
// ============================================================================

using DataGathering.Pipes;

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Contract for classes that process incoming Named Pipe messages from local clients.
/// In C#, an <c>interface</c> lists method signatures without code bodies—any class that
/// implements it promises to provide those methods, making components easy to swap or test.
/// </summary>
public interface IMessageHandler
{
    /// <summary>
    /// Asynchronously handles a single message sent by a connected Named Pipe client.
    /// Returns a <see cref="Task"/> so callers can <c>await</c> asynchronous work without blocking.
    /// </summary>
    /// <param name="e">Event arguments containing the received message text and sender client ID.</param>
    /// <param name="pipeServer">The <see cref="PipeServer"/> used to send responses back to clients.</param>
    /// <param name="clientId">The unique identifier of the client that sent the message.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous message-handling operation.</returns>
    Task HandleMessageAsync(MessageReceivedEventArgs e, PipeServer pipeServer, string clientId);
}
