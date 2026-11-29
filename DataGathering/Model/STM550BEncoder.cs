// STM550BEncoder.cs: Decodes raw Bluetooth Low Energy (BLE) sensor telegrams transmitted by an EnOcean STM 550B multisensor.
// It extracts the sequence counter, security signature, and individual sensor readings (temperature, humidity, light, voltage, acceleration, magnet).

// Imports core system types (Span, Convert, BitConverter).
using System;
// Imports BinaryPrimitives for reading multi-byte integers with explicit endianness (byte order).
using System.Buffers.Binary;
// Imports generic collection types such as List<T>, Queue<T>, and ICollection<T>.
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

// Places these model types in the DataGathering.Model namespace.
namespace DataGathering.Model;

/// <summary>
/// Immutable data record holding the raw fields of a received BLE telegram.
/// A "record" in C# is a concise class primarily used to store immutable data values.
/// </summary>
/// <param name="Address">64-bit Bluetooth device address.</param>
/// <param name="dBm">Received signal strength indicator (RSSI) in decibel-milliwatts.</param>
/// <param name="Manufacturer">16-bit Bluetooth SIG manufacturer/company identifier (e.g., 0x03DA for EnOcean).</param>
/// <param name="Data">Raw manufacturer-specific payload byte array.</param>
public record TelegramRaw(ulong Address, short dBm, ushort Manufacturer, byte[] Data);

/// <summary>
/// Immutable key-value record representing one decoded sensor field for display in the UI ListView.
/// </summary>
/// <param name="Property">Name of the decoded field (e.g., "TEMPERATURE", "HUMIDITY", "Sequence Counter").</param>
/// <param name="Value">Formatted human-readable measurement or hex string (e.g., "22.50 °C").</param>
public record TelegramDescriptor(string Property, string Value);


/// <summary>
/// Parses and decodes EnOcean STM550B BLE manufacturer-specific telegram payloads into <see cref="TelegramDescriptor"/> items.
/// "internal" means this class is accessible only within the DataGathering assembly.
/// </summary>
internal class STM550BEncoder
{
    /// <summary>
    /// EnOcean BLE sensor descriptor IDs encoded in the lower 6 bits of each sensor header byte.
    /// ": byte" stores each enum constant as a single 8-bit unsigned byte.
    /// </summary>
    public enum SensorDataDescriptor : byte
    {
        /// <summary>Ambient temperature measurement (2 bytes, scaled by 0.01 °C).</summary>
        TEMPERATURE = 0,
        /// <summary>Energy storage / supply voltage measurement (2 bytes, scaled by 0.5 mV).</summary>
        VOLTAGE = 1,
        /// <summary>Available energy level percentage (1 byte, scaled by 0.5 %).</summary>
        ENERGY_LEVEL = 2,
        /// <summary>Solar cell illumination level (2 bytes, lux).</summary>
        ILLUMINATION_CELL = 4,
        /// <summary>Dedicated light sensor illumination level (2 bytes, lux).</summary>
        ILLUMINATION_SENSOR = 5,
        /// <summary>Relative humidity measurement (1 byte, scaled by 0.5 % r.h.).</summary>
        HUMIDITY = 6,
        /// <summary>3-axis acceleration vector and wake/status bits (4 bytes).</summary>
        ACCELERATION = 10,
        /// <summary>Magnetic contact open/closed state (1 byte).</summary>
        MAGNET = 35,
        /// <summary>Optional user-defined raw data payload.</summary>
        OPTIONAL_DATA = 60
    }

    /// <summary>
    /// Private helper record pairing a parsed <see cref="SensorDataDescriptor"/> type with its byte payload length.
    /// </summary>
    /// <param name="desciprot">Parsed sensor descriptor enum value.</param>
    /// <param name="datalength">Number of data bytes that follow this descriptor byte (1, 2, or 4).</param>
    record SensorDescriptor(SensorDataDescriptor desciprot, byte datalength);

