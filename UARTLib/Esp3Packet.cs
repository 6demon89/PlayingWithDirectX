// ============================================================================
// File: Esp3Packet.cs
// Role in UART / EnOcean Hardware Layer:
//   Defines the core ESP3 packet data model (Esp3Packet), the binary frame
//   encoder (Esp3Codec) that turns packets into raw UART byte arrays with
//   sync bytes and CRC-8 checksums, legacy EEP telegram helpers (D2-14-41 and
//   A5-07-03), and the shared TELEGRAM_DATA_TYPES sensor category enum.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Encodes ESP3 packets and commands into raw wire-format byte frames ready to send over UART,
/// and constructs high-level <see cref="Esp3Packet"/> objects for Common Commands and ERP1/ERP2 radio telegrams.
/// </summary>
public static class Esp3Codec
{
    /// <summary>
    /// Serializes an <see cref="Esp3Packet"/> object into a complete ESP3 wire frame (including sync byte and both CRC-8 checksums).
    /// </summary>
    /// <param name="packet">The packet to encode.</param>
    /// <returns>The raw byte array ready to write to the serial port.</returns>
    public static byte[] BuildFrame(Esp3Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return BuildFrame(packet.PacketType, packet.Data, packet.OptionalData);
    }

    /// <summary>
    /// Serializes an ESP3 frame from a typed <see cref="Esp3PacketType"/> enum, payload data, and optional metadata.
    /// </summary>
    /// <param name="packetType">The ESP3 packet category.</param>
    /// <param name="data">The main payload bytes.</param>
    /// <param name="optionalData">Optional trailing metadata bytes (defaults to empty).</param>
    /// <returns>The complete ESP3 byte frame.</returns>
    public static byte[] BuildFrame(
        Esp3PacketType packetType,
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> optionalData = default)
        => BuildFrame((byte)packetType, data, optionalData);

    /// <summary>
    /// Serializes an ESP3 wire frame:
    /// <c>[0x55 Sync][DataLenHi][DataLenLo][OptLen][PacketType][CRC8H][Data...][OptionalData...][CRC8D]</c>.
    /// </summary>
    /// <param name="packetType">Raw 1-byte ESP3 packet type code.</param>
    /// <param name="data">Main payload bytes (<c>ReadOnlySpan&lt;byte&gt;</c>, up to 65,535 bytes).</param>
    /// <param name="optionalData">Optional metadata bytes (up to 255 bytes).</param>
    /// <returns>The complete framed byte array.</returns>
    public static byte[] BuildFrame(
        byte packetType,
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> optionalData = default)
    {
        // ESP3 forbids empty frames and limits Data to 16-bit length (65535) and OptionalData to 8-bit length (255).
        if (data.Length == 0 && optionalData.Length == 0)
            throw new ArgumentException("ESP3 frame must contain at least one data or optional data byte.");
        if (data.Length > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(data), "ESP3 data length cannot exceed 65535 bytes.");
        if (optionalData.Length > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(optionalData), "ESP3 optional data length cannot exceed 255 bytes.");

        ushort dataLen = (ushort)data.Length;
        byte optLen = (byte)optionalData.Length;

        // Allocate: 6-byte header (Sync + 4 header bytes + CRC8H) + Data + OptionalData + 1-byte CRC8D.
        var frame = new byte[6 + dataLen + optLen + 1];
        frame[0] = EnOceanConstants.SyncByte;
        // Split 16-bit dataLen into big-endian high byte (>> 8) and low byte (& 0xFF).
        frame[1] = (byte)(dataLen >> 8);
        frame[2] = (byte)(dataLen & 0xFF);
        frame[3] = optLen;
        frame[4] = packetType;
        // Calculate CRC8H over the 4 header bytes at indices 1..4 using AsSpan(1, 4).
        frame[5] = Crc8Calculator.CalculateCrc(frame.AsSpan(1, 4));

        // Copy main Data and OptionalData immediately after CRC8H.
        if (dataLen > 0)
            data.CopyTo(frame.AsSpan(6, dataLen));
        if (optLen > 0)
            optionalData.CopyTo(frame.AsSpan(6 + dataLen, optLen));

        // Calculate CRC8D over the combined Data + OptionalData region and store it in the final byte.
        frame[6 + dataLen + optLen] = Crc8Calculator.CalculateCrc(frame.AsSpan(6, dataLen + optLen));
        return frame;
    }

