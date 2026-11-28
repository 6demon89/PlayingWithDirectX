using System.Collections.Concurrent;
using System.Globalization;

namespace UARTLib;

/// <summary>
/// Single decoded physical or logical field from an EnOcean EEP telegram.
/// </summary>
public sealed record EepFieldValue(
    string Name,
    string Value,
    string Unit,
    double? NumericValue = null,
    TELEGRAM_DATA_TYPES? DataType = null);

/// <summary>
/// Metadata describing a supported EnOcean Equipment Profile (EEP).
/// </summary>
public sealed record EepProfileInfo(
    string ProfileId,
    EnOceanRorg Rorg,
    byte Func,
    byte Type,
    string Title,
    string SamplePayloadHex = "");

/// <summary>
/// Full decoded representation of any ESP3 / ERP1 / ERP2 / EEP telegram.
/// </summary>
public sealed class EepDecodedTelegram
{
    public string Protocol { get; init; } = "ESP3";
    public string RorgHex { get; init; } = string.Empty;
    public string RorgName { get; init; } = string.Empty;
    public string ProfileId { get; init; } = string.Empty;
    public string ProfileTitle { get; init; } = string.Empty;
    public string SenderHex { get; init; } = string.Empty;
    public string DestinationHex { get; init; } = "FFFFFFFF";
    public int? RssiDbm { get; init; }
    public byte StatusByte { get; init; }
    public bool IsTeachIn { get; init; }
    public string? LearnedProfileId { get; init; }
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyList<EepFieldValue> Fields { get; init; } = Array.Empty<EepFieldValue>();
}

/// <summary>
/// Comprehensive EnOcean Equipment Profile (EEP) decoder, encoder, and per-sender profile registry
/// supporting RPS (F6), 1BS (D5), 4BS (A5), VLD (D2), UTE (D4), ERP1, and ERP2 telegrams.
/// </summary>
public sealed class EepRegistry
{
    private readonly ConcurrentDictionary<string, string> _senderProfileBindings = new(StringComparer.OrdinalIgnoreCase);

    public static EepRegistry Default { get; } = new();

