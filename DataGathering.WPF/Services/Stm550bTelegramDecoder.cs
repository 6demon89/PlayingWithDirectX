using DataGathering.Charts.Models;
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
        var decodedTelegrams = new List<LoggedTelegramEntry>(length * 4);
        var temperatureItems = new List<ChartItem>(length);
        var humidityItems = new List<ChartItem>(length);
        var sensorIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        var orderedSensors = new List<SensorSummaryInfo>();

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
            SensorAuthStatus authStatus = InferAuthStatus(item.AdvertisementData);
            bool hasMultiSensorDescriptor = false;

            foreach (TelegramDescriptor telegram in _encoder.Encode(item.AdvertisementData))
            {
                decodedTelegrams.Add(new LoggedTelegramEntry(
                    item.ReceivedAt,
                    deviceAddress,
                    item.Rssi,
                    telegram.Property,
                    telegram.Value));

                if (string.Equals(telegram.Property, TemperatureProperty, StringComparison.Ordinal))
                {
                    hasMultiSensorDescriptor = true;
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
                    hasMultiSensorDescriptor = true;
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
                else if (telegram.Property is "ILLUMINATION_CELL" or "ILLUMINATION_SENSOR" or "ACCELERATION" or "MAGNET" or "ENERGY_LEVEL" or "VOLTAGE")
                {
                    hasMultiSensorDescriptor = true;
                }
            }

            string profile = hasMultiSensorDescriptor ? "STM 550B" : "EnOcean 0x03DA";
            var summary = new SensorSummaryInfo(
                deviceAddress,
                profile,
                item.Rssi,
                item.ReceivedAt,
                authStatus);

            if (sensorIndices.TryGetValue(deviceAddress, out int existingIdx))
            {
                if (item.ReceivedAt >= orderedSensors[existingIdx].LastSeenAt)
                    orderedSensors[existingIdx] = summary;
            }
            else
            {
                sensorIndices.Add(deviceAddress, orderedSensors.Count);
                orderedSensors.Add(summary);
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

    private static SensorAuthStatus InferAuthStatus(byte[] payload)
    {
        // EnOcean BLE 0x03DA frames end with a 4-byte AES-128-CCM security signature (MIC).
        if (payload.Length < 8)
            return SensorAuthStatus.Unencrypted;

        int sigStart = payload.Length - 4;
        bool hasNonZeroMic = (payload[sigStart] | payload[sigStart + 1] | payload[sigStart + 2] | payload[sigStart + 3]) != 0;
        return hasNonZeroMic ? SensorAuthStatus.MissingKey : SensorAuthStatus.Unencrypted;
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

        var telegrams = new List<LoggedTelegramEntry>(totalTelegrams);
        var temperatures = new List<ChartItem>(totalTemps);
        var humidities = new List<ChartItem>(totalHums);
        var sensorIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        var sensors = new List<SensorSummaryInfo>();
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
                SensorSummaryInfo info = chunk.Sensors[s];
                if (sensorIndices.TryGetValue(info.DeviceAddress, out int existingIdx))
                {
                    if (info.LastSeenAt >= sensors[existingIdx].LastSeenAt)
                        sensors[existingIdx] = info;
                }
                else
                {
                    sensorIndices.Add(info.DeviceAddress, sensors.Count);
                    sensors.Add(info);
                }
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
