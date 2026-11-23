using DataGathering.Common;
using DataGathering.WPF.Models;
using System.Globalization;

namespace DataGathering.WPF.Services;

public sealed class Stm550bTelegramDecoder : IBleTelegramDecoder
{
    private const string TemperatureProperty = "TEMPERATURE";
    private const string HumidityProperty = "HUMIDITY";
    private const string TemperatureUnit = " °C";
    private const string HumidityUnit = " % r.h.";
    private const int ParallelThreshold = 4096;

    private readonly STM550BEncoder _encoder = new();

    public DecodedSensorBatch Decode(IReadOnlyList<BleAdvertisementProjection> advertisements)
    {
        ArgumentNullException.ThrowIfNull(advertisements);
        int count = advertisements.Count;
        if (count == 0)
            return DecodedSensorBatch.Empty;

        if (count < ParallelThreshold || Environment.ProcessorCount <= 1)
            return DecodeSlice(advertisements, 0, count);

        int workerCount = Math.Min(Environment.ProcessorCount, count / (ParallelThreshold / 2));
        workerCount = Math.Max(1, workerCount);
        var chunks = new DecodedSensorBatch[workerCount];
        int chunkSize = (count + workerCount - 1) / workerCount;

        Parallel.For(0, workerCount, chunkIndex =>
        {
            int start = chunkIndex * chunkSize;
            int length = Math.Min(chunkSize, count - start);
            chunks[chunkIndex] = length > 0
                ? DecodeSlice(advertisements, start, length)
                : DecodedSensorBatch.Empty;
        });

        return MergeChunks(chunks);
    }

    private DecodedSensorBatch DecodeSlice(
        IReadOnlyList<BleAdvertisementProjection> advertisements,
        int start,
        int length)
    {
        var decodedTelegrams = new List<TelegramDescriptor>(length * 4);
        var temperatureItems = new List<ChartItem>(length);
        var humidityItems = new List<ChartItem>(length);
        var sensors = new HashSet<string>(StringComparer.Ordinal);
        var orderedSensors = new List<string>();

        SensorStatistics temperatureStats = SensorStatistics.Empty;
        SensorStatistics humidityStats = SensorStatistics.Empty;

        int end = start + length;
        for (int i = start; i < end; i++)
        {
            BleAdvertisementProjection item = advertisements[i];
            if (item.AdvertisementData is null || item.AdvertisementData.Length < 8)
                continue;

            double unixTimestamp = (item.ReceivedAt.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
            string deviceAddress = item.DeviceAddress ?? string.Empty;

            if (sensors.Add(deviceAddress))
                orderedSensors.Add(deviceAddress);

            foreach (TelegramDescriptor telegram in _encoder.Encode(item.AdvertisementData))
            {
                decodedTelegrams.Add(telegram);

                if (string.Equals(telegram.Property, TemperatureProperty, StringComparison.Ordinal))
                {
                    if (TryParseSensorValue(telegram.Value, TemperatureUnit, out float temperature))
                    {
                        temperatureItems.Add(new ChartItem(
                            unixTimestamp,
                            temperature,
                            deviceAddress,
                            TemperatureUnit));
                        temperatureStats = temperatureStats.Add(temperature);
                    }
                }
                else if (string.Equals(telegram.Property, HumidityProperty, StringComparison.Ordinal))
                {
                    if (TryParseSensorValue(telegram.Value, HumidityUnit, out float humidity))
                    {
                        humidityItems.Add(new ChartItem(
                            unixTimestamp,
                            humidity,
                            deviceAddress,
                            HumidityUnit));
                        humidityStats = humidityStats.Add(humidity);
                    }
                }
            }
        }

        return new DecodedSensorBatch(
            decodedTelegrams,
            temperatureItems,
            humidityItems,
            orderedSensors,
            temperatureStats,
            humidityStats);
    }

    private static DecodedSensorBatch MergeChunks(DecodedSensorBatch[] chunks)
    {
        int totalTelegrams = 0;
        int totalTemps = 0;
        int totalHums = 0;
        for (int i = 0; i < chunks.Length; i++)
        {
            totalTelegrams += chunks[i].Telegrams.Count;
            totalTemps += chunks[i].Temperatures.Count;
            totalHums += chunks[i].Humidities.Count;
        }

        var telegrams = new List<TelegramDescriptor>(totalTelegrams);
        var temperatures = new List<ChartItem>(totalTemps);
        var humidities = new List<ChartItem>(totalHums);
        var sensorSet = new HashSet<string>(StringComparer.Ordinal);
        var sensors = new List<string>();
        SensorStatistics tempStats = SensorStatistics.Empty;
        SensorStatistics humStats = SensorStatistics.Empty;

        for (int i = 0; i < chunks.Length; i++)
        {
            DecodedSensorBatch chunk = chunks[i];
            telegrams.AddRange(chunk.Telegrams);
            temperatures.AddRange(chunk.Temperatures);
            humidities.AddRange(chunk.Humidities);
            tempStats = tempStats.Merge(chunk.TemperatureStats);
            humStats = humStats.Merge(chunk.HumidityStats);

            for (int s = 0; s < chunk.Sensors.Count; s++)
            {
                if (sensorSet.Add(chunk.Sensors[s]))
                    sensors.Add(chunk.Sensors[s]);
            }
        }

        return new DecodedSensorBatch(telegrams, temperatures, humidities, sensors, tempStats, humStats);
    }

    private static bool TryParseSensorValue(string? value, ReadOnlySpan<char> unitSuffix, out float parsed)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            parsed = 0f;
            return false;
        }

        ReadOnlySpan<char> span = value.AsSpan().Trim();
        if (span.EndsWith(unitSuffix, StringComparison.Ordinal))
            span = span[..^unitSuffix.Length].TrimEnd();

        return float.TryParse(span, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed)
            || float.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed);
    }
}
