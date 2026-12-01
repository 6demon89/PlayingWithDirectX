// ============================================================================
// File: CoreServiceStatusDto.cs
// Role: Data Transfer Object (`CoreServiceStatusDto`) summarizing the overall
//       runtime health, counts, and sync statistics of CoreService.
//
// How Named Pipes IPC works in this solution:
//   Think of CoreServiceStatusDto as the dashboard health card for the
//   background service: DataGathering.WPF requests it using
//   `PipeActions.GetStatus`, and CoreService fills in uptime (`StartedAtUtc`),
//   dongle/client counts, database backlog metrics, and the nested
//   AndroidSyncStatusDto snapshot before sending it back as JSON.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   `int` / `long` (numeric counters), `DateTime` (UTC start time), and
//   `= new()` (target-typed constructor initializing AndroidSync to a non-null
//   AndroidSyncStatusDto instance).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO summarizing the overall runtime health and statistics of <c>DataGathering.CoreService</c>.
/// </summary>
public sealed class CoreServiceStatusDto
{
    /// <summary>Gets or sets the service name string.</summary>
    public string ServiceName { get; set; } = "DataGathering.CoreService";

    /// <summary>Gets or sets the service version string.</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>Gets or sets the UTC time when CoreService started.</summary>
    public DateTime StartedAtUtc { get; set; }

    /// <summary>Gets or sets how many dongles are currently connected.</summary>
    public int ConnectedDongleCount { get; set; }

    /// <summary>Gets or sets how many dongles are currently streaming packets.</summary>
    public int StreamingDongleCount { get; set; }

    /// <summary>Gets or sets how many WPF/CLI pipe clients are currently connected.</summary>
    public int ConnectedPipeClients { get; set; }

    /// <summary>Gets or sets how many database writes are currently queued in memory.</summary>
    public long PendingStorageWrites { get; set; }

    /// <summary>Gets or sets the total number of UART records saved to storage.</summary>
    public long TotalPersistedUartRecords { get; set; }

    /// <summary>Gets or sets the embedded Android sync status snapshot.</summary>
    public AndroidSyncStatusDto AndroidSync { get; set; } = new();
}
