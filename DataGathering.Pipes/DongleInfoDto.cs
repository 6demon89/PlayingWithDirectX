// ============================================================================
// File: DongleInfoDto.cs
// Role: Data Transfer Object (`DongleInfoDto`) describing one USB/FTDI hardware
//       dongle, its firmware/chip details, connection state, and counters.
//
// How Named Pipes IPC works in this solution:
//   A DTO ("Data Transfer Object") is like a printed shipping manifest with
//   no logic of its own — just labeled fields ready to be converted into JSON
//   and sent through the Named Pipe. CoreService creates DongleInfoDto objects
//   when listing devices, connecting to a dongle, or broadcasting device status
//   events, and DataGathering.WPF displays them in the UI.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   nullable value types `byte?` / `DateTime?` (can hold a value or null),
//   `string[]` (array of strings), `Dictionary&lt;string, string&gt;` (key-value
//   lookup table), and `= Array.Empty&lt;string&gt;()` / `= new()` (safe non-null
//   default values).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// Data Transfer Object (DTO — a plain data container with no business logic) describing
/// one USB/FTDI hardware dongle, its firmware/chip details, and live traffic counters.
/// </summary>
public sealed class DongleInfoDto
{
    /// <summary>Gets or sets the hardware serial number uniquely identifying this dongle.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ID of the protocol profile bound to this dongle.</summary>
    public string ProtocolId { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable name of the protocol profile bound to this dongle.</summary>
    public string ProtocolName { get; set; } = string.Empty;

    /// <summary>Gets or sets the firmware application name reported by the dongle.</summary>
    public string AppName { get; set; } = string.Empty;

    /// <summary>Gets or sets the firmware application description reported by the dongle.</summary>
    public string AppDescription { get; set; } = string.Empty;

    /// <summary>Gets or sets the dongle's firmware version string.</summary>
    public string AppVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the dongle's ESP3/protocol API version string.</summary>
    public string ApiVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the chip ID/version string reported by the hardware.</summary>
    public string ChipVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the unique EnOcean Chip ID (EurID) in hexadecimal.</summary>
    public string EurID { get; set; } = string.Empty;

    /// <summary>Gets or sets the dongle's programmable Base ID in hexadecimal.</summary>
    public string BaseId { get; set; } = string.Empty;

    /// <summary>Gets or sets how many Base ID write cycles remain on the chip, or <c>null</c> if unknown.</summary>
    public byte? RemainingBaseIdWrites { get; set; }

    /// <summary>Gets or sets the radio frequency band (e.g., 868 MHz, 902 MHz).</summary>
    public string Frequency { get; set; } = string.Empty;

    /// <summary>Gets or sets the active communication protocol label (e.g., ESP3).</summary>
    public string Protocol { get; set; } = string.Empty;

    /// <summary>Gets or sets the hardware device family classification.</summary>
    public string DeviceFamily { get; set; } = string.Empty;

    /// <summary>Gets or sets the FTDI USB chip type string (e.g., FT232R).</summary>
    public string FtdiDeviceType { get; set; } = string.Empty;

    /// <summary>Gets or sets the FTDI USB device description string.</summary>
    public string FtdiDescription { get; set; } = string.Empty;

    /// <summary>Gets or sets the list of protocol IDs supported by this dongle.</summary>
    public string[] SupportedProtocols { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets extra key-value hardware metadata reported by the driver or profile.</summary>
    public Dictionary<string, string> Metadata { get; set; } = new();

    /// <summary>Gets or sets whether the serial/FTDI port to this dongle is currently open.</summary>
    public bool IsConnected { get; set; }

    /// <summary>Gets or sets whether this dongle is actively streaming incoming packets.</summary>
    public bool IsStreaming { get; set; }

    /// <summary>Gets or sets total packets received from this dongle.</summary>
    public long RxPacketCount { get; set; }

    /// <summary>Gets or sets total packets transmitted to this dongle.</summary>
    public long TxPacketCount { get; set; }

    /// <summary>Gets or sets total raw bytes received from this dongle.</summary>
    public long RxByteCount { get; set; }

    /// <summary>Gets or sets total raw bytes transmitted to this dongle.</summary>
    public long TxByteCount { get; set; }

    /// <summary>Gets or sets total communication/parse errors observed on this dongle.</summary>
    public long ErrorCount { get; set; }

    /// <summary>Gets or sets the UTC timestamp of the last packet or status activity, or <c>null</c> if none yet.</summary>
    public DateTime? LastActivityUtc { get; set; }
}
