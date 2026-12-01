// =============================================================================
// File: SampleTelemetryGenerator.cs
// Layer: WPF Services (In-Memory BLE Demo Data Generator)
// Purpose:
//   Generates 24 hours of synthetic EnOcean BLE STM 550B telemetry (3 virtual
//   sensors, 360 steps each) across all 5 chart channels (Temperature, Humidity,
//   Illumination, Voltage, RSSI) so the BLE dashboard can be previewed without
//   real Bluetooth hardware or SQLite writes.
// =============================================================================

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
    /// <summary>
    /// Compact value-type specification for one virtual BLE STM 550B sensor.
    /// </summary>
    /// <remarks>
    /// <c>private readonly record struct</c> creates an immutable stack-allocated value type visible only inside this class.
    /// </remarks>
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

    /// <summary>
    /// Three virtual BLE STM 550B sensors demonstrating all three security/authentication states
    /// (<c>Authenticated</c>, <c>MissingKey</c>, and <c>Unencrypted</c>).
    /// </summary>
    private static readonly SampleSensorSpec[] SensorSpecs =
    [
        new("E2:15:00:A4:11:01", 22.4f, 2.8f, 46.0f, 7.5f, -58, 3040, SensorAuthStatus.Authenticated, 0.0),
        new("E2:15:00:B7:22:02", 19.8f, 3.6f, 54.0f, 9.0f, -74, 2930, SensorAuthStatus.MissingKey, 1.3),
        new("E2:15:00:C9:33:03", 25.1f, 2.1f, 39.5f, 6.0f, -88, 2815, SensorAuthStatus.Unencrypted, 2.4)
    ];

    /// <summary>
    /// Builds a complete <see cref="DecodedSensorBatch"/> spanning the 24 hours ending at <paramref name="now"/>.
    /// </summary>
    /// <param name="now">Reference timestamp at the end of the simulated 24-hour window.</param>
    /// <returns>
    /// A <see cref="DecodedSensorBatch"/> populated with chart points, running min/max/avg statistics,
    /// sensor summary cards, and chronologically sorted telegram log entries.
    /// </returns>
    public static DecodedSensorBatch GenerateSampleBatch(DateTime now)
    {
        const int stepsPerSensor = 360; // Every 4 minutes over 24 hours
        // Pre-allocate lists for chart items, log entries, and sensor summary cards.
        var telegrams = new List<LoggedTelegramEntry>(stepsPerSensor * SensorSpecs.Length * 4);
        var temperatures = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var humidities = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var illuminations = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var voltages = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var rssis = new List<ChartItem>(stepsPerSensor * SensorSpecs.Length);
        var sensors = new List<SensorSummaryInfo>(SensorSpecs.Length);

        // Running summary statistics (min, max, sum, count, latest) for each of the 5 channels.
        SensorStatistics tempStats = SensorStatistics.Empty;
        SensorStatistics humStats = SensorStatistics.Empty;
        SensorStatistics luxStats = SensorStatistics.Empty;
        SensorStatistics voltStats = SensorStatistics.Empty;
        SensorStatistics rssiStats = SensorStatistics.Empty;

        DateTime start = now.AddHours(-24);

        // Simulate 360 4-minute intervals for each virtual sensor.
        for (int s = 0; s < SensorSpecs.Length; s++)
        {
            SampleSensorSpec spec = SensorSpecs[s];
            // Track the most recent values for this sensor's summary card.
            float latestTemp = spec.BaseTemp;
            float latestHum = spec.BaseHumidity;
            int latestRssi = spec.BaseRssi;
            ushort latestLux = 320;
            double latestVoltage = spec.BaseVoltageMv;
            string latestMagnet = "Closed";
            DateTime latestSeen = now;

            for (int step = 0; step < stepsPerSensor; step++)
            {
                // Compute step timestamp, Unix epoch seconds, and smooth daily sine-wave angle.
                DateTime ts = start.AddMinutes(step * 4);
                double unix = (ts.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
                double angle = (step / (double)stepsPerSensor) * Math.PI * 2.0 + spec.PhaseOffset;

                // Synthesize realistic temperature, humidity, RSSI, light, and voltage curves.
                float ripple = (float)Math.Sin(step * 0.45 + s) * 0.18f;
                float temp = MathF.Round(spec.BaseTemp + MathF.Sin((float)angle) * spec.TempSwing + ripple, 2);
                float hum = MathF.Round(Math.Clamp(spec.BaseHumidity - MathF.Sin((float)angle) * spec.HumiditySwing + ripple * 1.5f, 18f, 92f), 1);
                int rssi = spec.BaseRssi + ((step + s) % 5) - 2;
                ushort lux = (ushort)Math.Clamp((int)(340 + Math.Max(-0.3, Math.Sin(angle)) * 680 + s * 45), 25, 1400);
                double mv = spec.BaseVoltageMv + Math.Round(Math.Sin(angle) * 28.0 + ((step % 4) - 1.5) * 4.0, 0);

                // Append one ChartItem per channel for the GPU line charts.
                temperatures.Add(new ChartItem(unix, temp, spec.Address, " °C"));
                humidities.Add(new ChartItem(unix, hum, spec.Address, " % r.h."));
                illuminations.Add(new ChartItem(unix, lux, spec.Address, " lx"));
                voltages.Add(new ChartItem(unix, (float)mv, spec.Address, " mV"));
                rssis.Add(new ChartItem(unix, rssi, spec.Address, " dBm"));

                // Fold each point into the immutable SensorStatistics accumulators.
                tempStats = tempStats.Add(temp, ts);
                humStats = humStats.Add(hum, ts);
                luxStats = luxStats.Add(lux, ts);
                voltStats = voltStats.Add((float)mv, ts);
                rssiStats = rssiStats.Add(rssi, ts);

                // Remember the newest readings for the sensor's live snapshot card.
                latestTemp = temp;
                latestHum = hum;
                latestRssi = rssi;
                latestLux = lux;
                latestVoltage = mv;
                latestSeen = ts;

                // Emit Temperature and Humidity log entries on every step.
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

                // Emit Illumination entries every 3rd step (every 12 minutes).
                if (step % 3 == 0)
                {
                    telegrams.Add(new LoggedTelegramEntry(
                        ts,
                        spec.Address,
                        rssi,
                        "ILLUMINATION_SENSOR",
                        string.Create(CultureInfo.InvariantCulture, $"{lux} lx")));
                }

                // Emit Voltage and Magnet contact entries every 6th step (every 24 minutes).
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

            // Build the final summary card for this simulated STM 550B sensor.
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

        // Sort interleaved sensor log entries chronologically.
        telegrams.Sort((a, b) => a.ReceivedAt.CompareTo(b.ReceivedAt));

        // Bundle all channels, statistics, and log entries into a single batch object.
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
