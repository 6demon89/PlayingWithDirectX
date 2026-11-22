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

    private readonly STM550BEncoder _encoder = new();

    public DecodedSensorBatch Decode(IReadOnlyList<BleAdvertisementProjection> advertisements)
    {
        ArgumentNullException.ThrowIfNull(advertisements);
        if (advertisements.Count == 0)
            return DecodedSensorBatch.Empty;

        var decodedTelegrams = new List<TelegramDescriptor>(advertisements.Count * 4);
        var temperatureItems = new List<ChartItem>(advertisements.Count);
        var humidityItems = new List<ChartItem>(advertisements.Count);

        SensorStatistics temperatureStats = SensorStatistics.Empty;
        SensorStatistics humidityStats = SensorStatistics.Empty;

        for (int i = 0; i < advertisements.Count; i++)
        {
            BleAdvertisementProjection item = advertisements[i];
            if (item.AdvertisementData is null || item.AdvertisementData.Length < 8)
                continue;

            double unixTimestamp = (item.ReceivedAt.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
            string deviceAddress = item.DeviceAddress ?? string.Empty;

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
            temperatureStats,
            humidityStats);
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

