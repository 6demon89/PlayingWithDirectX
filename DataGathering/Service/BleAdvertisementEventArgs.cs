// ============================================================================
// File: DataGathering/Service/BleAdvertisementEventArgs.cs
// Purpose: Defines the BleAdvertisementEventArgs class, which acts like a
//          standardized parcel box carrying metadata and raw bytes from one
//          discovered BLE advertisement packet to event subscribers.
// Solution Role: Passed by IBLEControl.AdvertisementReceived from Windows
//                BLEControl and Android BleScanner to MAUI pages.
// C# Keywords: namespace, public, class, inheritance (: EventArgs), get, set,
//              string, int, byte[], List&lt;Guid&gt;.
// ============================================================================

namespace DataGathering.Service;

/// <summary>
/// Event payload containing parsed metadata and raw bytes from a single BLE advertisement packet.
/// Inherits from <see cref="EventArgs"/> so it can be passed through standard .NET events.
/// </summary>
/// <remarks>
/// Think of this class as the shipping slip attached to every <see cref="IBLEControl.AdvertisementReceived"/>
/// notification, carrying who broadcast the signal, how strong it was, and the raw payload bytes.
/// </remarks>
public class BleAdvertisementEventArgs : EventArgs
{
    /// <summary>
    /// Hexadecimal Bluetooth MAC address of the broadcasting device.
    /// </summary>
    public string DeviceAddress { get; set; }

    /// <summary>
    /// Received Signal Strength Indicator (RSSI) in dBm (closer to 0 means stronger signal).
    /// </summary>
    public int Rssi { get; set; }

    /// <summary>
    /// Complete raw BLE advertisement bytes reported by the OS Bluetooth stack.
    /// </summary>
    public byte[] AdvertisementData { get; set; }

    /// <summary>
    /// Manufacturer-specific payload bytes extracted from the advertisement (for EnOcean company ID 0x03DA).
    /// </summary>
    public byte[] ManufacturerDataHex { get; set; }

    /// <summary>
    /// List of advertised GATT service UUIDs (Guid values) included in the packet, if any.
    /// </summary>
    public List<Guid> ServiceUuids { get; set; }
}
