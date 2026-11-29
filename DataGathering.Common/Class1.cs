// ============================================================================
// File: DataGathering.Common/Class1.cs
// Purpose: Defines shared data models and the EnOcean STM 550B BLE sensor
//          telegram decoder used across the DataGathering solution.
// Connections: Referenced by DataGatheringBLeBackgroundService, DataGathering.DataContext,
//              and other projects that need to store or decode raw sensor packets.
// ============================================================================

using System.Buffers.Binary;

namespace DataGathering.Common;



/// <summary>
/// Represents a raw, undecoded Bluetooth Low Energy (BLE) advertisement packet
/// received from a nearby sensor device.
/// In C#, a <c>record</c> is a lightweight data type whose properties are read-only
/// and automatically compared by their values rather than memory location.
/// </summary>
/// <param name="Address">The unique 64-bit hardware address (<c>ulong</c> = unsigned 64-bit integer) of the BLE device.</param>
/// <param name="dBm">The received signal strength in decibel-milliwatts (<c>short</c> = 16-bit signed integer).</param>
/// <param name="Manufacturer">The 16-bit Bluetooth SIG company identifier (<c>ushort</c> = unsigned 16-bit integer), e.g., 0x03DA for EnOcean.</param>
/// <param name="Data">The raw payload bytes (<c>byte[]</c> = array of 8-bit numbers) broadcast by the sensor.</param>
public record TelegramRaw(ulong Address, short dBm, ushort Manufacturer, byte[] Data);

/// <summary>
/// Represents a single decoded sensor measurement as a human-readable name/value pair
/// (for example, Property = "TEMPERATURE", Value = "22.50 °C").
/// </summary>
/// <param name="Property">The name of the sensor measurement or metadata field.</param>
/// <param name="Value">The formatted measurement value with units or an error description.</param>
public record TelegramDescriptor(string Property, string Value);


/// <summary>
/// Decodes raw EnOcean STM 550B multisensor BLE telegram payloads into a collection
/// of readable <see cref="TelegramDescriptor"/> entries (temperature, humidity, light, etc.).
/// </summary>
public class STM550BEncoder
{
    /// <summary>
    /// Identifies the type of sensor reading stored in a telegram data chunk.
    /// The <c>: byte</c> syntax means each enum label is stored as a single 8-bit unsigned number (0-255).
    /// </summary>
    public enum SensorDataDescriptor : byte
    {
        /// <summary>Ambient temperature reading (ID 0).</summary>
        TEMPERATURE = 0,
        /// <summary>Energy storage / capacitor voltage reading (ID 1).</summary>
        VOLTAGE = 1,
        /// <summary>Remaining harvested energy level percentage (ID 2).</summary>
        ENERGY_LEVEL = 2,
        /// <summary>Solar cell illumination level (ID 4).</summary>
        ILLUMINATION_CELL = 4,
        /// <summary>Dedicated light sensor illumination level (ID 5).</summary>
        ILLUMINATION_SENSOR = 5,
        /// <summary>Relative humidity percentage (ID 6).</summary>
        HUMIDITY = 6,
        /// <summary>3-axis acceleration and motion wake status (ID 10).</summary>
        ACCELERATION = 10,
        /// <summary>Magnetic contact sensor state: Open or Closed (ID 35).</summary>
        MAGNET = 35,
        /// <summary>Extra custom or manufacturer-specific payload bytes (ID 60).</summary>
        OPTIONAL_DATA = 60
    }

    /// <summary>
    /// Internal helper record pairing a parsed sensor type with how many data bytes follow it.
    /// </summary>
    /// <param name="desciprot">The identified sensor data type.</param>
    /// <param name="datalength">The number of payload bytes (1, 2, or 4) belonging to this reading.</param>
    record SensorDescriptor(SensorDataDescriptor desciprot, byte datalength);