    public static IReadOnlyList<EepProfileInfo> SupportedProfiles { get; } = new EepProfileInfo[]
    {
        // RPS (F6)
        new("F6-02-01", EnOceanRorg.Rps, 0x02, 0x01, "Rocker Switch, 2 Rocker (Application Style 1)", "30"),
        new("F6-02-02", EnOceanRorg.Rps, 0x02, 0x02, "Rocker Switch, 2 Rocker (Application Style 2)", "10"),
        new("F6-03-01", EnOceanRorg.Rps, 0x03, 0x01, "Rocker Switch, 4 Rocker", "10"),
        new("F6-04-01", EnOceanRorg.Rps, 0x04, 0x01, "Key Card Activated Switch", "70"),
        new("F6-10-00", EnOceanRorg.Rps, 0x10, 0x00, "Mechanical Window Handle", "F0"),

        // 1BS (D5)
        new("D5-00-01", EnOceanRorg.OneBs, 0x00, 0x01, "Single Input Contact (Door/Window)", "09"),

        // 4BS (A5)
        new("A5-02-01", EnOceanRorg.FourBs, 0x02, 0x01, "Temperature Sensor (-40°C..0°C)", "00 00 80 08"),
        new("A5-02-05", EnOceanRorg.FourBs, 0x02, 0x05, "Temperature Sensor (0°C..+40°C)", "00 00 70 08"),
        new("A5-02-06", EnOceanRorg.FourBs, 0x02, 0x06, "Temperature Sensor (+10°C..+50°C)", "00 00 80 08"),
        new("A5-02-20", EnOceanRorg.FourBs, 0x02, 0x20, "10-Bit Temperature Sensor (-10°C..+41.2°C)", "00 01 90 08"),
        new("A5-02-30", EnOceanRorg.FourBs, 0x02, 0x30, "10-Bit Temperature Sensor (-40°C..+62.3°C)", "00 02 00 08"),
        new("A5-04-01", EnOceanRorg.FourBs, 0x04, 0x01, "Temperature & Humidity (0..40°C, 0..100%)", "00 80 80 0A"),
        new("A5-04-02", EnOceanRorg.FourBs, 0x04, 0x02, "Temperature & Humidity (-20..60°C, 0..100%)", "00 80 80 0A"),
        new("A5-04-03", EnOceanRorg.FourBs, 0x04, 0x03, "10-Bit Temp & Humidity (-20..60°C, 0..100%)", "80 02 00 08"),
        new("A5-06-01", EnOceanRorg.FourBs, 0x06, 0x01, "Light Sensor (300..60000 lx)", "FF 80 00 09"),
        new("A5-06-02", EnOceanRorg.FourBs, 0x06, 0x02, "Light Sensor (0..1020 lx)", "FF 00 80 08"),
        new("A5-07-01", EnOceanRorg.FourBs, 0x07, 0x01, "Occupancy Sensor with Supply Voltage", "A0 00 80 09"),
        new("A5-07-03", EnOceanRorg.FourBs, 0x07, 0x03, "Occupancy & Illumination Sensor", "A0 80 80 88"),
        new("A5-08-01", EnOceanRorg.FourBs, 0x08, 0x01, "Light, Temp & Occupancy Sensor (0..510 lx, 0..51°C)", "A0 80 80 0A"),
        new("A5-09-04", EnOceanRorg.FourBs, 0x09, 0x04, "CO2, Humidity & Temperature Sensor", "64 50 5A 0A"),
        new("A5-10-03", EnOceanRorg.FourBs, 0x10, 0x03, "Room Operating Panel (Temp + Setpoint)", "00 80 80 08"),
        new("A5-12-01", EnOceanRorg.FourBs, 0x12, 0x01, "Automated Meter Reading (Electricity)", "00 01 23 0C"),
        new("A5-20-01", EnOceanRorg.FourBs, 0x20, 0x01, "HVAC Battery Powered Valve Actuator", "32 00 80 08"),
        new("A5-38-08", EnOceanRorg.FourBs, 0x38, 0x08, "Central Command (Switching / Dimming)", "01 00 00 09"),

        // VLD (D2)
        new("D2-01-01", EnOceanRorg.Vld, 0x01, 0x01, "Electronic Switch / Actuator", "04 60 E4"),
        new("D2-01-0F", EnOceanRorg.Vld, 0x01, 0x0F, "Electronic Switch with Energy Metering", "04 60 E4"),
        new("D2-05-00", EnOceanRorg.Vld, 0x05, 0x00, "Blinds Control Position & Angle", "04 32 1E 00"),
        new("D2-14-41", EnOceanRorg.Vld, 0x14, 0x41, "Multi-Sensor (Temp, Hum, Lux, Accel, Magnet)", "80 80 64 01 7F 7F 7F 01"),
        new("D2-32-00", EnOceanRorg.Vld, 0x32, 0x00, "AC Current Clamp (Single Phase)", "00 00 64"),

        // UTE (D4)
        new("D4-00-00", EnOceanRorg.Ute, 0x00, 0x00, "Universal Bidirectional Teach-In (UTE)", "A0 01 46 00 01 01 D2")
    };

    public void BindSenderProfile(string senderHex, string profileId)
    {
        if (string.IsNullOrWhiteSpace(senderHex) || string.IsNullOrWhiteSpace(profileId))
            return;
        _senderProfileBindings[NormalizeHex(senderHex)] = profileId.Trim().ToUpperInvariant();
    }

    public bool TryGetSenderProfile(string senderHex, out string? profileId)
    {
        if (string.IsNullOrWhiteSpace(senderHex))
        {
            profileId = null;
            return false;
        }
        return _senderProfileBindings.TryGetValue(NormalizeHex(senderHex), out profileId);
    }