    /// <summary>
    /// Builds a complete framed byte array for an ESP3 Common Command (PacketType <c>0x05</c>).
    /// </summary>
    /// <param name="command">The Common Command code.</param>
    /// <param name="parameters">Optional command parameter bytes.</param>
    /// <param name="optionalData">Optional ESP3 metadata bytes.</param>
    /// <returns>The framed raw bytes ready for serial transmission.</returns>
    public static byte[] BuildCommonCommand(
        EnOceanCommonCommand command,
        ReadOnlySpan<byte> parameters = default,
        ReadOnlySpan<byte> optionalData = default)
    {
        // Prepend the 1-byte command code before any parameter bytes.
        var data = new byte[1 + parameters.Length];
        data[0] = (byte)command;
        if (!parameters.IsEmpty)
            parameters.CopyTo(data.AsSpan(1));

        return BuildFrame(Esp3PacketType.CommonCommand, data, optionalData);
    }

    /// <summary>
    /// Creates an <see cref="Esp3Packet"/> object representing an ESP3 Common Command (PacketType <c>0x05</c>).
    /// </summary>
    /// <param name="command">The Common Command code.</param>
    /// <param name="parameters">Optional parameter bytes.</param>
    /// <param name="optionalData">Optional ESP3 metadata bytes.</param>
    /// <returns>An <see cref="Esp3Packet"/> instance.</returns>
    public static Esp3Packet CreateCommonCommandPacket(
        EnOceanCommonCommand command,
        byte[]? parameters = null,
        byte[]? optionalData = null)
    {
        var paramLen = parameters?.Length ?? 0;
        var data = new byte[1 + paramLen];
        data[0] = (byte)command;
        if (parameters is not null && paramLen > 0)
            Array.Copy(parameters, 0, data, 1, paramLen);

        return new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.CommonCommand,
            Data = data,
            OptionalData = optionalData ?? Array.Empty<byte>()
        };
    }

    /// <summary>
    /// Builds an ESP3 Radio ERP1 (PacketType 0x01) transmit packet.
    /// Layout: [RORG][Payload...][SenderId(4)][Status(1)] + OptionalData (defaults to 7-byte broadcast optional data if omitted).
    /// </summary>
    /// <param name="rorg">The RORG telegram type byte (e.g., <c>0xF6</c> for RPS or <c>0xD2</c> for VLD).</param>
    /// <param name="payload">The sensor/actuator payload bytes.</param>
    /// <param name="senderId">Exactly 4 bytes representing the sender's EnOcean radio ID.</param>
    /// <param name="status">ERP1 status byte (defaults to <c>0x00</c>).</param>
    /// <param name="optionalData">Optional 7-byte ESP3 ERP1 optional metadata; uses broadcast defaults when <c>null</c>.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/> ready to encode and send.</returns>
    public static Esp3Packet CreateRadioErp1Packet(
        byte rorg,
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> senderId,
        byte status = 0x00,
        byte[]? optionalData = null)
    {
        if (senderId.Length != 4)
            throw new ArgumentException("EnOcean sender ID must be exactly 4 bytes.", nameof(senderId));

        // Assemble Data: [RORG(1)][Payload...][SenderId(4)][Status(1)].
        var data = new byte[1 + payload.Length + 4 + 1];
        data[0] = rorg;
        payload.CopyTo(data.AsSpan(1));
        senderId.CopyTo(data.AsSpan(1 + payload.Length));
        data[^1] = status;

        // Default ERP1 TX optional data: SubTelNum=3, DestId=FFFFFFFF (broadcast), dBm=0xFF, SecurityLevel=0
        var opt = optionalData ?? new byte[] { 0x03, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00 };

        return new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RadioErp1,
            Data = data,
            OptionalData = opt
        };
    }

    /// <summary>
    /// Builds an ESP3 Radio ERP2 (PacketType 0x0A) transmit packet (used by USB 400J, USB 500U, USB 515, TCM 515).
    /// </summary>
    /// <param name="erp2Payload">Serialized ERP2 frame bytes (header + addresses + payload).</param>
    /// <param name="optionalData">Optional ESP3 ERP2 metadata; defaults to <c>[0x03, 0xFF]</c>.</param>
    /// <returns>A constructed <see cref="Esp3Packet"/>.</returns>
    public static Esp3Packet CreateRadioErp2Packet(
        ReadOnlySpan<byte> erp2Payload,
        byte[]? optionalData = null)
    {
        if (erp2Payload.IsEmpty)
            throw new ArgumentException("ERP2 payload cannot be empty.", nameof(erp2Payload));

        // Default ERP2 TX optional data: SubTelNum=3, dBm=0xFF
        var opt = optionalData ?? new byte[] { 0x03, 0xFF };

        return new Esp3Packet
        {
            PacketType = (byte)Esp3PacketType.RadioErp2,
            Data = erp2Payload.ToArray(),
            OptionalData = opt
        };
    }
}

