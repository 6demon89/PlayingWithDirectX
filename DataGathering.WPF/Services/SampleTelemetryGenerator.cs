using System.Globalization;
using DataGathering.Charts.Models;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.Services;

/// <summary>
/// Generates realistic in-memory EnOcean BLE STM 550B sample telemetry over a 24-hour window
/// across all 5 channels (Temperature, Humidity, Illumination, Voltage, RSSI).
/// Never writes to SQLite.
/// </summary>
public static class SampleTelemetryGenerator
{
    private readonly record struct SampleSensorSpec(
        string Address,
        float BaseTemp,
        float TempSwing,
        float BaseHumidity,
        float HumiditySwing,
        int BaseRssi,
        int BaseVoltageMv,
        SensorAuthStatus AuthStatus,
        double PhaseOffset);

    private static readonly SampleSensorSpec[] SensorSpecs =
    [
        new("E2:15:00:A4:11:01", 22.4f, 2.8f, 46.0f, 7.5f, -58, 3040, SensorAuthStatus.Authenticated, 0.0),
        new("E2:15:00:B7:22:02", 19.8f, 3.6f, 54.0f, 9.0f, -74, 2930, SensorAuthStatus.MissingKey, 1.3),
        new("E2:15:00:C9:33:03", 25.1f, 2.1f, 39.5f, 6.0f, -88, 2815, SensorAuthStatus.Unencrypted, 2.4)
    ];

    public static DecodedSensorBatch GenerateSampleBatch(DateTime now)
    {
        const int stepsPerSensor = 360; // Every 4 minutes over 24 hours
        var telegrams = new List<LoggedTelegramEntry>(stepsPerSensor * SensorSpecs.Length * 4);
        var temperatures = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var humidities = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var illuminations = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var voltages = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var rssis = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var sensors = new List<SensorSummaryInfo>(SensorSpecs.Length);

        SensorStatistics tempStats = SensorStatistics.Empty;
        SensorStatistics humStats = SensorStatistics.Empty;
        SensorStatistics luxStats = SensorStatistics.Empty;
        SensorStatistics voltStats = SensorStatistics.Empty;
        SensorStatistics rssiStats = SensorStatistics.Empty;

        DateTime start = now.AddHours(-24);

        for (int s = 0; s < SensorSpecs.Length; s++)
        {
            SampleSensorSpec spec = SensorSpecs[s];
            float latestTemp = spec.BaseTemp;
            float latestHum = spec.BaseHumidity;
            int latestRssi = spec.BaseRssi;
            ushort latestLux = 320;
            double latestVoltage = spec.BaseVoltageMv;
            string latestMagnet = "Closed";
            DateTime latestSeen = now;

            for (int step = 0; step < stepsPerSensor; step++)
            {
                DateTime ts = start.AddMinutes(step * 4);
                double unix = (ts.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
                double angle = (step / (double)stepsPerSensor) * Math.PI * 2.0 + spec.PhaseOffset;

                float ripple = (float)Math.Sin(step * 0.45 + s) * 0.18f;
                float temp = MathF.Round(spec.BaseTemp + MathF.Sin((float)angle) * spec.TempSwing + ripple, 2);
                float hum = MathF.Round(Math.Clamp(spec.BaseHumidity - MathF.Sin((float)angle) * spec.HumiditySwing + ripple * 1.5f, 18f, 92f), 1);
                int rssi = spec.BaseRssi + ((step + s) % 5) - 2;
                ushort lux = (ushort)Math.Clamp((int)(340 + Math.Max(-0.3, Math.Sin(angle)) * 680 + s * 45), 25, 1400);
                double mv = spec.BaseVoltageMv + Math.Round(Math.Sin(angle) * 28.0 + ((step % 4) - 1.5) * 4.0, 0);

                temperatures.Add(new ChartItem(unix, temp, spec.Address, " °C"));
                humidities.Add(new ChartItem(unix, hum, spec.Address, " % r.h."));
                illuminations.Add(new ChartItem(unix, lux, spec.Address, " lx"));
                voltages.Add(new ChartItem(unix, (float)mv, spec.Address, " mV"));
                rssis.Add(new ChartItem(unix, rssi, spec.Address, " dBm"));

                tempStats = tempStats.Add(temp, ts);
                humStats = humStats.Add(hum, ts);
                luxStats = luxStats.Add(lux, ts);
                voltStats = voltStats.Add((float)mv, ts);
                rssiStats = rssiStats.Add(rssi, ts);

                latestTemp = temp;
                latestHum = hum;
                latestRssi = rssi;
                latestLux = lux;
                latestVoltage = mv;
                latestSeen = ts;

                telegrams.Add(new LoggedTelegramEntry(
                    ts,
                    spec.Address,
                    rssi,
                    "TEMPERATURE",
                    string.Create(CultureInfo.InvariantCulture, $"{temp:0.00} °C")));

                telegrams.Add(new LoggedTelegramEntry(
                    ts,
                    spec.Address,
                    rssi,
                    "HUMIDITY",
                    string.Create(CultureInfo.InvariantCulture, $"{hum:0.#} % r.h.")));

                if (step % 3 == 0)
                {
                    telegrams.Add(new LoggedTelegramEntry(
                        ts,
                        spec.Address,
                        rssi,
                        "ILLUMINATION_SENSOR",
                        string.Create(CultureInfo.InvariantCulture, $"{lux} lx")));
                }

                if (step % 6 == 0)
                {
                    latestMagnet = (step / 12 + s) % 2 == 0 ? "Closed" : "Open";
                    telegrams.Add(new LoggedTelegramEntry(
                        ts,
                        spec.Address,
                        rssi,
                        "VOLTAGE",
                        string.Create(CultureInfo.InvariantCulture, $"{mv:0} mV")));

                    telegrams.Add(new LoggedTelegramEntry(
                        ts,
                        spec.Address,
                        rssi,
                        "MAGNET",
                        latestMagnet));
                }
            }

            sensors.Add(new SensorSummaryInfo(
                spec.Address,
                "STM 550B (Sample)",
                latestRssi,
                latestSeen,
                spec.AuthStatus,
                latestTemp,
                latestHum,
                stepsPerSensor,
                latestLux,
                latestVoltage,
                latestMagnet));
        }

        telegrams.Sort((a, b) => a.ReceivedAt.CompareTo(b.ReceivedAt));

        return new DecodedSensorBatch(
            telegrams,
            temperatures,
            humidities,
            sensors,
            tempStats,
            humStats,
            illuminations,
            voltages,
            rssis,
            luxStats,
            voltStats,
            rssiStats);
    }
}