    /// <summary>
    /// Extracts the sensor type and data byte length from a single EnOcean descriptor byte.
    /// The top 2 bits (0xC0) encode the payload length, and the bottom 6 bits (0x3F) encode the sensor ID.
    /// </summary>
    /// <param name="desciptorByte">Raw 8-bit descriptor header byte read from the telegram stream.</param>
    /// <returns>A <see cref="SensorDescriptor"/> containing the sensor type and payload byte count.</returns>
    private SensorDescriptor GetDescriptor(byte desciptorByte)
    {
        // Bitwise AND with 0x3F (binary 0011_1111) keeps only the lower 6 bits for the sensor type ID.
        byte data = (byte)(desciptorByte & 0x3F);
        // Bitwise AND with 0xC0 (binary 1100_0000) keeps only the upper 2 size bits.
        byte dataLength = (byte)(desciptorByte & 0xC0);
        // Cast the numeric 6-bit ID to the SensorDataDescriptor enum.
        SensorDataDescriptor descriptor = (SensorDataDescriptor)data;
        //Checking which of the first to bits are enabled
        // If bit 7 (0x80 = 1000_0000) is set, the sensor value is 4 bytes long.
        if ((dataLength & 0x80) == 0x80)
            return new SensorDescriptor(descriptor, 4);
        // If bit 6 (0x40 = 0100_0000) is set, the sensor value is 2 bytes long.
        if ((dataLength & 0x40) == 0x40)
            return new SensorDescriptor(descriptor, 2);
        // Otherwise neither size bit is set, meaning a 1-byte sensor value.
        return new SensorDescriptor(descriptor, 1);
    }

    /// <summary>
    /// Decodes a complete STM550B manufacturer-data byte span into a collection of labeled descriptors.
    /// "Span&lt;byte&gt;" provides a fast, zero-allocation view over a contiguous block of bytes.
    /// </summary>
    /// <param name="data">Raw manufacturer-specific payload bytes (4-byte counter + sensor data + 4-byte signature).</param>
    /// <returns>A collection of <see cref="TelegramDescriptor"/> entries ready for display.</returns>
    public ICollection<TelegramDescriptor> Encode(Span<byte> data)
    {
        // Initialize the output list that will hold all decoded fields.
        List<TelegramDescriptor> result = new();
        // First 4 bytes of the EnOcean BLE telegram are the rolling Sequence Counter, formatted as hex.
        result.Add(new("Sequence Counter", Convert.ToHexString(data.Slice(0, 4).ToArray())));
        // Last 4 bytes are the AES-CMAC Security Signature, formatted as hex.
        result.Add(new("Security Signature", Convert.ToHexString(data.Slice(data.Length - 4, 4).ToArray())));

        // Load the middle section (everything between the 4-byte counter and 4-byte signature) into a FIFO Queue.
        Queue<byte> buffer = new Queue<byte>(data.Slice(4, data.Length - 8).ToArray());
        // Read descriptor headers and their corresponding sensor payload bytes until the queue is empty.
        while (buffer.Count > 0)
        {
            // Pop the next descriptor header byte from the front of the queue.
            var value = buffer.Dequeue();
            var dataset = new List<byte>();
            // Determine which sensor this is and how many payload bytes belong to it.
            var currentDescriptor = GetDescriptor(value);
            // Pop the exact number of payload bytes specified by datalength.
            while (dataset.Count != currentDescriptor.datalength)
                dataset.Add(buffer.Dequeue());
            // Decode those raw bytes using the matching sensor-specific converter and append the result.
            result.Add(SensorDataEncoderSelector(currentDescriptor.desciprot, dataset));
        }
        return result;
    }

    /// <summary>
    /// Routes a sensor's raw byte list to the appropriate value-formatting helper based on its descriptor type.
    /// </summary>
    /// <param name="descriptor">The parsed <see cref="SensorDataDescriptor"/> identifying the sensor type.</param>
    /// <param name="dataset">The raw payload bytes for this sensor reading.</param>
    /// <returns>A <see cref="TelegramDescriptor"/> containing the sensor name and formatted reading.</returns>
    private TelegramDescriptor SensorDataEncoderSelector(SensorDataDescriptor descriptor, List<byte> dataset)
    {
        // Match the descriptor enum value to its specialized decoder method.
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
        // Fallback descriptor if an unrecognized sensor ID is encountered.
        return new TelegramDescriptor("unknown", "descriptor");
    }

    /// <summary>
    /// Decodes a 1-byte magnet contact sensor value into "Closed" or "Open".
    /// </summary>
    /// <param name="dataset">1-byte list representing the magnet contact status.</param>
    /// <returns>"Closed" when equal to binary 0b10 (2), "Open" otherwise, or an error string if length != 1.</returns>
    private string MagnetEncoder(List<byte> dataset)
    {
        if (dataset.Count != 1) return "Invalid data length";
        // Ternary operator: if byte equals binary 10 (decimal 2), contact is Closed; otherwise Open.
        return dataset[0] == 0b10 ? "Closed" : "Open";
    }

