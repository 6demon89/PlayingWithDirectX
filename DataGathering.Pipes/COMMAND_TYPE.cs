// ============================================================================
// File: COMMAND_TYPE.cs
// Role: Legacy enumeration (`COMMAND_TYPE`) categorizing the broad kind of
//       command sent over the Named Pipe.
//
// How Named Pipes IPC works in this solution:
//   In the legacy command model, before inspecting the details of a message,
//   the receiver checks this broad category tag — like sorting incoming mail
//   into "Office Admin" (APPLICATION) vs. "Hardware Shop Floor" (UART) trays
//   so the right handler processes it.
//
// C# keywords used in this file:
//   `public enum` (defines a fixed list of named integer values: UNKNOWN = 0,
//   APPLICATION = 1, UART = 2).
// ============================================================================

namespace DataGathering.Pipes;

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
