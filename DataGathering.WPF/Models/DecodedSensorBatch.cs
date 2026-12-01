// ============================================================================
// File: DecodedSensorBatch.cs
// Purpose: Container model holding a complete batch of decoded BLE sensor
//          outputs: log rows, chart series points (temperature, humidity,
//          illumination, voltage, RSSI), per-sensor summaries, and aggregate
//          min/max/average statistics ready for the UI to consume in one step.
// ============================================================================

using DataGathering.Charts.Models;

namespace DataGathering.WPF.Models;

/// <summary>
/// Bundles all decoded telemetry lists and summary statistics produced from a batch of raw BLE packets.
/// C# syntax note: <c>public sealed class</c> means this reference type can be used anywhere
/// but cannot be inherited (<c>sealed</c>) by other classes.
/// </summary>
public sealed class DecodedSensorBatch
{
    /// <summary>
    /// Gets a shared, reusable empty <see cref="DecodedSensorBatch"/> instance with zero items,
    /// avoiding unnecessary allocations when there is no data to return.
    /// C# syntax note: <c>{ get; } = new(...);</c> initializes a read-only static property once.
    /// </summary>
    public static DecodedSensorBatch Empty { get; } = new(
        Array.Empty<LoggedTelegramEntry>(),
        Array.Empty<ChartItem>(),
        Array.Empty<ChartItem>(),
        Array.Empty<SensorSummaryInfo>(),
        SensorStatistics.Empty,
        SensorStatistics.Empty);

    /// <summary>Gets the decoded log entries shown in the BLE telegram table.</summary>
    public IReadOnlyList<LoggedTelegramEntry> Telegrams { get; }

    /// <summary>Gets the decoded temperature data points for the temperature chart.</summary>
    public IReadOnlyList<ChartItem> Temperatures { get; }

    /// <summary>Gets the decoded relative humidity data points for the humidity chart.</summary>
    public IReadOnlyList<ChartItem> Humidities { get; }

    /// <summary>Gets the decoded ambient light (lux) data points for the illumination chart.</summary>
    public IReadOnlyList<ChartItem> Illuminations { get; }

    /// <summary>Gets the decoded battery/energy voltage (mV) data points for the voltage chart.</summary>
    public IReadOnlyList<ChartItem> Voltages { get; }

    /// <summary>Gets the signal strength (RSSI in dBm) data points for the signal chart.</summary>
    public IReadOnlyList<ChartItem> Rssis { get; }

    /// <summary>Gets the per-device latest summary snapshots discovered in this batch.</summary>
    public IReadOnlyList<SensorSummaryInfo> Sensors { get; }

    /// <summary>Gets aggregate statistics (count, min, max, average, latest) for temperature.</summary>
    public SensorStatistics TemperatureStats { get; }

    /// <summary>Gets aggregate statistics for humidity.</summary>
    public SensorStatistics HumidityStats { get; }

    /// <summary>Gets aggregate statistics for illumination.</summary>
    public SensorStatistics IlluminationStats { get; }

    /// <summary>Gets aggregate statistics for battery voltage.</summary>
    public SensorStatistics VoltageStats { get; }

    /// <summary>Gets aggregate statistics for signal strength (RSSI).</summary>
    public SensorStatistics RssiStats { get; }

    /// <summary>
    /// Creates a new <see cref="DecodedSensorBatch"/> containing decoded rows, chart points, and statistics.
    /// C# syntax note: Parameters with <c>= null</c> or <c>= default</c> are optional; callers may omit them.
    /// </summary>
    /// <param name="telegrams">Decoded telegram log rows.</param>
    /// <param name="temperatures">Temperature chart points.</param>
    /// <param name="humidities">Humidity chart points.</param>
    /// <param name="sensors">Per-sensor latest summary snapshots.</param>
    /// <param name="temperatureStats">Aggregate temperature statistics.</param>
    /// <param name="humidityStats">Aggregate humidity statistics.</param>
    /// <param name="illuminations">Optional illumination chart points (defaults to empty if omitted or <c>null</c>).</param>
    /// <param name="voltages">Optional battery voltage chart points (defaults to empty if omitted or <c>null</c>).</param>
    /// <param name="rssis">Optional RSSI chart points (defaults to empty if omitted or <c>null</c>).</param>
    /// <param name="illuminationStats">Optional illumination statistics (defaults to empty <c>SensorStatistics</c>).</param>
    /// <param name="voltageStats">Optional voltage statistics (defaults to empty <c>SensorStatistics</c>).</param>
    /// <param name="rssiStats">Optional RSSI statistics (defaults to empty <c>SensorStatistics</c>).</param>
    public DecodedSensorBatch(
        IReadOnlyList<LoggedTelegramEntry> telegrams,
        IReadOnlyList<ChartItem> temperatures,
        IReadOnlyList<ChartItem> humidities,
        IReadOnlyList<SensorSummaryInfo> sensors,
        SensorStatistics temperatureStats,
        SensorStatistics humidityStats,
        IReadOnlyList<ChartItem>? illuminations = null,
        IReadOnlyList<ChartItem>? voltages = null,
        IReadOnlyList<ChartItem>? rssis = null,
        SensorStatistics illuminationStats = default,
        SensorStatistics voltageStats = default,
        SensorStatistics rssiStats = default)
    {
        // Store the required collections and summary statistics directly on the read-only properties.
        Telegrams = telegrams;
        Temperatures = temperatures;
        Humidities = humidities;

        // Use the null-coalescing operator ("??") so any null optional list becomes a safe shared empty array.
        Illuminations = illuminations ?? Array.Empty<ChartItem>();
        Voltages = voltages ?? Array.Empty<ChartItem>();
        Rssis = rssis ?? Array.Empty<ChartItem>();

        Sensors = sensors;
        TemperatureStats = temperatureStats;
        HumidityStats = humidityStats;
        IlluminationStats = illuminationStats;
        VoltageStats = voltageStats;
        RssiStats = rssiStats;
    }
}
