// ============================================================================
// File: IPipeCommand.cs
// Role: Legacy command contract (`IPipeCommand`) implemented by pipe command
//       objects so callers can inspect their category.
//
// How Named Pipes IPC works in this solution:
//   Think of an interface as a standard shipping label on a parcel: no matter
//   what is inside the box, any object implementing IPipeCommand guarantees it
//   has a readable CommandType property telling the pipe router whether the
//   command is meant for the application or a UART device.
//
// C# keywords used in this file:
//   `public interface` (declares a contract of required properties/methods with
//   no body), and `{ get; }` (a read-only property getter).
// ============================================================================

namespace DataGathering.Pipes;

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