/// <summary>
/// Represents a single EnOcean Serial Protocol 3 (ESP3) packet exchanged with an EnOcean transceiver over UART.
/// </summary>
public class Esp3Packet
{
    /// <summary>Gets or sets the raw 1-byte ESP3 PacketType (for example, <c>0x01</c> = ERP1, <c>0x02</c> = Response).</summary>
    public byte PacketType { get; set; }

    /// <summary>Gets <see cref="PacketType"/> cast to the strongly-typed <see cref="Esp3PacketType"/> enum.</summary>
    public Esp3PacketType KnownPacketType => (Esp3PacketType)PacketType;

    // Backing field for the Data property so setting Data can also extract Status and Sender automatically.
    private byte[] _data = Array.Empty<byte>();

    /// <summary>
    /// Gets or sets the main packet payload bytes.
    /// Setting this property automatically updates <see cref="Status"/> and <see cref="Sender"/> for ERP1-style layouts.
    /// </summary>
    public byte[] Data
    {
        get => _data;
        set
        {
            // Never allow _data to become null; fall back to an empty array.
            _data = value ?? Array.Empty<byte>();
            if (_data.Length >= 5)
            {
                // In ERP1 packets, the last byte is Status and the 4 bytes before it are the Sender ID.
                Status = _data[^1];
                Sender = _data.Skip(_data.Length - 5).Take(4).ToArray();
            }
            else
            {
                Status = _data.Length > 0 ? _data[^1] : (byte)0;
                Sender = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF };
            }
        }
    }

    /// <summary>Gets or sets the ESP3 OptionalData bytes (such as destination ID, sub-telegram count, and RSSI dBm).</summary>
    public byte[] OptionalData { get; set; } = Array.Empty<byte>();

    /// <summary>Gets or sets the 4-byte Sender ID extracted from <see cref="Data"/> (defaults to <c>FF-FF-FF-FF</c>).</summary>
    public byte[] Sender { get; set; } = { 0xFF, 0xFF, 0xFF, 0xFF };

    /// <summary>Gets <see cref="Sender"/> packed into a 32-bit unsigned integer.</summary>
    public uint ReadSender => ConverterHelper.ConvertBytesToUint(Sender);

    /// <summary>Gets or sets the trailing status byte from <see cref="Data"/>.</summary>
    public byte Status { get; set; }

    /// <summary>Gets a value indicating whether this packet is an ESP3 <see cref="Esp3PacketType.Response"/> (<c>0x02</c>).</summary>
    public bool IsResponse => PacketType == (byte)Esp3PacketType.Response;

    /// <summary>
    /// Gets the <see cref="Esp3ReturnCode"/> if this packet is a non-empty Response packet; otherwise <c>null</c>.
    /// </summary>
    // C# note: "Esp3ReturnCode?" is a nullable enum; it holds null when the packet is not a Response.
    public Esp3ReturnCode? ReturnCode =>
        IsResponse && _data.Length > 0 ? (Esp3ReturnCode)_data[0] : null;

    /// <summary>
    /// Serializes this packet into a framed ESP3 byte array ready for serial transmission.
    /// </summary>
    /// <returns>The complete framed ESP3 byte array.</returns>
    public byte[] ToBytes() => Esp3Codec.BuildFrame(this);

    /// <summary>
    /// Formats a readable summary of the packet, attempting quick EEP decoding for A5/D2 radio packets
    /// and falling back to raw hex fields otherwise.
    /// </summary>
    /// <returns>A formatted text representation of the packet.</returns>
    public override string ToString()
    {
        try
        {
            if (PacketType == (byte)Esp3PacketType.RadioErp1 && Data.Length > 0)
            {
                if (Data[0] == 0xA5)
                    return A50703Telegram.Parse(Data, OptionalData).ToString();
                if (Data[0] == 0xD2)
                    return D21441SensorStatus.Parse(Data).ToString();
            }
        }
        catch
        {
            // Fall through to generic representation when payload doesn't match specific EEP profile
        }

        return $"Type:{PacketType}\t Data:{BitConverter.ToString(Data)}\t Optional:{BitConverter.ToString(OptionalData)}\tSender:{Convert.ToHexString(Sender)}";
    }
}

