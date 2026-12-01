// ============================================================================
// File: PipeComman.cs
// Role: Legacy concrete application-level command class (`PipeComman`)
//       implementing IPipeCommand.
//
// How Named Pipes IPC works in this solution:
//   In the legacy command model, when a client wants to ask the service for
//   something non-hardware (like its version or stored data), it fills out a
//   PipeComman object with a specific REQUEST value. Because PipeComman
//   implements IPipeCommand, the pipe router automatically sees CommandType is
//   COMMAND_TYPE.APPLICATION. (The spelling `PipeComman` without a trailing 'd'
//   is preserved verbatim so existing callers do not break.)
//
// C# keywords used in this file:
//   `public class` (a reference-type blueprint), `: IPipeCommand` (implements
//   the IPipeCommand interface), `=>` (expression-bodied read-only property
//   that evaluates and returns the right-hand value on every read), and
//   `{ get; set; }` (an auto-implemented readable/writable property).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Concrete application-level command class implementing <see cref="IPipeCommand"/>.
/// (Note: the class name <c>PipeComman</c> omits the trailing "d" and is kept verbatim
/// for compatibility with any existing references.)
/// </summary>
public class PipeComman:IPipeCommand
{
    /// <summary>
    /// Gets the command category, which is always <see cref="COMMAND_TYPE.APPLICATION"/>.
    /// The <c>=&gt;</c> syntax defines an expression-bodied read-only property that
    /// returns the right-hand value every time it is read.
    /// </summary>
    public COMMAND_TYPE CommandType => COMMAND_TYPE.APPLICATION;

    /// <summary>
    /// Gets or sets the specific application request to perform.
    /// </summary>
    public PIPE_COMMAND_APPLICATION_TYPE REQUEST { get; set; }
}
