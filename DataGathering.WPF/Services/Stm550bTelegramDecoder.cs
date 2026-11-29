using System.Buffers.Binary;
using System.Globalization;
using DataGathering.Charts.Models;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.Services;

/// <summary>
/// Zero-allocation ReadOnlySpan&lt;byte&gt; EnOcean BLE 0x03DA (STM 550B) decoder.
/// Decodes raw advertisement payloads directly into 5 chart channels (Temperature, Humidity,
/// Illumination, Voltage, RSSI), per-sensor live snapshots, and log rows.
/// </summary>
public sealed class Stm550bTelegramDecoder : IBleTelegramDecoder
{
    private const string TemperatureProperty = "TEMPERATURE";
    private const string HumidityProperty = "HUMIDITY";
    private const string VoltageProperty = "VOLTAGE";
    private const string EnergyLevelProperty = "ENERGY_LEVEL";
    private const string IlluminationCellProperty = "ILLUMINATION_CELL";
    private const string IlluminationSensorProperty = "ILLUMINATION_SENSOR";
    private const string AccelerationProperty = "ACCELERATION";
    private const string MagnetProperty = "MAGNET";
    private const string OptionalDataProperty = "OPTIONAL_DATA";

    private const string TemperatureUnit = " °C";
    private const string HumidityUnit = " % r.h.";
    private const string IlluminationUnit = " lx";
    private const string VoltageUnit = " mV";
    private const string RssiUnit = " dBm";
    private const int ParallelThreshold = 4096;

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

