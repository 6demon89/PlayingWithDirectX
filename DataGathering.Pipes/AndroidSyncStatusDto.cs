// ============================================================================
// File: AndroidSyncStatusDto.cs
// Role: Data Transfer Object (`AndroidSyncStatusDto`) describing the live
//       status of CoreService's Android companion LAN sync listener.
//
// How Named Pipes IPC works in this solution:
//   CoreService runs a small HTTP + UDP discovery server on the local Wi-Fi
//   network so the companion Android app can upload captured radio/BLE data.
//   CoreService sends AndroidSyncStatusDto over the Named Pipe to
//   DataGathering.WPF (via `GetSyncStatus`, inside `CoreServiceStatusDto`,
//   or as `event.android_sync_updated`) so the UI can show sync health.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   `bool` / `int` / `long` (state flags, ports, and counters), and nullable
//   `DateTime?` / `string?` (null when no sync or no error has occurred yet).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO describing the status of CoreService's Android companion LAN sync listener.
/// </summary>
public sealed class AndroidSyncStatusDto
{
    /// <summary>Gets or sets whether the Android HTTP sync server is currently running.</summary>
    public bool IsRunning { get; set; }

    /// <summary>Gets or sets the TCP HTTP port used to receive synced data from Android devices.</summary>
    public int HttpPort { get; set; }

    /// <summary>Gets or sets the UDP discovery port so Android phones can find CoreService on the LAN.</summary>
    public int DiscoveryPort { get; set; }

    /// <summary>Gets or sets the cumulative count of telegrams synced from Android devices.</summary>
    public long TotalSyncedTelegrams { get; set; }

    /// <summary>Gets or sets the UTC timestamp of the most recent Android sync, or <c>null</c> if none yet.</summary>
    public DateTime? LastSyncUtc { get; set; }

    /// <summary>Gets or sets the last sync error message, or <c>null</c> if healthy.</summary>
    public string? LastError { get; set; }
}
