namespace UARTLib;

public static class Esp3Codec
{
    public static byte[] BuildFrame(Esp3Packet packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return BuildFrame(packet.PacketType, packet.Data, packet.OptionalData);
    }

    public static byte[] BuildFrame(
        Esp3PacketType packetType,
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> optionalData = default)
        => BuildFrame((byte)packetType, data, optionalData);

    public static byte[] BuildFrame(
        byte packetType,
        ReadOnlySpan<byte> data,
        ReadOnlySpan<byte> optionalData = default)
    {
        if (data.Length == 0 && optionalData.Length == 0)
            throw new ArgumentException("ESP3 frame must contain at least one data or optional data byte.");
        if (data.Length > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(data), "ESP3 data length cannot exceed 65535 bytes.");
        if (optionalData.Length > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(optionalData), "ESP3 optional data length cannot exceed 255 bytes.");

        ushort dataLen = (ushort)data.Length;
        byte optLen = (byte)optionalData.Length;

        var frame = new byte[6 + dataLen + optLen + 1];
        frame[0] = EnOceanConstants.SyncByte;
        frame[1] = (byte)(dataLen >> 8);
        frame[2] = (byte)(dataLen & 0xFF);
        frame[3] = optLen;
        frame[4] = packetType;
        frame[5] = Crc8Calculator.CalculateCrc(frame.AsSpan(1, 4));

        if (dataLen > 0)
            data.CopyTo(frame.AsSpan(6, dataLen));
        if (optLen > 0)
            optionalData.CopyTo(frame.AsSpan(6 + dataLen, optLen));

        frame[6 + dataLen + optLen] = Crc8Calculator.CalculateCrc(frame.AsSpan(6, dataLen + optLen));
        return frame;
    }

    public static byte[] BuildCommonCommand(
        EnOceanCommonCommand command,
        ReadOnlySpan<byte> parameters = default,
        ReadOnlySpan<byte> optionalData = default)
    {
        var data = new byte[1 + parameters.Length];
        data[0] = (byte)command;
        if (!parameters.IsEmpty)
            parameters.CopyTo(data.AsSpan(1));

        return BuildFrame(Esp3PacketType.CommonCommand, data, optionalData);
    }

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
    public static Esp3Packet CreateRadioErp1Packet(
        byte rorg,
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> senderId,
        byte status = 0x00,
        byte[]? optionalData = null)
    {
        if (senderId.Length != 4)
            throw new ArgumentException("EnOcean sender ID must be exactly 4 bytes.", nameof(senderId));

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

public class Esp3Packet
{
    public byte PacketType { get; set; }

    public Esp3PacketType KnownPacketType => (Esp3PacketType)PacketType;

    private byte[] _data = Array.Empty<byte>();
    public byte[] Data
    {
        get => _data;
        set
        {
            _data = value ?? Array.Empty<byte>();
            if (_data.Length >= 5)
            {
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

    public byte[] OptionalData { get; set; } = Array.Empty<byte>();
    public byte[] Sender { get; set; } = { 0xFF, 0xFF, 0xFF, 0xFF };
    public uint ReadSender => ConverterHelper.ConvertBytesToUint(Sender);
    public byte Status { get; set; }

    public bool IsResponse => PacketType == (byte)Esp3PacketType.Response;

    public Esp3ReturnCode? ReturnCode =>
        IsResponse && _data.Length > 0 ? (Esp3ReturnCode)_data[0] : null;

    public byte[] ToBytes() => Esp3Codec.BuildFrame(this);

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

// D2-14-41
public class D21441SensorStatus
{
    public double TemperatureC { get; set; }
    public double HumidityPercent { get; set; }
    public double IlluminationLux { get; set; }
    public bool MagnetOpen { get; set; }
    public double AccelX { get; set; }
    public double AccelY { get; set; }
    public double AccelZ { get; set; }
    public byte CommandId { get; set; }
    public byte[] SenderId { get; set; } = Array.Empty<byte>();
    public byte StatusByte { get; set; }
    public byte SubTelNum { get; set; }

    public static D21441SensorStatus Parse(byte[] data)
    {
        if (data is null || data.Length < 15 || data[0] != 0xD2)
            throw new ArgumentException("Invalid D2-14-41 telegram");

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

    public override string ToString()
    {
        return $"Temp: {TemperatureC:F1}°C, Humidity: {HumidityPercent:F1}%, Light: {IlluminationLux:F0} lux, " +
               $"Magnet: {(MagnetOpen ? "Open" : "Closed")}, Accel: X={AccelX:F2}g Y={AccelY:F2}g Z={AccelZ:F2}g, " +
               $"Sender: {BitConverter.ToString(SenderId)}, Status: 0x{StatusByte:X2}, SubTelNum: {SubTelNum}";
    }
}

public class A50703Telegram : EEPTelegram
{
    public bool PresenceDetected { get; set; }
    public double LightLevelLux { get; set; }
    public byte[] SenderId { get; set; } = Array.Empty<byte>();
    public byte StatusByte { get; set; }
    public List<TelegramTypeData> DataCollection { get; private set; } = new();

    public static A50703Telegram Parse(byte[] data, byte[] optional)
    {
        if (data is null || data.Length < 4 || data[0] != 0xA5)
            throw new ArgumentException("Invalid A5-07-03 telegram");

        optional ??= Array.Empty<byte>();

        byte db0 = data[1];
        byte db1 = data[2];

        bool presence = (db0 & 0b1000_0000) != 0;
        double lux = db1 * 1000.0 / 255.0;

        var senderId = optional.Skip(1).Take(4).ToArray(); // optional[0] is subTelNum
        byte status = optional.Length > 5 ? optional[5] : (byte)0;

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

    public override string ToString()
    {
        return $"Presence: {(PresenceDetected ? "Yes" : "No")}, Light: {LightLevelLux:F1} lux, Sender: {BitConverter.ToString(SenderId)}, Status: 0x{StatusByte:X2}";
    }
}

public interface EEPTelegram
{
    public List<TelegramTypeData> DataCollection { get; }
}

public struct TelegramTypeData
{
    public TelegramTypeData(TELEGRAM_DATA_TYPES type, double data)
    {
        Type = type;
        Data = data;
    }

    public TELEGRAM_DATA_TYPES Type { get; set; }
    public double Data { get; set; }
}

public enum TELEGRAM_DATA_TYPES
{
    // Switches & Inputs
    ButtonPress,
    ButtonRelease,
    RockerSwitch,
    ContactOpen,
    ContactClosed,
    KeyCardInserted,
    KeyCardRemoved,

    // Environmental Sensors
    Temperature,
    Humidity,
    IlluminationLux,
    Occupancy,
    Motion,
    CO2,
    VOC,
    Barometer,
    SoundLevel,
    Vibration,

    // Energy & Power
    BatteryStatus,
    EnergyConsumption,
    PowerMeter,
    Current,
    Voltage,

    // Actuators
    SwitchLevel,
    DimmerLevel,
    MotorControl,
    ValvePosition,
    HvacSetpoint,
    FanSpeed,

    // Alarms & Status
    SmokeAlarm,
    WaterLeak,
    FaultStatus,
    Tamper,
    DeviceError,

    // Multi-sensor / Composite
    MultiSensorCombo,

    // Meta / System
    DeviceTeachIn,
    DeviceCapability,
    ManufacturerSpecific
}

