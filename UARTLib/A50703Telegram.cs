// ============================================================================
// File: A50703Telegram.cs
// Role in UART / EnOcean Hardware Layer:
//   Decodes an EnOcean Equipment Profile (EEP) A5-07-03 occupancy and light
//   sensor telegram. Think of it like a "hallway motion-sensor translator":
//   it reads raw 4BS bytes (RORG 0xA5) and extracts whether someone is present
//   in the room plus the ambient brightness in lux, storing both typed
//   properties and a normalized list of TelegramTypeData points.
//
// C# Keywords Used Here:
//   - "public class A50703Telegram : EEPTelegram": Declares a class that
//     implements the EEPTelegram interface contract.
//   - "private set": Allows callers to read DataCollection, while restricting
//     assignment to inside A50703Telegram itself.
//   - "??=": Null-coalescing assignment; replaces null with an empty array.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Decodes and represents an EnOcean EEP <c>A5-07-03</c> (4BS Occupancy &amp; Illumination Sensor) telegram.
/// </summary>
/// <remarks>
/// Implements <see cref="EEPTelegram"/> so downstream consumers can inspect normalized
/// <see cref="TelegramTypeData"/> measurements alongside strongly-typed properties.
/// </remarks>
public class A50703Telegram : EEPTelegram
{
    /// <summary>Gets or sets a value indicating whether motion/presence was detected.</summary>
    public bool PresenceDetected { get; set; }

    /// <summary>Gets or sets the measured ambient light level in lux.</summary>
    public double LightLevelLux { get; set; }

    /// <summary>Gets or sets the 4-byte sender radio ID.</summary>
    public byte[] SenderId { get; set; } = Array.Empty<byte>();

    /// <summary>Gets or sets the status byte.</summary>
    public byte StatusByte { get; set; }

    /// <summary>Gets the normalized list of typed measurements produced by this telegram.</summary>
    public List<TelegramTypeData> DataCollection { get; private set; } = new();

    /// <summary>
    /// Parses a raw <c>A5-07-03</c> telegram buffer and optional metadata into an <see cref="A50703Telegram"/>.
    /// </summary>
    /// <param name="data">The raw ESP3 Data array starting with RORG <c>0xA5</c>.</param>
    /// <param name="optional">The ESP3 OptionalData array (may be <c>null</c> or empty).</param>
    /// <returns>A populated <see cref="A50703Telegram"/> instance.</returns>
    public static A50703Telegram Parse(byte[] data, byte[] optional)
    {
        // Validate minimum length (4 bytes) and 4BS RORG header (0xA5).
        if (data is null || data.Length < 4 || data[0] != 0xA5)
            throw new ArgumentException("Invalid A5-07-03 telegram");

        // Ensure optional is non-null before calling LINQ Skip/Take on it.
        optional ??= Array.Empty<byte>();

        // Read the first two payload bytes carrying occupancy flag and light level.
        byte db0 = data[1];
        byte db1 = data[2];

        // Bit 7 (0b1000_0000) indicates occupancy presence; db1 scales linearly across 0..1000 lux.
        bool presence = (db0 & 0b1000_0000) != 0;
        double lux = db1 * 1000.0 / 255.0;

        // Extract optional sender ID (bytes 1..4) and optional status byte (index 5).
        var senderId = optional.Skip(1).Take(4).ToArray(); // optional[0] is subTelNum
        byte status = optional.Length > 5 ? optional[5] : (byte)0;

        // C# note: "[ ... ]" is a collection expression creating a populated List<TelegramTypeData>.
        List<TelegramTypeData> collection =
        [
            new(TELEGRAM_DATA_TYPES.Occupancy, presence ? 1 : 0),
            new(TELEGRAM_DATA_TYPES.IlluminationLux, lux),
        ];

        // Return the populated telegram model with both typed properties and normalized data collection.
        return new A50703Telegram
        {
            DataCollection = collection,
            PresenceDetected = presence,
            LightLevelLux = lux,
            SenderId = senderId,
            StatusByte = status
        };
    }

    /// <summary>
    /// Formats presence, lux reading, sender ID, and status as a readable string.
    /// </summary>
    /// <returns>A summary string for the occupancy telegram.</returns>
    public override string ToString()
    {
        // Format a single-line human-readable summary of occupancy, light level, sender, and status.
        return $"Presence: {(PresenceDetected ? "Yes" : "No")}, Light: {LightLevelLux:F1} lux, Sender: {BitConverter.ToString(SenderId)}, Status: 0x{StatusByte:X2}";
    }
}
