// ============================================================================
// File: StoredUartQueryDto.cs
// Role: Data Transfer Object (`StoredUartQueryDto`) containing filter criteria
//       when querying persisted UART history from CoreService.
//
// How Named Pipes IPC works in this solution:
//   CoreService saves incoming serial bytes into its local database. When
//   DataGathering.WPF wants to look up past UART captures (for example, all
//   traffic from one dongle over the last hour), it fills out
//   StoredUartQueryDto and sends it over the Named Pipe with
//   `PipeActions.GetStoredUartData`, receiving a list of StoredUartRecordDto.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   nullable `string?` and `DateTime?` (optional filters left `null` when not
//   filtering by serial number or time bounds), and `= 500` (default row cap).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO containing filter criteria when querying stored UART history from CoreService.
/// </summary>
public sealed class StoredUartQueryDto
{
    /// <summary>Gets or sets an optional dongle serial number filter (<c>null</c> returns all dongles).</summary>
    public string? SerialNumber { get; set; }

    /// <summary>Gets or sets an optional inclusive UTC start time filter.</summary>
    public DateTime? FromUtc { get; set; }

    /// <summary>Gets or sets an optional inclusive UTC end time filter.</summary>
    public DateTime? ToUtc { get; set; }

    /// <summary>Gets or sets the maximum number of records to return (defaults to 500).</summary>
    public int Limit { get; set; } = 500;
}