    /// <summary>
    /// Inspects a single descriptor header byte to extract both the sensor type
    /// (lower 6 bits) and the data payload length (upper 2 bits).
    /// </summary>
    /// <param name="desciptorByte">The raw header byte preceding a sensor reading.</param>
    /// <returns>A <see cref="SensorDescriptor"/> containing the sensor type and byte count.</returns>
    private SensorDescriptor GetDescriptor(byte desciptorByte)
    {
        // Mask with 0x3F (binary 0011_1111) to keep only the lower 6 bits, which identify the sensor type.
        byte data = (byte)(desciptorByte & 0x3F);
        // Mask with 0xC0 (binary 1100_0000) to keep only the top 2 bits, which encode how many bytes of data follow.
        byte dataLength = (byte)(desciptorByte & 0xC0);
        // Cast the numeric ID into our strongly-typed SensorDataDescriptor enum.
        SensorDataDescriptor descriptor = (SensorDataDescriptor)data;
        //Checking which of the first to bits are enabled
        // If bit 7 (0x80 = 1000_0000) is set, the reading occupies 4 bytes.
        if ((dataLength & 0x80) == 0x80)
            return new SensorDescriptor(descriptor, 4);
        // Otherwise, if bit 6 (0x40 = 0100_0000) is set, the reading occupies 2 bytes.
        if ((dataLength & 0x40) == 0x40)
            return new SensorDescriptor(descriptor, 2);
        // If neither top bit is set, the reading occupies 1 byte by default.
        return new SensorDescriptor(descriptor, 1);
    }

    /// <summary>
    /// Parses a complete STM 550B telegram byte buffer into a list of decoded sensor descriptors.
    /// </summary>
    /// <param name="data">
    /// A <c>Span&lt;byte&gt;</c> (a fast, zero-copy window over bytes in memory) holding the full telegram:
    /// 4-byte sequence counter, variable sensor entries, and 4-byte security signature.
    /// </param>
    /// <returns>A collection (<c>ICollection&lt;TelegramDescriptor&gt;</c>) of decoded fields and values.</returns>
    public ICollection<TelegramDescriptor> Encode(Span<byte> data)
    {
        // Create an empty list to collect decoded fields; "new()" infers List<TelegramDescriptor> from the left side.
        List<TelegramDescriptor> result = new();
        // The first 4 bytes are the packet's Sequence Counter; format them as an uppercase hex string.
        result.Add(new("Sequence Counter", Convert.ToHexString(data.Slice(0, 4).ToArray())));
        // The last 4 bytes are the cryptographic Security Signature; format them as hex as well.
        result.Add(new("Security Signature", Convert.ToHexString(data.Slice(data.Length - 4, 4).ToArray())));

        // Put all middle bytes (skipping the 4-byte header and 4-byte footer) into a FIFO Queue so we can read them in order.
        Queue<byte> buffer = new Queue<byte>(data.Slice(4, data.Length - 8).ToArray());
        // Keep reading sensor entries until every byte in the queue has been consumed.
        while (buffer.Count > 0)
        {
            // Pull the next descriptor header byte from the front of the queue.
            var value = buffer.Dequeue();
            // Prepare a temporary list to hold the raw value bytes for this single sensor reading.
            var dataset = new List<byte>();
            // Decode the header byte to learn which sensor type this is and how many bytes to read.
            var currentDescriptor = GetDescriptor(value);
            // Guard against truncated packets where the buffer runs out of bytes unexpectedly.
            try
            {

            // Dequeue bytes one by one until we have gathered the expected number of payload bytes.
            while (dataset.Count != currentDescriptor.datalength)
                dataset.Add(buffer.Dequeue());
            }
            catch (InvalidOperationException e)
            {
                // Queue.Dequeue() throws InvalidOperationException when empty; record a clear error entry.
                result.Add(new TelegramDescriptor(currentDescriptor.desciprot.ToString(), $"Error Invalid data length {dataset.Count} : {currentDescriptor.datalength}"));
                //Buffer is empty
                //return result;
            }
            // Convert the gathered bytes into a human-readable TelegramDescriptor and append it to the results.
            result.Add(SensorDataEncoderSelector(currentDescriptor.desciprot, dataset));
        }
        // Return the finished list of decoded sensor properties.
        return result;
    }

