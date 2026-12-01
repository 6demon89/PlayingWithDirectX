// ============================================================================
// File: RadioErp1RequestDto.cs
// Role: Data Transfer Object (`RadioErp1RequestDto`) for transmitting an
//       EnOcean Radio ERP1 telegram through a dongle.
//
// How Named Pipes IPC works in this solution:
//   When DataGathering.WPF wants to simulate or send an EnOcean ERP1 radio
//   telegram (for example, pretending to be a rocker switch or sending a 4BS
//   sensor frame), it packs the RORG byte, payload hex, sender ID, status
//   byte, and optional data into RadioErp1RequestDto and sends it over the
//   Named Pipe with `PipeActions.SendRadioErp1` to CoreService.
//
// C# keywords used in this file:
//   `public sealed class` (plain data container that cannot be subclassed),
//   `byte` (0..255 integer), nullable `string?` (optional hex string that
//   may be null), and default property values (`= true`, `= 1000`).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO for transmitting an EnOcean Radio ERP1 telegram through a dongle.
/// </summary>
public sealed class RadioErp1RequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the RORG byte identifying the telegram format (e.g., 0xF6, 0xA5).</summary>
    public byte Rorg { get; set; }

    /// <summary>Gets or sets the telegram payload bytes in hex.</summary>
    public string PayloadHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the 4-byte sender ID in hex.</summary>
    public string SenderIdHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the ERP1 status byte.</summary>
    public byte Status { get; set; }

    /// <summary>Gets or sets optional ESP3 optional-data bytes in hex (e.g., destination ID, dBm).</summary>
    public string? OptionalDataHex { get; set; }

    /// <summary>Gets or sets whether to wait for the dongle's response packet.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets the response wait timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 1000;
}
