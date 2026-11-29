// ============================================================================
// File: TaskResult.cs
// Role: Represents the outcome (success or failure + error message) of an
//       asynchronous pipe send operation.
//
// How Named Pipes IPC works in this solution:
//   Sending a message across a Named Pipe to another process can succeed or
//   fail (for example, if the other process closed). Instead of always throwing
//   exceptions on server broadcasts, pipe send methods return a TaskResult so
//   callers can check whether delivery succeeded and read why if it did not.
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Simple status object returned by asynchronous pipe write operations to report
/// whether sending a message succeeded or failed.
/// </summary>
public class TaskResult
{
    /// <summary>
    /// Gets or sets a value indicating whether the operation completed successfully (<c>true</c>)
    /// or encountered an error (<c>false</c>).
    /// </summary>
    public bool IsSuccess { get; set; }

    /// <summary>
    /// Gets or sets a human-readable description of what went wrong when <see cref="IsSuccess"/> is <c>false</c>.
    /// The <c>string?</c> type uses C# nullable reference syntax (<c>?</c>), meaning this property
    /// is allowed to be <c>null</c> when the operation succeeds.
    /// </summary>
    public string? ErrorMessage { get; set; }
}
