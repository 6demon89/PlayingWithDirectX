// ============================================================================
// File: BleAdvertisement.cs
// Purpose: Defines the database entity (table row blueprint) for a single
//          Bluetooth Low Energy (BLE) advertisement packet captured by a
//          scanner or synced from an Android phone.
// Solution Role: Mapped to the "BLEDataSet" table in the SQLite database via
//                Entity Framework Core (DataStorage.cs) and populated both by
//                local scanners and by HttpSyncServer when Android devices
//                upload recorded BLE packets.
// ============================================================================

namespace DataGathering.DataContext;

/// <summary>
/// Represents a single Bluetooth Low Energy (BLE) advertisement packet stored in the database.
/// In Entity Framework Core (EF Core), each instance of this class corresponds to one row
/// in the SQLite &quot;BLEDataSet&quot; table, and each property corresponds to a table column.
/// </summary>
public class BleAdvertisement
{
    /// <summary>
    /// Gets or sets the unique database identifier (primary key) for this BLE record.
    /// SQLite automatically generates an incrementing integer (1, 2, 3, ...) when a new row is inserted.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// Gets or sets the local date and time when this advertisement was received.
    /// The <c>= DateTime.Now;</c> initializer sets a default value automatically whenever a new object is created.
    /// </summary>
    public DateTime RecievedAt { get; set; } = DateTime.Now;

    /// <summary>
    /// Gets or sets the Bluetooth MAC address (for example, &quot;AA:BB:CC:DD:EE:FF&quot;) of the transmitting device.
    /// The <c>?</c> after <c>string</c> marks this as a nullable reference type, meaning it is allowed to be <c>null</c> if unknown.
    /// </summary>
    public string? DeviceAddress { get; set; }

    /// <summary>
    /// Gets or sets the Received Signal Strength Indicator (RSSI) measured in dBm (for example, -65).
    /// Closer to 0 means a stronger signal (the device is physically closer to the receiver).
    /// </summary>
    public int Rssi { get; set; }

    /// <summary>
    /// Gets or sets the raw binary payload bytes of the BLE advertisement.
    /// Stored as a BLOB (Binary Large Object) in SQLite; <c>byte[]?</c> means an optional array of bytes that may be <c>null</c>.
    /// </summary>
    public byte[]? AdvertisementData { get; set; }

    /// <summary>
    /// Gets or sets the manufacturer-specific payload formatted as an uppercase hexadecimal text string
    /// (for example, &quot;A1B2C3...&quot;), making it easy to inspect, index, and deduplicate without decoding raw bytes.
    /// </summary>
    public string? ManufacturerDataHex { get; set; }

    /// <summary>
    /// Converts this BLE advertisement record into a human-readable single-line summary string for logs and debugging.
    /// The <c>override</c> keyword replaces the default <c>Object.ToString()</c> behavior inherited by all C# classes.
    /// </summary>
    /// <returns>A tab-separated text summary containing the ID, device address, timestamp, hex payload, and RSSI.</returns>
    public override string ToString()
    {
        // Build a formatted string using C# string interpolation ($"...{property}...").
        // Tabs (\t) separate fields so multiple records line up cleanly in console or log output.
        return $"ID:{Id}\tDevice:{DeviceAddress}\tRecieved:{RecievedAt}\t" +
            $"Data:{ManufacturerDataHex}\tRSSI:{Rssi}";
    }
}
