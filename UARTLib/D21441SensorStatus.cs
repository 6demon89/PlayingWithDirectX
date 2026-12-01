// ============================================================================
// File: D21441SensorStatus.cs
// Role in UART / EnOcean Hardware Layer:
//   Decodes an EnOcean Equipment Profile (EEP) D2-14-41 multi-sensor radio
//   telegram. Think of it as a "weather & motion translator": it turns 15 raw
//   hex bytes from an EnOcean VLD multi-sensor into human-friendly numbers
//   like °C temperature, % humidity, lux brightness, magnet open/closed, and
//   X/Y/Z accelerometer tilt/g-force.
//
// C# Keywords Used Here:
//   - "public class": A reference-type blueprint that can be instantiated to
//     hold one decoded multi-sensor reading.
//   - "static": Parse(...) belongs to the class itself so callers can convert
//     raw bytes into a D21441SensorStatus object without creating one first.
//   - "override string ToString()": Replaces the default Object.ToString()
//     behavior so logging or printing the object shows readable measurements.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Decodes and represents an EnOcean EEP <c>D2-14-41</c> (VLD Multi-Sensor: temperature, humidity,
/// illumination, magnet contact, and 3-axis accelerometer) ERP1 telegram.
/// </summary>
/// <remarks>
/// This class implements a direct byte-scaling decoder for legacy <c>D2-14-41</c> frames
/// starting with RORG <c>0xD2</c>.
/// </remarks>
// D2-14-41
public class D21441SensorStatus
{
    /// <summary>Gets or sets the decoded temperature in degrees Celsius (0..40 °C).</summary>
    public double TemperatureC { get; set; }

    /// <summary>Gets or sets the decoded relative humidity percentage (0..100 %).</summary>
    public double HumidityPercent { get; set; }

    /// <summary>Gets or sets the decoded ambient light level in lux (0..1024 lux).</summary>
    public double IlluminationLux { get; set; }

    /// <summary>Gets or sets a value indicating whether the reed/magnet contact is open.</summary>
    public bool MagnetOpen { get; set; }

    /// <summary>Gets or sets the X-axis acceleration in g (-2g..+2g).</summary>
    public double AccelX { get; set; }

    /// <summary>Gets or sets the Y-axis acceleration in g (-2g..+2g).</summary>
    public double AccelY { get; set; }

    /// <summary>Gets or sets the Z-axis acceleration in g (-2g..+2g).</summary>
    public double AccelZ { get; set; }

    /// <summary>Gets or sets the VLD sub-command identifier byte.</summary>
    public byte CommandId { get; set; }

    /// <summary>Gets or sets the 4-byte sender radio ID.</summary>
    public byte[] SenderId { get; set; } = Array.Empty<byte>();

    /// <summary>Gets or sets the ERP1 status byte.</summary>
    public byte StatusByte { get; set; }

    /// <summary>Gets or sets the sub-telegram count byte.</summary>
    public byte SubTelNum { get; set; }

    /// <summary>
    /// Parses a raw 15+ byte <c>D2-14-41</c> ESP3 <c>Data</c> buffer into physical sensor measurements.
    /// </summary>
    /// <param name="data">The raw ESP3 Data array starting with RORG <c>0xD2</c>.</param>
    /// <returns>A populated <see cref="D21441SensorStatus"/> instance.</returns>
    public static D21441SensorStatus Parse(byte[] data)
    {
        // Validate minimum length (15 bytes) and VLD RORG header (0xD2).
        if (data is null || data.Length < 15 || data[0] != 0xD2)
            throw new ArgumentException("Invalid D2-14-41 telegram");

        // Scale each 8-bit raw sensor byte into physical units (°C, %, lux, g) and extract sender metadata.
        return new D21441SensorStatus
        {
            TemperatureC = data[1] * 40.0 / 255.0,
            HumidityPercent = data[2] * 100.0 / 255.0,
            IlluminationLux = data[3] * 1024.0 / 255.0,
            MagnetOpen = data[4] == 1,
            AccelX = (data[5] - 127) * 2.0 / 127.0,
            AccelY = (data[6] - 127) * 2.0 / 127.0,
            AccelZ = (data[7] - 127) * 2.0 / 127.0,
            CommandId = data[8],
            SenderId = data.Skip(9).Take(4).ToArray(),
            StatusByte = data[13],
            SubTelNum = data[14]
        };
    }

    /// <summary>
    /// Formats all multi-sensor measurements and sender metadata into a single readable line.
    /// </summary>
    /// <returns>A formatted sensor status string.</returns>
    public override string ToString()
    {
        // Format physical readings with fixed decimal precision and render SenderId/Status in hex.
        return $"Temp: {TemperatureC:F1}°C, Humidity: {HumidityPercent:F1}%, Light: {IlluminationLux:F0} lux, " +
               $"Magnet: {(MagnetOpen ? "Open" : "Closed")}, Accel: X={AccelX:F2}g Y={AccelY:F2}g Z={AccelZ:F2}g, " +
               $"Sender: {BitConverter.ToString(SenderId)}, Status: 0x{StatusByte:X2}, SubTelNum: {SubTelNum}";
    }
}
