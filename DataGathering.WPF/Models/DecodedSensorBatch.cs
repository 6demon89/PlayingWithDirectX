using DataGathering.Common;

namespace DataGathering.WPF.Models;

public sealed class DecodedSensorBatch
{
    public static DecodedSensorBatch Empty { get; } = new(
        Array.Empty<TelegramDescriptor>(),
        Array.Empty<ChartItem>(),
        Array.Empty<ChartItem>(),
        SensorStatistics.Empty,
        SensorStatistics.Empty);

    public IReadOnlyList<TelegramDescriptor> Telegrams { get; }
    public IReadOnlyList<ChartItem> Temperatures { get; }
    public IReadOnlyList<ChartItem> Humidities { get; }
    public SensorStatistics TemperatureStats { get; }
    public SensorStatistics HumidityStats { get; }

    public DecodedSensorBatch(
        IReadOnlyList<TelegramDescriptor> telegrams,
        IReadOnlyList<ChartItem> temperatures,
        IReadOnlyList<ChartItem> humidities,
        SensorStatistics temperatureStats,
        SensorStatistics humidityStats)
    {
        Telegrams = telegrams;
        Temperatures = temperatures;
        Humidities = humidities;
        TemperatureStats = temperatureStats;
        HumidityStats = humidityStats;
    }
}

