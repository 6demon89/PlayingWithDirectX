// ============================================================================
// File: PipeServerNames.cs
// Role: Centralizes the well-known Named Pipe endpoint name shared by server
//       and client.
//
// How Named Pipes IPC works in this solution:
//   In Windows, a Named Pipe is addressed by name (internally mapped to
//   \\.\pipe\<PipeName>). Both the background CoreService (which creates the
//   pipe server) and the WPF desktop UI (which connects as a pipe client) must
//   agree on the exact same pipe name so they can find each other.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Holds constant pipe names used to connect <c>DataGathering.WPF</c> to <c>DataGathering.CoreService</c>.
/// A <c>static class</c> cannot be instantiated and serves purely as a container for shared constants.
/// </summary>
public static class PipeServerNames
{
    /// <summary>
    /// The default Windows Named Pipe name hosted by <c>DataGathering.CoreService</c>
    /// and connected to by <c>CoreServicePipeClient</c>.
    /// <c>const</c> means this string is baked in at compile time and can never change at runtime.
    /// </summary>
    public const string PipeName = "DataGathering.Pipe";
}
