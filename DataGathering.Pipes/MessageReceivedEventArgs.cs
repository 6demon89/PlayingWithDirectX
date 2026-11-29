// ============================================================================
// File: MessageReceivedEventArgs.cs
// Role: Carries an incoming text message (and optional sender ID) from a pipe.
//
// How Named Pipes IPC works in this solution:
//   Whenever the background CoreService or the WPF desktop UI receives a full
//   message through its Named Pipe stream, the pipe layer raises a
//   MessageReceivedEvent passing an instance of this class so handlers can
//   read the message text (usually JSON) and know which client sent it.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Event payload delivered when a complete message is read from a Named Pipe.
/// Inherits from <see cref="EventArgs"/>, the standard .NET base class for event data.
/// </summary>
public class MessageReceivedEventArgs : EventArgs
{
    /// <summary>
    /// Gets or sets the ID of the pipe client associated with this message
    /// (populated by the server to identify which connected client sent it).
    /// </summary>
    public string ClientID { get; set; }

    /// <summary>
    /// Gets or sets the decoded UTF-8 message string received over the pipe
    /// (typically a serialized <see cref="PipeEnvelope"/> JSON string).
    /// </summary>
    public string Message { get; set; }
}
