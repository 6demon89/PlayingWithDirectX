using System.Globalization;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using DataGathering.WPF.ViewModels;

namespace DataGathering.WPF.Services;

/// <summary>
/// Generates realistic in-memory EnOcean ERP1/ESP3 telemetry across multiple senders
/// (Temp/Humidity, Light/Voltage, CO2, Door Contact, Rocker Switch) for previewing
/// sub-navigation, 1-to-1 sender aliasing, noise filtering, animations, and charts without USB hardware.
/// </summary>
public static class EnOceanSampleDataGenerator
{
    public sealed record SampleSenderSeed(
        string SenderId,
        string SuggestedAlias,
        string ProfileId,
        string ProfileTitle,
        string RorgDisplay,
        string DongleSerial);

    public static IReadOnlyList<SampleSenderSeed> Seeds { get; } = new SampleSenderSeed[]
    {
        new("0512AA01", "Living Room Temp/Hum", "A5-04-01", "Temp & Humidity Sensor", "FourBs (0xA5)", "FTDEMO01"),
        new("0512BB02", "Server Rack Sensor", "A5-04-02", "Temp & Humidity Sensor", "FourBs (0xA5)", "FTDEMO01"),
        new("0512CC03", "South Window Light", "A5-06-02", "Light Sensor", "FourBs (0xA5)", "FTDEMO02"),
        new("0512DD04", "Lab Air Quality CO2", "A5-09-04", "CO2/Humidity/Temp", "FourBs (0xA5)", "FTDEMO02"),
        new("0512EE05", "Entrance Door Contact", "D5-00-01", "Single Input Contact", "OneBs (0xD5)", "FTDEMO01"),
        new("0512FF06", "Hallway Rocker Switch", "F6-02-01", "Rocker Switch", "Rps (0xF6)", "FTDEMO02")
    };

