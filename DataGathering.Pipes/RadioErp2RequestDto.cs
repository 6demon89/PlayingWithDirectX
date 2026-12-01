// ============================================================================
// File: RadioErp2RequestDto.cs
// Role: Data Transfer Object (`RadioErp2RequestDto`) for transmitting an
//       EnOcean Radio ERP2 telegram through a dongle.
//
// How Named Pipes IPC works in this solution:
//   ERP2 (EnOcean Radio Protocol 2) uses a compact variable-length frame
//   layout compared to ERP1. When DataGathering.WPF needs to transmit an ERP2
//   telegram, it sends RadioErp2RequestDto inside a PipeEnvelope with action
//   `PipeActions.SendRadioErp2` to CoreService, which forwards it to the
//   chosen dongle and returns any response packet.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   nullable `string?` (optional hex string that can be null), `bool`
//   (true/false flag), and default initializers (`= true`, `= 1000`).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO for transmitting an EnOcean Radio ERP2 telegram through a dongle.
/// </summary>
public sealed class RadioErp2RequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ERP2 telegram payload bytes in hex.</summary>
    public string PayloadHex { get; set; } = string.Empty;

    /// <summary>Gets or sets optional ESP3 optional-data bytes in hex.</summary>
    public string? OptionalDataHex { get; set; }

    /// <summary>Gets or sets whether to wait for the dongle's response packet.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets the response wait timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 1000;
}
