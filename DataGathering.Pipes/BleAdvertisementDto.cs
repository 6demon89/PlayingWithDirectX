// ============================================================================
// File: BleAdvertisementDto.cs
// Role: Data Transfer Object (`BleAdvertisementDto`) representing a single
//       Bluetooth Low Energy (BLE) advertisement packet.
//
// How Named Pipes IPC works in this solution:
//   CoreService collects BLE beacon/advertisement packets either from a local
//   Windows BLE scanner or synced over LAN from the Android companion app.
//   CoreService sends BleAdvertisementDto objects over the Named Pipe to
//   DataGathering.WPF both as live `event.ble_received` batches and in reply
//   to `PipeActions.GetStoredBleData` queries.
//
// C# keywords used in this file:
//   `public sealed class` (plain data class that cannot be subclassed),
//   `int` (32-bit integer for ID and signal strength), `DateTime` (timestamp),
//   and `= string.Empty` (safe non-null string defaults).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// DTO representing a single Bluetooth Low Energy (BLE) advertisement packet.
/// </summary>
public sealed class BleAdvertisementDto
{
    /// <summary>Gets or sets the database primary-key ID.</summary>
    public int Id { get; set; }

    /// <summary>Gets or sets the local timestamp when the advertisement was received.</summary>
    public DateTime ReceivedAt { get; set; }

    /// <summary>Gets or sets the BLE advertiser MAC/device address.</summary>
    public string DeviceAddress { get; set; } = string.Empty;

    /// <summary>Gets or sets the Received Signal Strength Indicator (RSSI) in dBm.</summary>
    public int Rssi { get; set; }

    /// <summary>Gets or sets the full BLE advertisement payload bytes in hex.</summary>
    public string AdvertisementDataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the manufacturer-specific data bytes in hex.</summary>
    public string ManufacturerDataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets where the advertisement originated (e.g., local scanner or Android sync).</summary>
    public string Source { get; set; } = string.Empty;
}