    public static (IReadOnlyList<EnOceanTelemetrySample> Samples, IReadOnlyList<EnOceanTelegramRow> Rows) GenerateBatch(DateTime nowLocal)
    {
        const int steps = 180; // 24h at 8-minute intervals
        DateTime startLocal = nowLocal.AddHours(-24);

        var samples = new List<EnOceanTelemetrySample>(steps * Seeds.Count);
        var rows = new List<EnOceanTelegramRow>(steps * Seeds.Count);

        for (int s = 0; s < Seeds.Count; s++)
        {
            SampleSenderSeed seed = Seeds[s];
            for (int step = 0; step < steps; step++)
            {
                DateTime tsLocal = startLocal.AddMinutes(step * 8);
                DateTime tsUtc = tsLocal.ToUniversalTime();
                double unix = (tsUtc - DateTime.UnixEpoch).TotalSeconds;
                double angle = (step / (double)steps) * Math.PI * 2.0 + s * 0.9;

                int rssi = -54 - (s * 5) + ((step + s) % 5) - 2;
                var fields = new List<EepFieldDto>();
                var metrics = new List<EnOceanMetricPoint>();
                string summary;
                string dataHex;

                switch (seed.ProfileId)
                {
                    case "A5-04-01":
                    case "A5-04-02":
                    {
                        double baseT = seed.ProfileId == "A5-04-02" ? 26.2 : 21.8;
                        double temp = Math.Round(baseT + Math.Sin(angle) * 2.4 + Math.Cos(step * 0.35) * 0.2, 1);
                        double hum = Math.Round(Math.Clamp(47.0 - Math.Sin(angle) * 8.0 + s * 3.0, 22.0, 88.0), 1);

                        fields.Add(new EepFieldDto { Name = "Temperature", Value = temp.ToString("F1", CultureInfo.InvariantCulture), Unit = "°C", NumericValue = temp });
                        fields.Add(new EepFieldDto { Name = "Humidity", Value = hum.ToString("F1", CultureInfo.InvariantCulture), Unit = "% r.h.", NumericValue = hum });
                        metrics.Add(new EnOceanMetricPoint("temperature", "Temperature", "°C", temp, false));
                        metrics.Add(new EnOceanMetricPoint("humidity", "Humidity", "% r.h.", hum, false));
                        summary = string.Create(CultureInfo.InvariantCulture, $"Temp: {temp:F1} °C, Humidity: {hum:F1} %");
                        dataHex = "A500807C0A";
                        break;
                    }
                    case "A5-06-02":
                    {
                        double lux = Math.Round(Math.Clamp(380.0 + Math.Sin(angle) * 320.0, 15.0, 1020.0), 0);
                        double v = Math.Round(3.15 + Math.Sin(angle * 0.5) * 0.18, 2);
                        fields.Add(new EepFieldDto { Name = "Illumination", Value = lux.ToString("F0", CultureInfo.InvariantCulture), Unit = "lx", NumericValue = lux });
                        fields.Add(new EepFieldDto { Name = "Supply Voltage", Value = v.ToString("F2", CultureInfo.InvariantCulture), Unit = "V", NumericValue = v });
                        metrics.Add(new EnOceanMetricPoint("illumination", "Illumination", "lx", lux, false));
                        metrics.Add(new EnOceanMetricPoint("supply voltage", "Supply Voltage", "V", v, false));
                        summary = string.Create(CultureInfo.InvariantCulture, $"Light: {lux:F0} lx, Supply: {v:F2} V");
                        dataHex = "A59B006408";
                        break;
                    }
                    case "A5-09-04":
                    {
                        double co2 = Math.Round(520.0 + Math.Max(-0.4, Math.Sin(angle)) * 460.0, 0);
                        double temp = Math.Round(22.6 + Math.Cos(angle) * 1.3, 1);
                        double hum = Math.Round(44.5 - Math.Sin(angle) * 4.5, 1);
                        fields.Add(new EepFieldDto { Name = "CO2", Value = co2.ToString("F0", CultureInfo.InvariantCulture), Unit = "ppm", NumericValue = co2 });
                        fields.Add(new EepFieldDto { Name = "Temperature", Value = temp.ToString("F1", CultureInfo.InvariantCulture), Unit = "°C", NumericValue = temp });
                        fields.Add(new EepFieldDto { Name = "Humidity", Value = hum.ToString("F1", CultureInfo.InvariantCulture), Unit = "% r.h.", NumericValue = hum });
                        metrics.Add(new EnOceanMetricPoint("co2", "CO2", "ppm", co2, false));
                        metrics.Add(new EnOceanMetricPoint("temperature", "Temperature", "°C", temp, false));
                        metrics.Add(new EnOceanMetricPoint("humidity", "Humidity", "% r.h.", hum, false));
                        summary = string.Create(CultureInfo.InvariantCulture, $"CO2: {co2:F0} ppm, Temp: {temp:F1} °C, Hum: {hum:F1} %");
                        dataHex = "A55934710A";
                        break;
                    }
                    case "D5-00-01":
                    {
                        if (step % 5 != 0 && step != steps - 1)
                            continue;

                        bool closed = ((step / 15) % 2) == 0;
                        double val = closed ? 1 : 0;
                        fields.Add(new EepFieldDto { Name = "Contact", Value = closed ? "Closed" : "Open", Unit = string.Empty, NumericValue = val });
                        metrics.Add(new EnOceanMetricPoint("contact", "Contact", string.Empty, val, true));
                        summary = $"Contact: {(closed ? "Closed" : "Open")}";
                        dataHex = closed ? "D509" : "D508";
                        break;
                    }
                    default:
                    {
                        if (step % 6 != 0 && step != steps - 1)
                            continue;

                        bool pressed = ((step / 6) % 2) == 0;
                        double val = pressed ? 1 : 0;
                        string action = pressed ? "Pressed (AI)" : "Released";
                        fields.Add(new EepFieldDto { Name = "Rocker Action", Value = action, Unit = string.Empty, NumericValue = val });
                        metrics.Add(new EnOceanMetricPoint("rocker action", "Rocker Action", string.Empty, val, true));
                        summary = $"Switch {action}";
                        dataHex = pressed ? "F610" : "F600";
                        break;
                    }
                }

                fields.Add(new EepFieldDto { Name = "RSSI", Value = rssi.ToString(CultureInfo.InvariantCulture), Unit = "dBm", NumericValue = rssi });
                metrics.Add(new EnOceanMetricPoint("rssi", "RSSI", "dBm", rssi, false));

                samples.Add(new EnOceanTelemetrySample
                {
                    TimestampUtc = tsUtc,
                    TimestampLocal = tsLocal,
                    UnixSeconds = unix,
                    SerialNumber = seed.DongleSerial,
                    SenderId = seed.SenderId,
                    Direction = "RX",
                    Protocol = "ERP1",
                    RorgDisplay = seed.RorgDisplay,
                    ProfileId = seed.ProfileId,
                    ProfileTitle = seed.ProfileTitle,
                    RssiDbm = rssi,
                    Summary = summary,
                    RawFrameHex = string.Empty,
                    IsStoredHistory = false,
                    Metrics = metrics
                });

                rows.Add(new EnOceanTelegramRow
                {
                    TimestampLocal = tsLocal,
                    TimeDisplay = tsLocal.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
                    Direction = "RX",
                    SerialNumber = seed.DongleSerial,
                    Protocol = "ERP1",
                    PacketType = 1,
                    PacketTypeName = "RadioErp1",
                    RorgDisplay = seed.RorgDisplay,
                    SenderHex = seed.SenderId,
                    SenderNormalizedId = seed.SenderId,
                    DestinationHex = "FFFFFFFF",
                    ProfileId = seed.ProfileId,
                    ProfileTitle = seed.ProfileTitle,
                    RssiDbm = rssi,
                    RssiDisplay = $"{rssi} dBm",
                    Summary = summary,
                    DataHex = dataHex,
                    OptionalDataHex = $"01FFFFFFFF{(-rssi):X2}00",
                    RawFrameHex = string.Empty,
                    IsTeachIn = false,
                    DecodedFields = fields
                });
            }
        }

        samples.Sort((a, b) => a.TimestampUtc.CompareTo(b.TimestampUtc));
        rows.Sort((a, b) => a.TimestampLocal.CompareTo(b.TimestampLocal));
        return (samples, rows);
    }