/// <summary>
/// Decodes and represents an EnOcean EEP <c>D2-14-41</c> (VLD Multi-Sensor: temperature, humidity,
/// illumination, magnet contact, and 3-axis accelerometer) ERP1 telegram.
/// </summary>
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

        // Scale each 8-bit raw sensor byte into physical units (C, %, lux, g).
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
        return $"Temp: {TemperatureC:F1}°C, Humidity: {HumidityPercent:F1}%, Light: {IlluminationLux:F0} lux, " +
               $"Magnet: {(MagnetOpen ? "Open" : "Closed")}, Accel: X={AccelX:F2}g Y={AccelY:F2}g Z={AccelZ:F2}g, " +
               $"Sender: {BitConverter.ToString(SenderId)}, Status: 0x{StatusByte:X2}, SubTelNum: {SubTelNum}";
    }
}

/// <summary>
/// Decodes and represents an EnOcean EEP <c>A5-07-03</c> (4BS Occupancy &amp; Illumination Sensor) telegram.
/// </summary>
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
        if (data is null || data.Length < 4 || data[0] != 0xA5)
            throw new ArgumentException("Invalid A5-07-03 telegram");

        // Ensure optional is non-null before calling LINQ Skip/Take on it.
        optional ??= Array.Empty<byte>();

        byte db0 = data[1];
        byte db1 = data[2];

        // Bit 7 (0b1000_0000) indicates occupancy presence; db1 scales linearly across 0..1000 lux.
        bool presence = (db0 & 0b1000_0000) != 0;
        double lux = db1 * 1000.0 / 255.0;

        var senderId = optional.Skip(1).Take(4).ToArray(); // optional[0] is subTelNum
        byte status = optional.Length > 5 ? optional[5] : (byte)0;

        // C# note: "[ ... ]" is a collection expression creating a populated List<TelegramTypeData>.
        List<TelegramTypeData> collection =
        [
            new(TELEGRAM_DATA_TYPES.Occupancy, presence ? 1 : 0),
            new(TELEGRAM_DATA_TYPES.IlluminationLux, lux),
        ];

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
        return $"Presence: {(PresenceDetected ? "Yes" : "No")}, Light: {LightLevelLux:F1} lux, Sender: {BitConverter.ToString(SenderId)}, Status: 0x{StatusByte:X2}";
    }
}

/// <summary>
/// Common interface implemented by decoded EEP telegrams that expose normalized <see cref="TelegramTypeData"/> readings.
/// </summary>
public interface EEPTelegram
{
    /// <summary>Gets the collection of normalized sensor/actuator data points extracted from the telegram.</summary>
    public List<TelegramTypeData> DataCollection { get; }
}

/// <summary>
/// Lightweight value-type pair linking a <see cref="TELEGRAM_DATA_TYPES"/> category to a numeric <c>double</c> reading.
/// </summary>
/// <remarks>
/// C# note: A <c>struct</c> is a value type stored inline rather than on the managed heap like a <c>class</c>.
/// </remarks>
public struct TelegramTypeData
{
    /// <summary>
    /// Initializes a new <see cref="TelegramTypeData"/> measurement pair.
    /// </summary>
    /// <param name="type">The semantic category of the reading (for example, Temperature or Occupancy).</param>
    /// <param name="data">The numeric measurement value.</param>
    public TelegramTypeData(TELEGRAM_DATA_TYPES type, double data)
    {
        Type = type;
        Data = data;
    }

