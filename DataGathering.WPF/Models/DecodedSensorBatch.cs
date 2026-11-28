using DataGathering.Charts.Models;

namespace DataGathering.WPF.Models;

public sealed class DecodedSensorBatch
{
    public static DecodedSensorBatch Empty { get; } = new(
        Array.Empty<LoggedTelegramEntry>(),
        Array.Empty<ChartItem>(),
        Array.Empty<ChartItem>(),
        Array.Empty<SensorSummaryInfo>(),
        SensorStatistics.Empty,
        SensorStatistics.Empty);

    public IReadOnlyList<LoggedTelegramEntry> Telegrams { get; }
    public IReadOnlyList<ChartItem> Temperatures { get; }
    public IReadOnlyList<ChartItem> Humidities { get; }
    public IReadOnlyList<ChartItem> Illuminations { get; }
    public IReadOnlyList<ChartItem> Voltages { get; }
    public IReadOnlyList<ChartItem> Rssis { get; }
    public IReadOnlyList<SensorSummaryInfo> Sensors { get; }
    public SensorStatistics TemperatureStats { get; }
    public SensorStatistics HumidityStats { get; }
    public SensorStatistics IlluminationStats { get; }
    public SensorStatistics VoltageStats { get; }
    public SensorStatistics RssiStats { get; }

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
        Telegrams = telegrams;
        Temperatures = temperatures;
        Humidities = humidities;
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