    private static DecodedSensorBatch DecodeSlice(
        IReadOnlyList<BleAdvertisementProjection> advertisements,
        int start,
        int length)
    {
        var decodedTelegrams = new List<LoggedTelegramEntry>(length * 4);
        var temperatureItems = new List<ChartItem>(length);
        var humidityItems = new List<ChartItem>(length);
        var illuminationItems = new List<ChartItem>(length);
        var voltageItems = new List<ChartItem>(length);
        var rssiItems = new List<ChartItem>(length);
        var sensorIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        var orderedSensors = new List<SensorSummaryInfo>();

        SensorStatistics temperatureStats = SensorStatistics.Empty;
        SensorStatistics humidityStats = SensorStatistics.Empty;
        SensorStatistics illuminationStats = SensorStatistics.Empty;
        SensorStatistics voltageStats = SensorStatistics.Empty;
        SensorStatistics rssiStats = SensorStatistics.Empty;

        int end = start + length;
        for (int i = start; i < end; i++)
        {
            BleAdvertisementProjection item = advertisements[i];
            byte[]? payload = item.AdvertisementData;
            if (payload is null || payload.Length < 8)
                continue;

            ReadOnlySpan<byte> span = payload;
            double unixTimestamp = (item.ReceivedAt.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
            string deviceAddress = item.DeviceAddress ?? string.Empty;
            SensorAuthStatus authStatus = InferAuthStatus(span);

            if (item.Rssi != 0)
            {
                float rssiVal = item.Rssi;
                rssiItems.Add(new ChartItem(unixTimestamp, rssiVal, deviceAddress, RssiUnit));
                rssiStats = rssiStats.Add(rssiVal, item.ReceivedAt);
            }

            decodedTelegrams.Add(new LoggedTelegramEntry(
                item.ReceivedAt,
                deviceAddress,
                item.Rssi,
                "Sequence Counter",
                Convert.ToHexString(span.Slice(0, 4))));

            decodedTelegrams.Add(new LoggedTelegramEntry(
                item.ReceivedAt,
                deviceAddress,
                item.Rssi,
                "Security Signature",
                Convert.ToHexString(span.Slice(span.Length - 4, 4))));

            bool hasMultiSensorDescriptor = false;
            float? packetTemp = null;
            float? packetHumidity = null;
            ushort? packetLux = null;
            double? packetVoltageMv = null;
            string? packetMagnet = null;

            int pos = 4;
            int payloadEnd = span.Length - 4;
            while (pos < payloadEnd)
            {
                byte desc = span[pos++];
                byte type = (byte)(desc & 0x3F);
                int sizeCode = (desc >> 6) & 0x03;
                int dataLen = sizeCode switch
                {
                    0 => 1,
                    1 => 2,
                    2 => 4,
                    _ => Math.Max(0, payloadEnd - pos)
                };

                if (pos + dataLen > payloadEnd)
                {
                    int available = Math.Max(0, payloadEnd - pos);
                    LogInvalidDataLength(decodedTelegrams, item, deviceAddress, type, available, dataLen);
                    break;
                }

                ReadOnlySpan<byte> slice = span.Slice(pos, dataLen);
                pos += dataLen;

                switch (type)
                {
                    case 0: // TEMPERATURE (2 bytes, 0.01 °C)
                    {
                        if (slice.Length < 2)
                        {
                            LogInvalidDataLength(decodedTelegrams, item, deviceAddress, type, slice.Length, 2);
                            break;
                        }

                        hasMultiSensorDescriptor = true;
                        float temp = BinaryPrimitives.ReadInt16LittleEndian(slice) * 0.01f;
                        packetTemp = temp;
                        temperatureItems.Add(new ChartItem(unixTimestamp, temp, deviceAddress, TemperatureUnit));
                        temperatureStats = temperatureStats.Add(temp, item.ReceivedAt);
                        decodedTelegrams.Add(new LoggedTelegramEntry(
                            item.ReceivedAt,
                            deviceAddress,
                            item.Rssi,
                            TemperatureProperty,
                            string.Create(CultureInfo.InvariantCulture, $"{temp:0.00} °C")));
                        break;
                    }
                    case 1: // VOLTAGE (2 bytes, 0.5 mV)
                    {
                        if (slice.Length < 2)
                        {
                            LogInvalidDataLength(decodedTelegrams, item, deviceAddress, type, slice.Length, 2);
                            break;
                        }

                        hasMultiSensorDescriptor = true;
                        double mv = BinaryPrimitives.ReadInt16LittleEndian(slice) * 0.5d;
                        packetVoltageMv = mv;
                        float mvFloat = (float)mv;
                        voltageItems.Add(new ChartItem(unixTimestamp, mvFloat, deviceAddress, VoltageUnit));
                        voltageStats = voltageStats.Add(mvFloat, item.ReceivedAt);
                        decodedTelegrams.Add(new LoggedTelegramEntry(
                            item.ReceivedAt,
                            deviceAddress,
                            item.Rssi,
                            VoltageProperty,
                            string.Create(CultureInfo.InvariantCulture, $"{mv:0.##} mV")));
                        break;
                    }
                    case 2: // ENERGY_LEVEL (1 byte, 0.5 %)
                    {
                        if (slice.Length < 1)
                            break;

                        hasMultiSensorDescriptor = true;
                        float pct = slice[0] * 0.5f;
                        decodedTelegrams.Add(new LoggedTelegramEntry(
                            item.ReceivedAt,
                            deviceAddress,
                            item.Rssi,
                            EnergyLevelProperty,
                            string.Create(CultureInfo.InvariantCulture, $"{pct:0.#} %")));
                        break;
                    }
                    case 4: // ILLUMINATION_CELL (2 bytes, lx)
                    case 5: // ILLUMINATION_SENSOR (2 bytes, lx)
                    {
                        if (slice.Length < 2)
                        {
                            LogInvalidDataLength(decodedTelegrams, item, deviceAddress, type, slice.Length, 2);
                            break;
                        }

                        hasMultiSensorDescriptor = true;
                        ushort lx = BinaryPrimitives.ReadUInt16LittleEndian(slice);
                        packetLux ??= lx;
                        if (type == 5)
                            packetLux = lx;
                        illuminationItems.Add(new ChartItem(unixTimestamp, lx, deviceAddress, IlluminationUnit));
                        illuminationStats = illuminationStats.Add(lx, item.ReceivedAt);
                        decodedTelegrams.Add(new LoggedTelegramEntry(
                            item.ReceivedAt,
                            deviceAddress,
                            item.Rssi,
                            type == 4 ? IlluminationCellProperty : IlluminationSensorProperty,
                            string.Create(CultureInfo.InvariantCulture, $"{lx} lx")));
                        break;
                    }
                    case 6: // HUMIDITY (1 byte, 0.5 % r.h.)
                    {
                        if (slice.Length < 1)
                            break;

                        hasMultiSensorDescriptor = true;
                        float hum = slice[0] * 0.5f;
                        packetHumidity = hum;
                        humidityItems.Add(new ChartItem(unixTimestamp, hum, deviceAddress, HumidityUnit));
                        humidityStats = humidityStats.Add(hum, item.ReceivedAt);
                        decodedTelegrams.Add(new LoggedTelegramEntry(
                            item.ReceivedAt,
                            deviceAddress,
                            item.Rssi,
                            HumidityProperty,
                            string.Create(CultureInfo.InvariantCulture, $"{hum:0.#} % r.h.")));
                        break;
                    }
                    case 10: // ACCELERATION (4 bytes)
                    {
                        if (slice.Length < 4)
                        {
                            LogInvalidDataLength(decodedTelegrams, item, deviceAddress, type, slice.Length, 4);
                            break;
                        }

                        hasMultiSensorDescriptor = true;
                        uint raw = BinaryPrimitives.ReadUInt32LittleEndian(slice);
                        uint status = raw >> 30;
                        string statusString = status switch
                        {
                            1 => "Periodic update",
                            2 => "Acceleration wake",
                            3 => "Disabled",
                            _ => "out of bound"
                        };

                        float z = ((raw & 0x3FFu) - 512f) / 100f;
                        float y = (((raw >> 10) & 0x3FFu) - 512f) / 100f;
                        float x = (((raw >> 20) & 0x3FFu) - 512f) / 100f;

                        decodedTelegrams.Add(new LoggedTelegramEntry(
                            item.ReceivedAt,
                            deviceAddress,
                            item.Rssi,
                            AccelerationProperty,
                            string.Create(CultureInfo.InvariantCulture, $"{statusString} X = {x:0.##}g Y = {y:0.##}g Z = {z:0.##}g")));
                        break;
                    }
                    case 35: // MAGNET (1 byte)
                    {
                        if (slice.Length < 1)
                            break;

                        hasMultiSensorDescriptor = true;
                        string magnetState = slice[0] == 0b10 ? "Closed" : "Open";
                        packetMagnet = magnetState;
                        decodedTelegrams.Add(new LoggedTelegramEntry(
                            item.ReceivedAt,
                            deviceAddress,
                            item.Rssi,
                            MagnetProperty,
                            magnetState));
                        break;
                    }
                    case 60: // OPTIONAL_DATA
                    {
                        decodedTelegrams.Add(new LoggedTelegramEntry(
                            item.ReceivedAt,
                            deviceAddress,
                            item.Rssi,
                            OptionalDataProperty,
                            Convert.ToHexString(slice)));
                        break;
                    }
                    default:
                    {
                        decodedTelegrams.Add(new LoggedTelegramEntry(
                            item.ReceivedAt,
                            deviceAddress,
                            item.Rssi,
                            "unknown",
                            "descriptor"));
                        break;
                    }
                }
            }

            string profile = hasMultiSensorDescriptor ? "STM 550B" : "EnOcean 0x03DA";

            if (sensorIndices.TryGetValue(deviceAddress, out int existingIdx))
            {
                SensorSummaryInfo existing = orderedSensors[existingIdx];
                bool isNewerOrEqual = item.ReceivedAt >= existing.LastSeenAt;
                orderedSensors[existingIdx] = new SensorSummaryInfo(
                    deviceAddress,
                    isNewerOrEqual ? profile : existing.DeviceProfile,
                    isNewerOrEqual ? item.Rssi : existing.LastRssi,
                    isNewerOrEqual ? item.ReceivedAt : existing.LastSeenAt,
                    isNewerOrEqual ? authStatus : existing.AuthStatus,
                    isNewerOrEqual ? (packetTemp ?? existing.LatestTemperature) : (existing.LatestTemperature ?? packetTemp),
                    isNewerOrEqual ? (packetHumidity ?? existing.LatestHumidity) : (existing.LatestHumidity ?? packetHumidity),
                    existing.PacketCount + 1,
                    isNewerOrEqual ? (packetLux ?? existing.LatestIlluminationLux) : (existing.LatestIlluminationLux ?? packetLux),
                    isNewerOrEqual ? (packetVoltageMv ?? existing.LatestVoltageMv) : (existing.LatestVoltageMv ?? packetVoltageMv),
                    isNewerOrEqual ? (packetMagnet ?? existing.LatestMagnetState) : (existing.LatestMagnetState ?? packetMagnet));
            }
            else
            {
                sensorIndices.Add(deviceAddress, orderedSensors.Count);
                orderedSensors.Add(new SensorSummaryInfo(
                    deviceAddress,
                    profile,
                    item.Rssi,
                    item.ReceivedAt,
                    authStatus,
                    packetTemp,
                    packetHumidity,
                    1,
                    packetLux,
                    packetVoltageMv,
                    packetMagnet));
            }
        }

        return new DecodedSensorBatch(
            decodedTelegrams,
            temperatureItems,
            humidityItems,
            orderedSensors,
            temperatureStats,
            humidityStats,
            illuminationItems,
            voltageItems,
            rssiItems,
            illuminationStats,
            voltageStats,
            rssiStats);
    }

    private static void LogInvalidDataLength(
        List<LoggedTelegramEntry> decodedTelegrams,
        BleAdvertisementProjection item,
        string deviceAddress,
        byte descriptorType,
        int actualLength,
        int expectedLength)
    {
        decodedTelegrams.Add(new LoggedTelegramEntry(
            item.ReceivedAt,
            deviceAddress,
            item.Rssi,
            GetDescriptorName(descriptorType),
            string.Create(CultureInfo.InvariantCulture, $"Error Invalid data length {actualLength} : {expectedLength}")));
    }

    private static string GetDescriptorName(byte type) => type switch
    {
        0 => TemperatureProperty,
        1 => VoltageProperty,
        2 => EnergyLevelProperty,
        4 => IlluminationCellProperty,
        5 => IlluminationSensorProperty,
        6 => HumidityProperty,
        10 => AccelerationProperty,
        35 => MagnetProperty,
        60 => OptionalDataProperty,
        _ => "unknown"
    };

    private static SensorAuthStatus InferAuthStatus(ReadOnlySpan<byte> payload)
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
        int totalLux = 0;
        int totalVolts = 0;
        int totalRssi = 0;

        for (int i = 0; i < chunks.Length; i++)
        {
            totalTelegrams += chunks[i].Telegrams.Count;
            totalTemps += chunks[i].Temperatures.Count;
            totalHums += chunks[i].Humidities.Count;
            totalLux += chunks[i].Illuminations.Count;
            totalVolts += chunks[i].Voltages.Count;
            totalRssi += chunks[i].Rssis.Count;
        }

        var telegrams = new List<LoggedTelegramEntry>(totalTelegrams);
        var temperatures = new List<ChartItem>(totalTemps);
        var humidities = new List<ChartItem>(totalHums);
        var illuminations = new List<ChartItem>(totalLux);
        var voltages = new List<ChartItem>(totalVolts);
        var rssis = new List<ChartItem>(totalRssi);
        var sensorIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        var sensors = new List<SensorSummaryInfo>();

        SensorStatistics tempStats = SensorStatistics.Empty;
        SensorStatistics humStats = SensorStatistics.Empty;
        SensorStatistics luxStats = SensorStatistics.Empty;
        SensorStatistics voltStats = SensorStatistics.Empty;
        SensorStatistics rssiStats = SensorStatistics.Empty;

        for (int i = 0; i < chunks.Length; i++)
        {
            DecodedSensorBatch chunk = chunks[i];
            telegrams.AddRange(chunk.Telegrams);
            temperatures.AddRange(chunk.Temperatures);
            humidities.AddRange(chunk.Humidities);
            illuminations.AddRange(chunk.Illuminations);
            voltages.AddRange(chunk.Voltages);
            rssis.AddRange(chunk.Rssis);

            tempStats = tempStats.Merge(chunk.TemperatureStats);
            humStats = humStats.Merge(chunk.HumidityStats);
            luxStats = luxStats.Merge(chunk.IlluminationStats);
            voltStats = voltStats.Merge(chunk.VoltageStats);
            rssiStats = rssiStats.Merge(chunk.RssiStats);

            for (int s = 0; s < chunk.Sensors.Count; s++)
            {
                SensorSummaryInfo info = chunk.Sensors[s];
                if (sensorIndices.TryGetValue(info.DeviceAddress, out int existingIdx))
                {
                    SensorSummaryInfo existing = sensors[existingIdx];
                    bool isNewerOrEqual = info.LastSeenAt >= existing.LastSeenAt;
                    sensors[existingIdx] = new SensorSummaryInfo(
                        info.DeviceAddress,
                        isNewerOrEqual ? info.DeviceProfile : existing.DeviceProfile,
                        isNewerOrEqual ? info.LastRssi : existing.LastRssi,
                        isNewerOrEqual ? info.LastSeenAt : existing.LastSeenAt,
                        isNewerOrEqual ? info.AuthStatus : existing.AuthStatus,
                        isNewerOrEqual ? (info.LatestTemperature ?? existing.LatestTemperature) : (existing.LatestTemperature ?? info.LatestTemperature),
                        isNewerOrEqual ? (info.LatestHumidity ?? existing.LatestHumidity) : (existing.LatestHumidity ?? info.LatestHumidity),
                        existing.PacketCount + info.PacketCount,
                        isNewerOrEqual ? (info.LatestIlluminationLux ?? existing.LatestIlluminationLux) : (existing.LatestIlluminationLux ?? info.LatestIlluminationLux),
                        isNewerOrEqual ? (info.LatestVoltageMv ?? existing.LatestVoltageMv) : (existing.LatestVoltageMv ?? info.LatestVoltageMv),
                        isNewerOrEqual ? (info.LatestMagnetState ?? existing.LatestMagnetState) : (existing.LatestMagnetState ?? info.LatestMagnetState));
                }
                else
                {
                    sensorIndices.Add(info.DeviceAddress, sensors.Count);
                    sensors.Add(info);
                }
            }
        }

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