    /// <summary>Gets or sets the semantic measurement category.</summary>
    public TELEGRAM_DATA_TYPES Type { get; set; }

    /// <summary>Gets or sets the numeric measurement value.</summary>
    public double Data { get; set; }
}

/// <summary>
/// Normalized physical and logical measurement categories used across EnOcean EEP decoders and telemetry charts.
/// </summary>
public enum TELEGRAM_DATA_TYPES
{
    // Switches & Inputs
    /// <summary>Switch or pushbutton pressed.</summary>
    ButtonPress,
    /// <summary>Switch or pushbutton released.</summary>
    ButtonRelease,
    /// <summary>Rocker switch state change.</summary>
    RockerSwitch,
    /// <summary>Door/window magnetic contact opened.</summary>
    ContactOpen,
    /// <summary>Door/window magnetic contact closed.</summary>
    ContactClosed,
    /// <summary>Hotel/room key card inserted into holder.</summary>
    KeyCardInserted,
    /// <summary>Hotel/room key card removed from holder.</summary>
    KeyCardRemoved,

    // Environmental Sensors
    /// <summary>Ambient or surface temperature (°C).</summary>
    Temperature,
    /// <summary>Relative humidity (% r.h.).</summary>
    Humidity,
    /// <summary>Ambient light level (lux).</summary>
    IlluminationLux,
    /// <summary>Room/zone occupancy presence state (1 = occupied, 0 = unoccupied).</summary>
    Occupancy,
    /// <summary>Motion detection trigger.</summary>
    Motion,
    /// <summary>Carbon dioxide concentration (ppm).</summary>
    CO2,
    /// <summary>Volatile organic compounds concentration.</summary>
    VOC,
    /// <summary>Barometric air pressure.</summary>
    Barometer,
    /// <summary>Ambient acoustic sound level.</summary>
    SoundLevel,
    /// <summary>Mechanical vibration / shock level.</summary>
    Vibration,

    // Energy & Power
    /// <summary>Battery charge or health level.</summary>
    BatteryStatus,
    /// <summary>Cumulative electrical energy consumption (kWh).</summary>
    EnergyConsumption,
    /// <summary>Instantaneous electrical power (W).</summary>
    PowerMeter,
    /// <summary>Electrical current (A).</summary>
    Current,
    /// <summary>Electrical supply voltage (V).</summary>
    Voltage,

    // Actuators
    /// <summary>On/off or percentage switch output level.</summary>
    SwitchLevel,
    /// <summary>Dimming level percentage.</summary>
    DimmerLevel,
    /// <summary>Motorized blind or shutter position.</summary>
    MotorControl,
    /// <summary>HVAC radiator/pipe valve opening percentage.</summary>
    ValvePosition,
    /// <summary>Target HVAC temperature or percentage setpoint.</summary>
    HvacSetpoint,
    /// <summary>HVAC ventilation fan speed stage.</summary>
    FanSpeed,

    // Alarms & Status
    /// <summary>Smoke detector alarm state.</summary>
    SmokeAlarm,
    /// <summary>Water leak detector alarm state.</summary>
    WaterLeak,
    /// <summary>General hardware fault indicator.</summary>
    FaultStatus,
    /// <summary>Enclosure tamper switch triggered.</summary>
    Tamper,
    /// <summary>Device-reported error condition.</summary>
    DeviceError,

    // Multi-sensor / Composite
    /// <summary>Combined multi-sensor reading packet.</summary>
    MultiSensorCombo,

    // Meta / System
    /// <summary>Device Teach-In pairing telegram.</summary>
    DeviceTeachIn,
    /// <summary>Device capability advertisement.</summary>
    DeviceCapability,
    /// <summary>Vendor-specific proprietary payload.</summary>
    ManufacturerSpecific
}

