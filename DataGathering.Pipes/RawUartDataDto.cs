// ============================================================================
// File: RawUartDataDto.cs
// Role: Data Transfer Object (`RawUartDataDto`) carrying a chunk of raw,
//       unparsed UART serial bytes received from a dongle.
//
// How Named Pipes IPC works in this solution:
//   Normally CoreService parses incoming serial bytes into Esp3PacketDto
//   objects. When a WPF diagnostic view subscribes with `includeRawBytes: true`,
//   CoreService also ships the untouched raw bytes (formatted as hexadecimal
//   text) inside RawUartDataDto via `event.raw_received` push messages so the
//   UI can show a live hex monitor.
//
// C# keywords used in this file:
//   `public sealed class` (plain data container that cannot be subclassed),
//   `{ get; set; }` (auto-implemented properties), and `DateTime.UtcNow`
//   (defaults the timestamp to the current Coordinated Universal Time).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO carrying a chunk of raw, unparsed UART bytes received from a dongle.
/// </summary>
public sealed class RawUartDataDto
{
    /// <summary>Gets or sets the serial number of the source dongle.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the raw UART bytes encoded as a hexadecimal string.</summary>
    public string DataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the UTC timestamp when these bytes were read.</summary>
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}
