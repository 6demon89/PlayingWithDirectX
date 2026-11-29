// ============================================================================
// File: IPipeChannel.cs
// Role: Defines the minimal Start/Stop lifecycle contract for any pipe endpoint.
//
// How Named Pipes IPC works in this solution:
//   Both ends of the Named Pipe tunnel — the background CoreService (server)
//   and the WPF desktop UI (client) — need a common way to start up and shut
//   down their communication channel. This interface defines those two basic
//   operations so both client and server contracts can build upon them.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Common contract for any Named Pipe communication channel (server or client).
/// An <c>interface</c> in C# specifies what methods a class must provide, without
/// writing the implementation code itself.
/// </summary>
public interface IPipeChannel
{
    /// <summary>
    /// Starts the communication channel (for a server, begins listening for clients;
    /// for a client, connects to the server).
    /// </summary>
    void Start();

    /// <summary>
    /// Stops the communication channel and closes any active pipe connection.
    /// </summary>
    void Stop();
}
