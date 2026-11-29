// ============================================================================
// File: DataGatheringBLeBackgroundService/BleAdvertisementEventArgs.cs
// Purpose: Defines a custom EventArgs payload class that carries details about
//          a captured Bluetooth Low Energy (BLE) advertisement packet.
// Connections: Intended to pass BLE packet data through C# events inside
//              DataGatheringBLeBackgroundService.
// ============================================================================

namespace DataGatheringBLeBackgroundService;

/// <summary>
/// Holds all captured metadata and raw bytes for a single Bluetooth Low Energy (BLE)
/// advertisement broadcast. Inherits from <see cref="EventArgs"/>, the standard .NET base
/// class for data passed to event handlers.
/// </summary>
public class BleAdvertisementEventArgs : EventArgs
{
    /// <summary>
    /// Gets or sets the local date and time when the BLE packet was received.
    /// Defaults to <c>DateTime.Now</c> when the object is created.
    /// </summary>
    public DateTime RecievedAt { get; set; } = DateTime.Now;

    /// <summary>
    /// Gets or sets the sender device's Bluetooth address (usually formatted as hex).
    /// <c>string?</c> means this property is nullable and may be <c>null</c>.
    /// </summary>
    public string? DeviceAddress { get; set; }

    /// <summary>
    /// Gets or sets the Received Signal Strength Indicator (RSSI) in dBm
    /// (closer to 0 means a stronger radio signal).
    /// </summary>
    public int Rssi { get; set; }

    /// <summary>
    /// Gets or sets the raw manufacturer payload bytes from the BLE advertisement.
    /// <c>byte[]?</c> is a nullable array of bytes.
    /// </summary>
    public byte[]? AdvertisementData { get; set; }

    /// <summary>
    /// Gets or sets the payload bytes formatted as a readable hexadecimal string.
    /// </summary>
    public string? ManufacturerDataHex { get; set; }
}
