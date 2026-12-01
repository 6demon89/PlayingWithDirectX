// ============================================================================
// File: StoredUartRecordDto.cs
// Role: Data Transfer Object (`StoredUartRecordDto`) representing one saved
//       raw UART record retrieved from CoreService's storage.
//
// How Named Pipes IPC works in this solution:
//   When DataGathering.WPF sends a `PipeActions.GetStoredUartData` query,
//   CoreService reads matching rows from its database, packs each row into a
//   StoredUartRecordDto, and sends the list back over the Named Pipe so the
//   desktop UI can display historical hex captures.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   `int` (32-bit integer primary key), `DateTime` (UTC timestamp), and
//   `= string.Empty` (safe empty-string default).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO representing one persisted raw UART record retrieved from storage.
/// </summary>
public sealed class StoredUartRecordDto
{
    /// <summary>Gets or sets the database primary-key ID.</summary>
    public int Id { get; set; }

    /// <summary>Gets or sets the serial number of the dongle that recorded these bytes.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the captured UART bytes formatted in hex.</summary>
    public string RawDataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the UTC timestamp when the record was captured.</summary>
    public DateTime ReceivedAtUtc { get; set; }
}