    /// <summary>
    /// Routes a sensor descriptor and its raw bytes to the matching decoding helper method.
    /// </summary>
    /// <param name="descriptor">The type of sensor reading.</param>
    /// <param name="dataset">The raw payload bytes for that reading.</param>
    /// <returns>A formatted <see cref="TelegramDescriptor"/> for the reading.</returns>
    private TelegramDescriptor SensorDataEncoderSelector(SensorDataDescriptor descriptor, List<byte> dataset)
    {
        // Match the sensor type using a switch statement and call the specialized decoder for each one.
        switch (descriptor)
        {
            case SensorDataDescriptor.TEMPERATURE: return new TelegramDescriptor(descriptor.ToString(), TemperatureEncoder(dataset));
            case SensorDataDescriptor.VOLTAGE: return new TelegramDescriptor(descriptor.ToString(), VoltageEncoder(dataset));
            case SensorDataDescriptor.ENERGY_LEVEL: return new TelegramDescriptor(descriptor.ToString(), EnergyLeverEncoder(dataset));
            case SensorDataDescriptor.ILLUMINATION_CELL: return new TelegramDescriptor(descriptor.ToString(), IlluminationEncoder(dataset));
            case SensorDataDescriptor.ILLUMINATION_SENSOR: return new TelegramDescriptor(descriptor.ToString(), IlluminationEncoder(dataset));
            case SensorDataDescriptor.HUMIDITY: return new TelegramDescriptor(descriptor.ToString(), HumidityEncoder(dataset));
            case SensorDataDescriptor.ACCELERATION: return new TelegramDescriptor(descriptor.ToString(), AccelerationEncoder(dataset));
            case SensorDataDescriptor.MAGNET: return new TelegramDescriptor(descriptor.ToString(), MagnetEncoder(dataset));
            case SensorDataDescriptor.OPTIONAL_DATA: return new TelegramDescriptor(descriptor.ToString(), Convert.ToHexString(dataset.ToArray()));
        }
        // Fallback descriptor if the sensor ID is not one of the known enum values above.
        return new TelegramDescriptor("unknown", "descriptor");
    }

    /// <summary>
    /// Decodes a 1-byte magnetic contact sensor reading into "Closed" or "Open".
    /// </summary>
    /// <param name="dataset">Expected to contain 1 byte.</param>
    /// <returns>"Closed" if value equals binary 10 (2), "Open" otherwise, or an error string.</returns>
    private string MagnetEncoder(List<byte> dataset)
    {
        // Guard clause: magnetic contact data must be exactly 1 byte long.
        if (dataset.Count != 1) return "Invalid data length";
        // Ternary operator (condition ? trueVal : falseVal): 0b10 (binary 2) indicates magnet is closed.
        return dataset[0] == 0b10 ? "Closed" : "Open";
    }

    /// <summary>
    /// Decodes a 4-byte 3-axis acceleration reading containing a 2-bit wake status
    /// and three 10-bit X, Y, Z gravitational acceleration values.
    /// </summary>
    /// <param name="dataset">Expected to contain 4 bytes in little-endian order.</param>
    /// <returns>A formatted string describing status and X/Y/Z acceleration in g-forces.</returns>
    private string AccelerationEncoder(List<byte> dataset)
    {
        // Guard clause: acceleration data requires exactly 4 bytes (32 bits total).
        if (dataset.Count != 4) return "Invalid data Length";
        // Combine the 4 bytes (least-significant byte first) into a single 32-bit integer using bit shifts (<<) and OR (|).
        var value = (dataset[3] << 24) | (dataset[2] << 16) | (dataset[1] << 8) | (dataset[0]);
        // Shift right by 30 bits to read the top 2 bits, which encode the accelerometer status.
        var status = value >> 30;
        // Translate the 2-bit status code into a readable description.
        string statusString = "out of bound";
        if (status == 1) statusString = "Periodic update";
        else if (status == 2) statusString = "Acceleration wake";
        else if (status == 3) statusString = "Disabled";

        // Mask the 10-bit segments for Z, Y, and X axes from the 32-bit packed value.
        float ZVector = value & 0b11_1111_1111;
        float YVector = value & 0b11_1111_1111_00_0000_0000 >> 10;
        float XVector = value & 0b11_1111_1111_00_0000_0000_00_0000_0000 >> 20;
        // Center around 512 (zero-g offset) and divide by 100 to convert raw counts into g units.
        ZVector = (ZVector - 512) / 100;
        YVector = (YVector - 512) / 100;
        XVector = (XVector - 512) / 100;

        // Format the status and 3-axis g-force readings using string interpolation ($"...").
        return $"{statusString} X = {XVector}g Y = {YVector}g Z = {ZVector}g";
    }

