// ============================================================================
// File: PIPE_COMMAND_APPLICATION_TYPE.cs
// Role: Legacy enumeration (`PIPE_COMMAND_APPLICATION_TYPE`) listing application-
//       level request types for pipe commands.
//
// How Named Pipes IPC works in this solution:
//   Modern communication between CoreService and the WPF UI uses the JSON
//   action constants in PipeActions. Earlier versions of the pipe layer used
//   named integer codes like this enum — think of it as a fixed dropdown menu
//   of specific requests (get version, list connections, subscribe, fetch data)
//   that an application-level command (PipeComman) can carry.
//
// C# keywords used in this file:
//   `public enum` (a fixed set of named integer constants starting at 0, so
//   code can use readable names like GET_VERSION instead of magic numbers).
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