    public static EnOceanTelemetrySample CreateLivePingSample(SampleSenderSeed seed, DateTime nowLocal, int sequence)
    {
        DateTime tsUtc = nowLocal.ToUniversalTime();
        double unix = (tsUtc - DateTime.UnixEpoch).TotalSeconds;
        int rssi = -56 - (sequence % 14);
        var metrics = new List<EnOceanMetricPoint>();
        string summary;

        switch (seed.ProfileId)
        {
            case "A5-04-01":
            case "A5-04-02":
                double temp = Math.Round(22.1 + Math.Sin(sequence * 0.7) * 1.4, 1);
                double hum = Math.Round(45.0 + Math.Cos(sequence * 0.5) * 4.0, 1);
                metrics.Add(new EnOceanMetricPoint("temperature", "Temperature", "°C", temp, false));
                metrics.Add(new EnOceanMetricPoint("humidity", "Humidity", "% r.h.", hum, false));
                summary = string.Create(CultureInfo.InvariantCulture, $"Temp: {temp:F1} °C, Humidity: {hum:F1} %");
                break;
            case "A5-06-02":
                double lux = Math.Round(420 + (sequence % 5) * 45.0, 0);
                metrics.Add(new EnOceanMetricPoint("illumination", "Illumination", "lx", lux, false));
                metrics.Add(new EnOceanMetricPoint("supply voltage", "Supply Voltage", "V", 3.18, false));
                summary = string.Create(CultureInfo.InvariantCulture, $"Light: {lux:F0} lx, Supply: 3.18 V");
                break;
            case "A5-09-04":
                double co2 = Math.Round(560 + (sequence % 6) * 35.0, 0);
                metrics.Add(new EnOceanMetricPoint("co2", "CO2", "ppm", co2, false));
                metrics.Add(new EnOceanMetricPoint("temperature", "Temperature", "°C", 22.8, false));
                metrics.Add(new EnOceanMetricPoint("humidity", "Humidity", "% r.h.", 44.2, false));
                summary = string.Create(CultureInfo.InvariantCulture, $"CO2: {co2:F0} ppm, Temp: 22.8 °C, Hum: 44.2 %");
                break;
            case "D5-00-01":
                bool closed = (sequence & 1) == 0;
                metrics.Add(new EnOceanMetricPoint("contact", "Contact", string.Empty, closed ? 1 : 0, true));
                summary = $"Contact: {(closed ? "Closed" : "Open")}";
                break;
            default:
                bool pressed = (sequence & 1) == 0;
                metrics.Add(new EnOceanMetricPoint("rocker action", "Rocker Action", string.Empty, pressed ? 1 : 0, true));
                summary = $"Switch {(pressed ? "Pressed (AI)" : "Released")}";
                break;
        }

        metrics.Add(new EnOceanMetricPoint("rssi", "RSSI", "dBm", rssi, false));

        return new EnOceanTelemetrySample
        {
            TimestampUtc = tsUtc,
            TimestampLocal = nowLocal,
            UnixSeconds = unix,
            SerialNumber = seed.DongleSerial,
            SenderId = seed.SenderId,
            Direction = "RX",
            Protocol = "ERP1",
            RorgDisplay = seed.RorgDisplay,
            ProfileId = seed.ProfileId,
            ProfileTitle = seed.ProfileTitle,
            RssiDbm = rssi,
            Summary = summary,
            RawFrameHex = string.Empty,
            IsStoredHistory = false,
            Metrics = metrics
        };
    }
}

