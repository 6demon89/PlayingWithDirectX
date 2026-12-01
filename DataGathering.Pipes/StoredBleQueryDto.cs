// ============================================================================
// File: StoredBleQueryDto.cs
// Role: Data Transfer Object (`StoredBleQueryDto`) containing filter criteria
//       when querying stored BLE advertisements from CoreService.
//
// How Named Pipes IPC works in this solution:
//   When DataGathering.WPF wants to load historical BLE advertisements from
//   CoreService's database (or poll incrementally for rows newer than a known
//   `AfterIdExclusive` cursor), it sends StoredBleQueryDto over the Named
//   Pipe with `PipeActions.GetStoredBleData`, and CoreService replies with a
//   list of BleAdvertisementDto items.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   nullable `DateTime?` / `int?` (optional filters left `null` when omitted),
//   and `= 1000` (default maximum record count).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO containing filter criteria when querying stored BLE advertisements from CoreService.
/// </summary>
public sealed class StoredBleQueryDto
{
    /// <summary>Gets or sets an optional local start-time filter.</summary>
    public DateTime? FromLocal { get; set; }

    /// <summary>Gets or sets an optional local end-time filter.</summary>
    public DateTime? ToLocal { get; set; }

    /// <summary>Gets or sets an optional cursor ID to return only records with <c>Id &gt; AfterIdExclusive</c>.</summary>
    public int? AfterIdExclusive { get; set; }

    /// <summary>Gets or sets the maximum number of BLE records to return (defaults to 1000).</summary>
    public int Limit { get; set; } = 1000;
}