    public IReadOnlyDictionary<string, string> GetAllSenderBindings() =>
        new Dictionary<string, string>(_senderProfileBindings, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Decodes ANY ESP3 packet (ERP1, ERP2, CommonCommand, Response, Event, SmartAck, RemoteMan).
    /// Automatically applies learned or manually bound EEP profiles by Sender ID.
    /// </summary>
    public EepDecodedTelegram DecodeEsp3(Esp3Packet packet, string? explicitProfileId = null)
    {
        ArgumentNullException.ThrowIfNull(packet);

        if (Erp1Telegram.TryParse(packet, out var erp1) && erp1 is not null)
        {
            return DecodeRadio("ERP1", erp1.Rorg, erp1.Payload, erp1.SenderHex, erp1.DestinationHex, erp1.Status, erp1.RssiDbm, explicitProfileId);
        }

        if (Erp2Telegram.TryParse(packet, out var erp2) && erp2 is not null)
        {
            return DecodeRadio("ERP2", erp2.MappedRorg, erp2.Payload, erp2.OriginatorHex, erp2.DestinationHex, 0, erp2.RssiDbm, explicitProfileId);
        }

        string desc = Esp3CommandFactory.DescribePacket(packet);
        return new EepDecodedTelegram
        {
            Protocol = "ESP3",
            RorgHex = $"0x{packet.PacketType:X2}",
            RorgName = packet.KnownPacketType.ToString(),
            ProfileId = packet.KnownPacketType.ToString(),
            ProfileTitle = packet.KnownPacketType.ToString(),
            SenderHex = Convert.ToHexString(packet.Sender),
            StatusByte = packet.Status,
            Summary = desc,
            Fields = new[]
            {
                new EepFieldValue("PacketType", $"{packet.KnownPacketType} (0x{packet.PacketType:X2})", string.Empty),
                new EepFieldValue("Data", Convert.ToHexString(packet.Data), "hex"),
                new EepFieldValue("OptionalData", Convert.ToHexString(packet.OptionalData), "hex")
            }
        };
    }

    public EepDecodedTelegram DecodeRadio(
        string protocol,
        EnOceanRorg rorg,
        byte[] payload,
        string senderHex,
        string destinationHex = "FFFFFFFF",
        byte status = 0,
        int? rssiDbm = null,
        string? explicitProfileId = null)
    {
        string? profileId = explicitProfileId;
        if (string.IsNullOrWhiteSpace(profileId))
            TryGetSenderProfile(senderHex, out profileId);

        return rorg switch
        {
            EnOceanRorg.Rps => DecodeRps(protocol, payload, senderHex, destinationHex, status, rssiDbm, profileId),
            EnOceanRorg.OneBs => Decode1Bs(protocol, payload, senderHex, destinationHex, status, rssiDbm, profileId),
            EnOceanRorg.FourBs => Decode4Bs(protocol, payload, senderHex, destinationHex, status, rssiDbm, profileId),
            EnOceanRorg.Vld => DecodeVld(protocol, payload, senderHex, destinationHex, status, rssiDbm, profileId),
            EnOceanRorg.Ute => DecodeUte(protocol, payload, senderHex, destinationHex, status, rssiDbm),
            _ => BuildGenericRadio(protocol, rorg, payload, senderHex, destinationHex, status, rssiDbm, profileId)
        };
    }

    private EepDecodedTelegram DecodeRps(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        string resolved = string.IsNullOrWhiteSpace(profileId) ? "F6-02-01" : profileId;
        var fields = new List<EepFieldValue>();
        byte b = payload.Length > 0 ? payload[0] : (byte)0;

        if (resolved == "F6-10-00")
        {
            string pos = (b & 0xF0) switch
            {
                0xF0 => "Closed",
                0xD0 => "Tilted",
                0xC0 or 0xE0 => "Open",
                _ => $"0x{b:X2}"
            };
            fields.Add(new("Window Handle", pos, string.Empty, null, pos == "Closed" ? TELEGRAM_DATA_TYPES.ContactClosed : TELEGRAM_DATA_TYPES.ContactOpen));
            return CreateRadioResult(protocol, EnOceanRorg.Rps, resolved, "Mechanical Window Handle", senderHex, destHex, status, rssiDbm, false, null, $"Handle: {pos}", fields);
        }

        if (resolved == "F6-04-01")
        {
            bool inserted = b == 0x70;
            fields.Add(new("Key Card", inserted ? "Inserted" : "Removed", string.Empty, inserted ? 1 : 0,
                inserted ? TELEGRAM_DATA_TYPES.KeyCardInserted : TELEGRAM_DATA_TYPES.KeyCardRemoved));
            return CreateRadioResult(protocol, EnOceanRorg.Rps, resolved, "Key Card Switch", senderHex, destHex, status, rssiDbm, false, null, $"Key Card: {(inserted ? "Inserted" : "Removed")}", fields);
        }

        // Default RPS Rocker Switch (F6-02-01 / F6-02-02 / F6-03-01)
        bool energyBowPressed = (b & 0x10) != 0;
        int rocker1 = (b >> 5) & 0x07;
        string buttonName = rocker1 switch
        {
            0 => "AI",
            1 => "AO",
            2 => "BI",
            3 => "BO",
            _ => $"Btn{rocker1}"
        };
        string action = energyBowPressed ? $"Pressed ({buttonName})" : "Released";
        fields.Add(new("Rocker Action", action, string.Empty, energyBowPressed ? 1 : 0,
            energyBowPressed ? TELEGRAM_DATA_TYPES.ButtonPress : TELEGRAM_DATA_TYPES.ButtonRelease));
        fields.Add(new("Energy Bow", energyBowPressed ? "Pressed" : "Released", string.Empty));
        fields.Add(new("Raw Byte", $"0x{b:X2}", string.Empty));

        return CreateRadioResult(protocol, EnOceanRorg.Rps, resolved, "Rocker Switch", senderHex, destHex, status, rssiDbm, false, null, $"Switch {action}", fields);
    }

    private EepDecodedTelegram Decode1Bs(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        string resolved = string.IsNullOrWhiteSpace(profileId) ? "D5-00-01" : profileId;
        byte b = payload.Length > 0 ? payload[0] : (byte)0;
        bool isTeachIn = (b & 0x08) == 0;
        bool closed = (b & 0x01) != 0;

        var fields = new List<EepFieldValue>
        {
            new("Contact", closed ? "Closed" : "Open", string.Empty, closed ? 1 : 0,
                closed ? TELEGRAM_DATA_TYPES.ContactClosed : TELEGRAM_DATA_TYPES.ContactOpen),
            new("Learn Button", isTeachIn ? "Teach-In" : "Data", string.Empty)
        };

        string summary = isTeachIn ? "1BS Teach-In" : $"Contact: {(closed ? "Closed" : "Open")}";
        return CreateRadioResult(protocol, EnOceanRorg.OneBs, resolved, "Single Input Contact", senderHex, destHex, status, rssiDbm, isTeachIn, null, summary, fields);
    }

    private EepDecodedTelegram Decode4Bs(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        if (payload.Length < 4)
            return BuildGenericRadio(protocol, EnOceanRorg.FourBs, payload, senderHex, destHex, status, rssiDbm, profileId);

        byte db3 = payload[0], db2 = payload[1], db1 = payload[2], db0 = payload[3];
        bool isTeachIn = (db0 & 0x08) == 0;

        if (isTeachIn)
        {
            bool hasEepInfo = (db0 & 0x80) != 0;
            byte func = (byte)((db3 >> 2) & 0x3F);
            byte type = (byte)(((db3 & 0x03) << 5) | ((db2 >> 3) & 0x1F));
            ushort mfr = (ushort)(((db2 & 0x07) << 8) | db1);
            string learned = hasEepInfo ? $"A5-{func:X2}-{type:X2}" : "A5-00-00";

            if (hasEepInfo && !string.IsNullOrWhiteSpace(senderHex))
                BindSenderProfile(senderHex, learned);

            var tf = new List<EepFieldValue>
            {
                new("Teach-In Type", hasEepInfo ? "With EEP & Manufacturer" : "Without EEP", string.Empty, null, TELEGRAM_DATA_TYPES.DeviceTeachIn),
                new("EEP Profile", learned, string.Empty),
                new("Manufacturer ID", $"0x{mfr:X3}", string.Empty, mfr)
            };

            return CreateRadioResult(protocol, EnOceanRorg.FourBs, learned, "4BS Teach-In", senderHex, destHex, status, rssiDbm, true, learned,
                $"4BS Teach-In → {learned} (Mfr 0x{mfr:X3})", tf);
        }

        string resolved = string.IsNullOrWhiteSpace(profileId) ? "A5-04-01" : profileId.ToUpperInvariant();
        var fields = new List<EepFieldValue>();

        // A5-02-xx Temperature Sensors
        if (resolved.StartsWith("A5-02-", StringComparison.Ordinal))
        {
            double tempC = DecodeA502Temperature(resolved, db2, db1);
            fields.Add(new("Temperature", tempC.ToString("F2", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Temperature Sensor", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F2} °C", tempC), fields);
        }

        // A5-04-01 / A5-04-02 / A5-04-03 Temperature & Humidity
        if (resolved is "A5-04-01" or "A5-04-02" or "A5-04-03")
        {
            double humidity;
            double tempC;
            if (resolved == "A5-04-03")
            {
                humidity = db3 * 100.0 / 255.0;
                int rawT = ((db2 & 0x03) << 8) | db1;
                tempC = -20.0 + rawT * 80.0 / 1023.0;
            }
            else
            {
                humidity = db2 * 100.0 / 250.0;
                double minT = resolved == "A5-04-02" ? -20.0 : 0.0;
                double span = resolved == "A5-04-02" ? 80.0 : 40.0;
                tempC = minT + db1 * span / 250.0;
            }

            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            fields.Add(new("Humidity", humidity.ToString("F1", CultureInfo.InvariantCulture), "% r.h.", humidity, TELEGRAM_DATA_TYPES.Humidity));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Temp & Humidity Sensor", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F1} °C, Humidity: {1:F1} %", tempC, humidity), fields);
        }

        // A5-06-01 / A5-06-02 Light Sensors
        if (resolved is "A5-06-01" or "A5-06-02")
        {
            double supplyV = db3 * 5.1 / 255.0;
            double lux = resolved == "A5-06-01"
                ? ((db0 & 0x01) != 0 ? 300.0 + db2 * (30000.0 - 300.0) / 255.0 : 600.0 + db1 * (60000.0 - 600.0) / 255.0)
                : db1 * 1020.0 / 255.0;

            fields.Add(new("Illumination", lux.ToString("F0", CultureInfo.InvariantCulture), "lx", lux, TELEGRAM_DATA_TYPES.IlluminationLux));
            fields.Add(new("Supply Voltage", supplyV.ToString("F2", CultureInfo.InvariantCulture), "V", supplyV, TELEGRAM_DATA_TYPES.Voltage));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Light Sensor", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Light: {0:F0} lx, Supply: {1:F2} V", lux, supplyV), fields);
        }

        // A5-07-01 / A5-07-03 Occupancy
        if (resolved is "A5-07-01" or "A5-07-03")
        {
            double supplyV = db3 * 5.0 / 250.0;
            bool occupied = resolved == "A5-07-01" ? db1 >= 128 : (db0 & 0x80) != 0;
            double lux = resolved == "A5-07-03" ? (((db2 << 2) | (db1 >> 6)) * 1000.0 / 1000.0) : 0;

            fields.Add(new("Occupancy", occupied ? "Occupied" : "Unoccupied", string.Empty, occupied ? 1 : 0, TELEGRAM_DATA_TYPES.Occupancy));
            if (resolved == "A5-07-03")
                fields.Add(new("Illumination", lux.ToString("F0", CultureInfo.InvariantCulture), "lx", lux, TELEGRAM_DATA_TYPES.IlluminationLux));
            fields.Add(new("Supply Voltage", supplyV.ToString("F2", CultureInfo.InvariantCulture), "V", supplyV, TELEGRAM_DATA_TYPES.Voltage));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Occupancy Sensor", senderHex, destHex, status, rssiDbm, false, null,
                $"Occupancy: {(occupied ? "Yes" : "No")}" + (resolved == "A5-07-03" ? $", Light: {lux:F0} lx" : string.Empty), fields);
        }

        // A5-08-01 Light, Temp & Occupancy
        if (resolved == "A5-08-01")
        {
            double supplyV = db3 * 5.1 / 255.0;
            double lux = db2 * 510.0 / 255.0;
            double tempC = db1 * 51.0 / 255.0;
            bool occupied = (db0 & 0x02) == 0;

            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            fields.Add(new("Illumination", lux.ToString("F0", CultureInfo.InvariantCulture), "lx", lux, TELEGRAM_DATA_TYPES.IlluminationLux));
            fields.Add(new("Occupancy", occupied ? "Occupied" : "Unoccupied", string.Empty, occupied ? 1 : 0, TELEGRAM_DATA_TYPES.Occupancy));
            fields.Add(new("Supply Voltage", supplyV.ToString("F2", CultureInfo.InvariantCulture), "V", supplyV, TELEGRAM_DATA_TYPES.Voltage));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Light/Temp/Occupancy", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F1} °C, Light: {1:F0} lx, Occ: {2}", tempC, lux, occupied ? "Yes" : "No"), fields);
        }

        // A5-09-04 CO2, Humidity & Temperature
        if (resolved == "A5-09-04")
        {
            double humidity = db3 * 0.5;
            double co2 = db2 * 10.0;
            double tempC = db1 * 0.2;

            fields.Add(new("CO2", co2.ToString("F0", CultureInfo.InvariantCulture), "ppm", co2, TELEGRAM_DATA_TYPES.CO2));
            fields.Add(new("Humidity", humidity.ToString("F1", CultureInfo.InvariantCulture), "% r.h.", humidity, TELEGRAM_DATA_TYPES.Humidity));
            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "CO2/Humidity/Temp", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "CO2: {0:F0} ppm, Temp: {1:F1} °C, Hum: {2:F1} %", co2, tempC, humidity), fields);
        }

        // A5-10-03 Room Operating Panel
        if (resolved == "A5-10-03")
        {
            double setpoint = db2 * 100.0 / 255.0;
            double tempC = 40.0 - db1 * 40.0 / 255.0;
            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            fields.Add(new("Setpoint", setpoint.ToString("F0", CultureInfo.InvariantCulture), "%", setpoint, TELEGRAM_DATA_TYPES.HvacSetpoint));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Room Operating Panel", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F1} °C, Setpoint: {1:F0} %", tempC, setpoint), fields);
        }

        // A5-12-01 Automated Meter Reading
        if (resolved == "A5-12-01")
        {
            int rawVal = (db3 << 16) | (db2 << 8) | db1;
            int divCode = db0 & 0x03;
            double divisor = Math.Pow(10, divCode);
            bool isPower = (db0 & 0x04) != 0;
            double reading = rawVal / divisor;
            string unit = isPower ? "W" : "kWh";
            fields.Add(new(isPower ? "Power" : "Energy", reading.ToString("F2", CultureInfo.InvariantCulture), unit, reading,
                isPower ? TELEGRAM_DATA_TYPES.PowerMeter : TELEGRAM_DATA_TYPES.EnergyConsumption));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Electricity Meter", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Meter: {0:F2} {1}", reading, unit), fields);
        }

        // A5-20-01 HVAC Actuator
        if (resolved == "A5-20-01")
        {
            double valvePct = db3;
            double tempC = db1 * 40.0 / 255.0;
            fields.Add(new("Valve Position", valvePct.ToString("F0", CultureInfo.InvariantCulture), "%", valvePct, TELEGRAM_DATA_TYPES.ValvePosition));
            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "HVAC Valve Actuator", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Valve: {0:F0} %, Temp: {1:F1} °C", valvePct, tempC), fields);
        }

        // A5-38-08 Central Command
        if (resolved == "A5-38-08")
        {
            byte cmdId = db3;
            bool on = (db0 & 0x01) != 0;
            fields.Add(new("Command ID", $"0x{cmdId:X2}", string.Empty, cmdId));
            fields.Add(new("Switch State", on ? "ON" : "OFF", string.Empty, on ? 1 : 0, TELEGRAM_DATA_TYPES.SwitchLevel));
            return CreateRadioResult(protocol, EnOceanRorg.FourBs, resolved, "Central Command", senderHex, destHex, status, rssiDbm, false, null,
                $"Central Cmd 0x{cmdId:X2}: {(on ? "ON" : "OFF")}", fields);
        }

        return BuildGenericRadio(protocol, EnOceanRorg.FourBs, payload, senderHex, destHex, status, rssiDbm, resolved);
    }

    private static double DecodeA502Temperature(string profileId, byte db2, byte db1) => profileId switch
    {
        "A5-02-01" => 0.0 - db1 * 40.0 / 255.0,
        "A5-02-02" => 10.0 - db1 * 40.0 / 255.0,
        "A5-02-03" => 20.0 - db1 * 40.0 / 255.0,
        "A5-02-04" => 30.0 - db1 * 40.0 / 255.0,
        "A5-02-05" => 40.0 - db1 * 40.0 / 255.0,
        "A5-02-06" => 50.0 - db1 * 40.0 / 255.0,
        "A5-02-20" => 41.2 - (((db2 & 0x03) << 8) | db1) * 51.2 / 1023.0,
        "A5-02-30" => 62.3 - (((db2 & 0x03) << 8) | db1) * 102.3 / 1023.0,
        _ => 40.0 - db1 * 40.0 / 255.0
    };

    private EepDecodedTelegram DecodeVld(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        string resolved = string.IsNullOrWhiteSpace(profileId)
            ? (payload.Length >= 8 ? "D2-14-41" : "D2-01-01")
            : profileId.ToUpperInvariant();

        var fields = new List<EepFieldValue>();

        if (resolved is "D2-14-41" or "D2-14-40" && payload.Length >= 8)
        {
            double tempC = payload[0] * 40.0 / 255.0;
            double hum = payload[1] * 100.0 / 255.0;
            double lux = payload[2] * 1024.0 / 255.0;
            bool magnetOpen = payload[3] == 1;
            double ax = (payload[4] - 127) * 2.0 / 127.0;
            double ay = (payload[5] - 127) * 2.0 / 127.0;
            double az = (payload[6] - 127) * 2.0 / 127.0;

            fields.Add(new("Temperature", tempC.ToString("F1", CultureInfo.InvariantCulture), "°C", tempC, TELEGRAM_DATA_TYPES.Temperature));
            fields.Add(new("Humidity", hum.ToString("F1", CultureInfo.InvariantCulture), "% r.h.", hum, TELEGRAM_DATA_TYPES.Humidity));
            fields.Add(new("Illumination", lux.ToString("F0", CultureInfo.InvariantCulture), "lx", lux, TELEGRAM_DATA_TYPES.IlluminationLux));
            fields.Add(new("Magnet", magnetOpen ? "Open" : "Closed", string.Empty, magnetOpen ? 1 : 0,
                magnetOpen ? TELEGRAM_DATA_TYPES.ContactOpen : TELEGRAM_DATA_TYPES.ContactClosed));
            fields.Add(new("Acceleration", string.Format(CultureInfo.InvariantCulture, "X={0:F2} Y={1:F2} Z={2:F2}", ax, ay, az), "g"));

            return CreateRadioResult(protocol, EnOceanRorg.Vld, resolved, "Multi-Sensor", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Temp: {0:F1} °C, Hum: {1:F1} %, Light: {2:F0} lx, Magnet: {3}",
                    tempC, hum, lux, magnetOpen ? "Open" : "Closed"), fields);
        }

        if (resolved.StartsWith("D2-01-", StringComparison.Ordinal) && payload.Length >= 3)
        {
            int cmd = payload[0] & 0x0F;
            int channel = payload[1] & 0x1F;
            int outputValue = payload[2] & 0x7F;
            string cmdName = cmd switch
            {
                1 => "Actuator Set Output",
                3 => "Actuator Status Query",
                4 => "Actuator Status Response",
                6 => "Actuator Measurement Query",
                7 => "Actuator Measurement Response",
                _ => $"CMD 0x{cmd:X2}"
            };

            fields.Add(new("Command", cmdName, string.Empty, cmd));
            fields.Add(new("Channel", channel.ToString(CultureInfo.InvariantCulture), string.Empty, channel));
            fields.Add(new("Output Level", outputValue.ToString(CultureInfo.InvariantCulture), "%", outputValue, TELEGRAM_DATA_TYPES.SwitchLevel));

            return CreateRadioResult(protocol, EnOceanRorg.Vld, resolved, "Electronic Switch/Dimmer", senderHex, destHex, status, rssiDbm, false, null,
                $"{cmdName} · Ch {channel} · {outputValue}%", fields);
        }

        if (resolved == "D2-05-00" && payload.Length >= 4)
        {
            byte pos = payload[1];
            byte angle = payload[2];
            fields.Add(new("Blind Position", pos.ToString(CultureInfo.InvariantCulture), "%", pos, TELEGRAM_DATA_TYPES.MotorControl));
            fields.Add(new("Slat Angle", angle.ToString(CultureInfo.InvariantCulture), "%", angle));
            return CreateRadioResult(protocol, EnOceanRorg.Vld, resolved, "Blinds Control", senderHex, destHex, status, rssiDbm, false, null,
                $"Blinds Pos={pos}%, Angle={angle}%", fields);
        }

        if (resolved.StartsWith("D2-32-", StringComparison.Ordinal) && payload.Length >= 3)
        {
            double currentA = (((payload[1] << 8) | payload[2]) & 0x0FFF) * 0.1;
            fields.Add(new("Current", currentA.ToString("F1", CultureInfo.InvariantCulture), "A", currentA, TELEGRAM_DATA_TYPES.Current));
            return CreateRadioResult(protocol, EnOceanRorg.Vld, resolved, "AC Current Clamp", senderHex, destHex, status, rssiDbm, false, null,
                string.Format(CultureInfo.InvariantCulture, "Current: {0:F1} A", currentA), fields);
        }

        return BuildGenericRadio(protocol, EnOceanRorg.Vld, payload, senderHex, destHex, status, rssiDbm, resolved);
    }

    private EepDecodedTelegram DecodeUte(
        string protocol, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm)
    {
        if (payload.Length < 7)
            return BuildGenericRadio(protocol, EnOceanRorg.Ute, payload, senderHex, destHex, status, rssiDbm, "D4-00-00");

        byte db6 = payload[0];
        bool bidirectional = (db6 & 0x80) != 0;
        bool responseExpected = (db6 & 0x40) == 0;
        int requestType = (db6 >> 4) & 0x03;
        byte channels = payload[1];
        ushort mfr = (ushort)(((payload[3] & 0x07) << 8) | payload[2]);
        byte type = payload[4];
        byte func = payload[5];
        byte rorgByte = payload[6];

        string learned = $"{rorgByte:X2}-{func:X2}-{type:X2}";
        if (!string.IsNullOrWhiteSpace(senderHex))
            BindSenderProfile(senderHex, learned);

        var fields = new List<EepFieldValue>
        {
            new("EEP Profile", learned, string.Empty, null, TELEGRAM_DATA_TYPES.DeviceTeachIn),
            new("Communication", bidirectional ? "Bidirectional" : "Unidirectional", string.Empty),
            new("Response Expected", responseExpected ? "Yes" : "No", string.Empty),
            new("Channels", channels.ToString(CultureInfo.InvariantCulture), string.Empty, channels),
            new("Manufacturer ID", $"0x{mfr:X3}", string.Empty, mfr),
            new("Request Code", requestType.ToString(CultureInfo.InvariantCulture), string.Empty, requestType)
        };

        return CreateRadioResult(protocol, EnOceanRorg.Ute, learned, "Universal Teach-In (UTE)", senderHex, destHex, status, rssiDbm, true, learned,
            $"UTE Teach-In → {learned} ({(bidirectional ? "Bidir" : "Unidir")}, Mfr 0x{mfr:X3})", fields);
    }

    private static EepDecodedTelegram BuildGenericRadio(
        string protocol, EnOceanRorg rorg, byte[] payload, string senderHex, string destHex, byte status, int? rssiDbm, string? profileId)
    {
        var fields = new List<EepFieldValue>
        {
            new("RORG", $"{rorg} (0x{(byte)rorg:X2})", string.Empty),
            new("Payload", Convert.ToHexString(payload), "hex"),
            new("Status", $"0x{status:X2}", string.Empty)
        };

        return CreateRadioResult(protocol, rorg, profileId ?? $"{(byte)rorg:X2}-00-00", rorg.ToString(),
            senderHex, destHex, status, rssiDbm, false, null,
            $"{protocol} {rorg} · {Convert.ToHexString(payload)}", fields);
    }

    private static EepDecodedTelegram CreateRadioResult(
        string protocol,
        EnOceanRorg rorg,
        string profileId,
        string profileTitle,
        string senderHex,
        string destHex,
        byte status,
        int? rssiDbm,
        bool isTeachIn,
        string? learnedProfileId,
        string summary,
        List<EepFieldValue> fields)
    {
        if (rssiDbm.HasValue)
            fields.Add(new("RSSI", rssiDbm.Value.ToString(CultureInfo.InvariantCulture), "dBm", rssiDbm.Value));

        return new EepDecodedTelegram
        {
            Protocol = protocol,
            RorgHex = $"0x{(byte)rorg:X2}",
            RorgName = rorg.ToString(),
            ProfileId = profileId,
            ProfileTitle = profileTitle,
            SenderHex = senderHex,
            DestinationHex = destHex,
            RssiDbm = rssiDbm,
            StatusByte = status,
            IsTeachIn = isTeachIn,
            LearnedProfileId = learnedProfileId,
            Summary = summary,
            Fields = fields
        };
    }

    /// <summary>
    /// Encodes a UTE Teach-In Response (RORG 0xD4) for bidirectional actuator pairing.
    /// </summary>
    public static byte[] BuildUteResponsePayload(byte[] teachInRequestPayload, bool accepted = true)
    {
        if (teachInRequestPayload is null || teachInRequestPayload.Length < 7)
            throw new ArgumentException("UTE request payload must be 7 bytes.", nameof(teachInRequestPayload));

        var resp = new byte[7];
        Buffer.BlockCopy(teachInRequestPayload, 0, resp, 0, 7);
        // Bit 7: Bidirectional (1), Bit 6: Response (0), Bits 5..4: 01 = Accepted / 00 = Not accepted, Bits 3..0: CMD = 0x1 (Response)
        resp[0] = (byte)(0x81 | (accepted ? 0x10 : 0x00));
        return resp;
    }

    /// <summary>
    /// Encodes a D2-01 Actuator Set Output (CMD 0x01) payload for turning EnOcean smart plugs/dimmers ON or OFF.
    /// </summary>
    public static byte[] BuildD201SetOutputPayload(byte channel, byte outputPercent, byte dimValue = 0)
    {
        return new byte[]
        {
            0x01, // CMD 0x01: Actuator Set Output
            (byte)(((dimValue & 0x07) << 5) | (channel & 0x1F)),
            (byte)Math.Clamp((int)outputPercent, 0, 100)
        };
    }

    private static string NormalizeHex(string hex) =>
        hex.Replace(" ", string.Empty).Replace("-", string.Empty).Replace(":", string.Empty).Trim().ToUpperInvariant();
}