    /// <summary>
    /// Decodes a 4-byte packed acceleration reading into status plus X, Y, and Z forces in g.
    /// Bits 31..30 hold status; 10-bit segments hold Z, Y, and X acceleration with a 512 offset.
    /// </summary>
    /// <param name="dataset">4-byte little-endian acceleration payload.</param>
    /// <returns>Formatted status and X/Y/Z acceleration string in g units.</returns>
    private string AccelerationEncoder(List<byte> dataset)
    {
        if (dataset.Count != 4) return "Invalid data Length";
        // Combine 4 little-endian bytes into a single 32-bit integer using left-shifts (<<) and bitwise OR (|).
        var value = (dataset[3] << 24) | (dataset[2] << 16) | (dataset[1] << 8) | (dataset[0]);
        // Right-shift by 30 bits to read the top 2 status bits.
        var status = value >> 30;
        string statusString = "out of bound";
        if (status == 1) statusString = "Periodic update";
        else if (status == 2) statusString = "Acceleration wake";
        else if (status == 3) statusString = "Disabled";

        // Bitmask the 10-bit axis fields (0b11_1111_1111 = 1023) for Z, Y, and X components.
        float ZVector = value & 0b11_1111_1111;
        float YVector = value & 0b11_1111_1111_00_0000_0000 >> 10;
        float XVector = value & 0b11_1111_1111_00_0000_0000_00_0000_0000 >> 20;
        // Center around zero by subtracting midpoint 512 and scale by 1/100 to convert to g.
        ZVector = (ZVector - 512) / 100;
        YVector = (YVector - 512) / 100;
        XVector = (XVector - 512) / 100;

        return $"{statusString} X = {XVector}g Y = {YVector}g Z = {ZVector}g";
    }

    /// <summary>
    /// Decodes a 1-byte relative humidity reading (0.5 % r.h. per bit).
    /// </summary>
    /// <param name="dataset">1-byte humidity payload.</param>
    /// <returns>Formatted relative humidity string with "% r.h." unit.</returns>
    private string HumidityEncoder(List<byte> dataset)
    {
        if (dataset.Count != 1)
            return "Invalid data Length";
        // Cast to float before dividing by 2 so fractional 0.5% steps are preserved.
        float value = ((float)dataset[0] / 2);
        return $"{value} % r.h.";
    }

    /// <summary>
    /// Decodes a 2-byte little-endian illumination reading in lux (lx).
    /// </summary>
    /// <param name="dataset">2-byte illumination payload.</param>
    /// <returns>Formatted light intensity string in lux ("lx").</returns>
    private string IlluminationEncoder(List<byte> dataset)
    {
        if (dataset.Count != 2)
            return "Invalid data Length";
        // Combine high byte (dataset[1] shifted left 8 bits) and low byte (dataset[0]) into an integer lux value.
        var value = ((dataset[1] << 8) | dataset[0]);
        return $"{value} lx";
    }

    /// <summary>
    /// Decodes a 1-byte energy storage level reading (0.5 % per bit).
    /// </summary>
    /// <param name="dataset">1-byte energy level payload.</param>
    /// <returns>Formatted energy percentage string.</returns>
    private string EnergyLeverEncoder(List<byte> dataset)
    {
        if (dataset.Count != 1)
            return "Invalid data Length";
        // Divide raw byte by 2.0 to convert 0.5%-resolution steps into percentage.
        float value = ((float)dataset[0] / 2);
        return $"{value} %";
    }

    /// <summary>
    /// Decodes a 2-byte signed 16-bit voltage reading (0.5 mV per bit).
    /// </summary>
    /// <param name="dataset">2-byte voltage payload.</param>
    /// <returns>Formatted voltage string in millivolts ("mV").</returns>
    private string VoltageEncoder(List<byte> dataset)
    {
        if (dataset.Count != 2)
            return "Invalid data Length";
        short value = 0;
        // Check CPU endianness and read a 16-bit signed integer using BinaryPrimitives.
        if (BitConverter.IsLittleEndian)
            value = BinaryPrimitives.ReadInt16BigEndian(dataset.ToArray());
        value = BinaryPrimitives.ReadInt16LittleEndian(dataset.ToArray());
        // Multiply raw integer by 0.5 mV resolution.
        return $"{(value * 0.5)} mV";
    }

    /// <summary>
    /// Decodes a 2-byte signed 16-bit temperature reading (0.01 °C per bit).
    /// </summary>
    /// <param name="dataset">2-byte temperature payload.</param>
    /// <returns>Formatted temperature string rounded to 2 decimal places ("0.00 °C").</returns>
    private string TemperatureEncoder(List<byte> dataset)
    {
        if (dataset.Count != 2)
            return "Invalid data Length";
        short value = 0;
        // Check CPU endianness and read a 16-bit signed integer using BinaryPrimitives.
        if (BitConverter.IsLittleEndian)
            value = BinaryPrimitives.ReadInt16BigEndian(dataset.ToArray());
        value = BinaryPrimitives.ReadInt16LittleEndian(dataset.ToArray());
        // Multiply raw integer by 0.01 °C resolution and format with two decimal places.
        return $"{(value * 0.01).ToString("0.00")} °C";
    }
}