    /// <summary>
    /// Decodes a 1-byte relative humidity reading (0.5% resolution).
    /// </summary>
    /// <param name="dataset">Expected to contain 1 byte.</param>
    /// <returns>Formatted relative humidity string (e.g., "45.5 % r.h.").</returns>
    private string HumidityEncoder(List<byte> dataset)
    {
        // Guard clause: humidity requires exactly 1 byte.
        if (dataset.Count != 1)
            return "Invalid data Length";
        // Cast to float before dividing by 2 so fractional ".5" values are preserved.
        float value = ((float)dataset[0] / 2);
        return $"{value} % r.h.";
    }

    /// <summary>
    /// Decodes a 2-byte illumination reading in lux (lx).
    /// </summary>
    /// <param name="dataset">Expected to contain 2 bytes in little-endian order.</param>
    /// <returns>Formatted light level string in lux.</returns>
    private string IlluminationEncoder(List<byte> dataset)
    {
        // Guard clause: illumination requires exactly 2 bytes.
        if (dataset.Count != 2)
            return "Invalid data Length";
        // Combine high byte (dataset[1]) and low byte (dataset[0]) into a 16-bit integer.
        var value = ((dataset[1] << 8) | dataset[0]);
        return $"{value} lx";
    }

    /// <summary>
    /// Decodes a 1-byte energy storage level reading (0.5% resolution).
    /// </summary>
    /// <param name="dataset">Expected to contain 1 byte.</param>
    /// <returns>Formatted percentage string.</returns>
    private string EnergyLeverEncoder(List<byte> dataset)
    {
        // Guard clause: energy level requires exactly 1 byte.
        if (dataset.Count != 1)
            return "Invalid data Length";
        // Divide the raw byte by 2 to get percentage points.
        float value = ((float)dataset[0] / 2);
        return $"{value} %";
    }

    /// <summary>
    /// Decodes a 2-byte voltage reading (0.5 mV per raw unit).
    /// </summary>
    /// <param name="dataset">Expected to contain 2 bytes.</param>
    /// <returns>Formatted voltage string in millivolts (mV).</returns>
    private string VoltageEncoder(List<byte> dataset)
    {
        // Guard clause: voltage requires exactly 2 bytes.
        if (dataset.Count != 2)
            return "Invalid data Length";
        short value = 0;
        // Check system endianness, then read the 2 bytes as a signed 16-bit little-endian integer.
        if (BitConverter.IsLittleEndian)
            value = BinaryPrimitives.ReadInt16BigEndian(dataset.ToArray());
        value = BinaryPrimitives.ReadInt16LittleEndian(dataset.ToArray());
        // Multiply by 0.5 to scale raw units to millivolts.
        return $"{(value * 0.5)} mV";
    }

    /// <summary>
    /// Decodes a 2-byte temperature reading (0.01 °C per raw unit).
    /// </summary>
    /// <param name="dataset">Expected to contain 2 bytes.</param>
    /// <returns>Formatted temperature string rounded to 2 decimal places in °C.</returns>
    private string TemperatureEncoder(List<byte> dataset)
    {
        // Guard clause: temperature requires exactly 2 bytes.
        if (dataset.Count != 2)
            return "Invalid data Length";
        short value = 0;
        // Check system endianness, then read the 2 bytes as a signed 16-bit little-endian integer.
        if (BitConverter.IsLittleEndian)
            value = BinaryPrimitives.ReadInt16BigEndian(dataset.ToArray());
        value = BinaryPrimitives.ReadInt16LittleEndian(dataset.ToArray());
        // Multiply by 0.01 to convert hundredths of a degree into °C and format with 2 decimals.
        return $"{(value * 0.01).ToString("0.00")} °C";
    }
}
