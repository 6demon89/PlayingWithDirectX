// ============================================================================
// File: MESSAGE_TYPE.cs
// Role: Legacy/simple command enum and interface types for pipe commands.
//
// How Named Pipes IPC works in this solution:
//   Modern communication between CoreService and the WPF UI uses the rich JSON
//   envelope and DTOs in CoreServiceProtocol.cs. This file contains earlier
//   enumerations and a minimal command wrapper representing high-level pipe
//   command categories (application vs. UART).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Lists specific application-level pipe request types in the legacy command model.
/// An <c>enum</c> (enumeration) defines a fixed set of named integer constants so code
/// can use readable names instead of raw numbers.
/// </summary>
public enum PIPE_COMMAND_APPLICATION_TYPE
{
    /// <summary>Default/unrecognized application command.</summary>
    UNKNOWN,

    /// <summary>Request the service or application version.</summary>
    GET_VERSION,

    /// <summary>Query which hardware connections or dongles are available.</summary>
    GET_AVAILABLE_CONNECTION,

    /// <summary>Subscribe to live events/data from a connection.</summary>
    SUBSCRIBE_TO_CONNECTION,

    /// <summary>Retrieve previously stored data records.</summary>
    GET_STORED_DATA,
}

/// <summary>
/// Categorizes the broad kind of command sent over the pipe.
/// </summary>
public enum COMMAND_TYPE
{
    /// <summary>Default/unrecognized command category.</summary>
    UNKNOWN,

    /// <summary>Command targeting the application/service itself (not raw hardware).</summary>
    APPLICATION,

    /// <summary>Command targeting a UART serial hardware device.</summary>
    UART,
}


/// <summary>
/// Common <c>interface</c> implemented by command objects so callers can inspect
/// what category of command they represent.
/// </summary>
public interface IPipeCommand
{
    /// <summary>
    /// Gets the broad category (<see cref="COMMAND_TYPE"/>) of this command.
    /// </summary>
    COMMAND_TYPE CommandType { get; }

}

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
