// ============================================================================
// File: Esp3PacketDto.cs
// Role: Data Transfer Object (`Esp3PacketDto`) describing one decoded ESP3 or
//       custom-protocol packet sent to or received from a hardware dongle.
//
// How Named Pipes IPC works in this solution:
//   Think of Esp3PacketDto as a complete lab report for a single radio/serial
//   packet: it carries both the raw hexadecimal bytes (`DataHex`, `RawFrameHex`)
//   and the decoded meaning (`SenderHex`, `RorgName`, `ProfileId`, `Summary`,
//   `DecodedFields`). CoreService produces this DTO and sends it over the
//   Named Pipe to DataGathering.WPF both in response to send commands and as
//   live `event.esp3_received` / `event.esp3_sent` push notifications.
//
// C# keywords used in this file:
//   `public sealed class` (cannot be subclassed), `byte` (0-255 integer),
//   nullable `?` (`int?`, `byte?`, `string?` allow null when a field does not
//   apply), `List&lt;EepFieldDto&gt;` (resizable list of decoded fields), and
//   `= DateTime.UtcNow` (defaults timestamp to current UTC time).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO describing a decoded ESP3 / protocol packet sent to or received from a dongle.
/// </summary>
public sealed class Esp3PacketDto
{
    /// <summary>Gets or sets the serial number of the dongle that sent or received this packet.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets traffic direction: <c>"RX"</c> (received) or <c>"TX"</c> (transmitted).</summary>
    public string Direction { get; set; } = "RX";

    /// <summary>Gets or sets the protocol profile ID used to decode this packet.</summary>
    public string ProtocolId { get; set; } = string.Empty;

    /// <summary>Gets or sets the protocol name (defaults to <c>"ESP3"</c>).</summary>
    public string Protocol { get; set; } = "ESP3";

    /// <summary>Gets or sets the matched packet definition ID from the protocol profile.</summary>
    public string PacketDefinitionId { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable packet definition name.</summary>
    public string PacketDefinitionName { get; set; } = string.Empty;

    /// <summary>Gets or sets the numeric ESP3 packet type byte (e.g., 1 = Radio ERP1, 2 = Response).</summary>
    public byte PacketType { get; set; }

    /// <summary>Gets or sets the human-readable name for <see cref="PacketType"/>.</summary>
    public string PacketTypeName { get; set; } = string.Empty;

    /// <summary>Gets or sets the EnOcean RORG (Radio Organization byte) formatted in hex.</summary>
    public string RorgHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable RORG name (e.g., "4BS", "1BS", "RPS").</summary>
    public string RorgName { get; set; } = string.Empty;

    /// <summary>Gets or sets the matched EEP profile ID (e.g., "A5-02-05").</summary>
    public string ProfileId { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable title of the matched EEP profile.</summary>
    public string ProfileTitle { get; set; } = string.Empty;

    /// <summary>Gets or sets whether this radio telegram is a device teach-in (pairing) message.</summary>
    public bool IsTeachIn { get; set; }

    /// <summary>Gets or sets the radio signal strength in dBm, if provided by the hardware (<c>int?</c>).</summary>
    public int? RssiDbm { get; set; }

    /// <summary>Gets or sets the main packet payload bytes as a hex string.</summary>
    public string DataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the ESP3 optional-data bytes as a hex string.</summary>
    public string OptionalDataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the complete raw frame bytes (including sync/header/CRCs) in hex.</summary>
    public string RawFrameHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the sender device ID in hexadecimal.</summary>
    public string SenderHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the destination device ID in hexadecimal (defaults to broadcast <c>"FFFFFFFF"</c>).</summary>
    public string DestinationHex { get; set; } = "FFFFFFFF";

    /// <summary>Gets or sets the EnOcean radio status byte.</summary>
    public byte StatusByte { get; set; }

    /// <summary>Gets or sets the ESP3 response return code byte when applicable (<c>byte?</c>).</summary>
    public byte? ReturnCode { get; set; }

    /// <summary>Gets or sets the human-readable name for <see cref="ReturnCode"/>.</summary>
    public string? ReturnCodeName { get; set; }

    /// <summary>Gets or sets a single-line human-readable summary of the packet.</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>Gets or sets the list of decoded EEP fields extracted from the packet payload.</summary>
    public List<EepFieldDto> DecodedFields { get; set; } = new();

    /// <summary>Gets or sets the UTC timestamp when the packet was processed.</summary>
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}
