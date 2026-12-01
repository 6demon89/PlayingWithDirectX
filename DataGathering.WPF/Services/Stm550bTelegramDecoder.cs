// =============================================================================
// File: Stm550bTelegramDecoder.cs
// Layer: WPF Services (Zero-Allocation BLE STM 550B Binary Decoder)
// Purpose:
//   Implements IBleTelegramDecoder to decode EnOcean BLE 0x03DA (STM 550B
//   multisensor) advertisement payloads into 5 chart channels (Temperature,
//   Humidity, Illumination, Voltage, RSSI), per-sensor summary snapshots, and
//   human-readable telegram log entries. Uses ReadOnlySpan<byte> to slice raw
//   packets without heap allocations, and switches to Parallel.For across CPU
//   cores when decoding large batches (>= 4096 packets).
// =============================================================================

using System.Buffers.Binary;
using System.Globalization;
using DataGathering.Charts.Models;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.Services;

/// <summary>
/// Zero-allocation <c>ReadOnlySpan&lt;byte&gt;</c> EnOcean BLE 0x03DA (STM 550B) decoder.
/// Decodes raw advertisement payloads directly into 5 chart channels (Temperature, Humidity,
/// Illumination, Voltage, RSSI), per-sensor live snapshots, and log rows.
/// </summary>
public sealed class Stm550bTelegramDecoder : IBleTelegramDecoder
{
    /// <summary>
    /// Canonical property labels written into <see cref="LoggedTelegramEntry.Property"/> for each STM 550B descriptor type.
    /// </summary>
    private const string TemperatureProperty = "TEMPERATURE";
    private const string HumidityProperty = "HUMIDITY";
    private const string VoltageProperty = "VOLTAGE";
    private const string EnergyLevelProperty = "ENERGY_LEVEL";
    private const string IlluminationCellProperty = "ILLUMINATION_CELL";
    private const string IlluminationSensorProperty = "ILLUMINATION_SENSOR";
    private const string AccelerationProperty = "ACCELERATION";
    private const string MagnetProperty = "MAGNET";
    private const string OptionalDataProperty = "OPTIONAL_DATA";

    /// <summary>
    /// Display unit suffixes appended to chart tooltips and formatted channel values.
    /// </summary>
    private const string TemperatureUnit = " °C";
    private const string HumidityUnit = " % r.h.";
    private const string IlluminationUnit = " lx";
    private const string VoltageUnit = " mV";
    private const string RssiUnit = " dBm";

    /// <summary>
    /// Minimum advertisement count required before splitting decoding across multiple threads with <see cref="Parallel.For"/>.
    /// </summary>
    private const int ParallelThreshold = 4096;

    /// <summary>
    /// Decodes a batch of BLE advertisements into chart items, statistics, sensor summaries, and log rows.
    /// </summary>
    /// <param name="advertisements">Input BLE advertisement projections ordered chronologically.</param>
    /// <returns>A <see cref="DecodedSensorBatch"/> containing all decoded outputs.</returns>
    public DecodedSensorBatch Decode(IReadOnlyList<BleAdvertisementProjection> advertisements)
    {
        // Guard against null or empty input.
        ArgumentNullException.ThrowIfNull(advertisements);
        int count = advertisements.Count;
        if (count == 0)
            return DecodedSensorBatch.Empty;

        // For smaller batches or single-core CPUs, decode directly on one thread to avoid parallel scheduling overhead.
        if (count < ParallelThreshold || Environment.ProcessorCount <= 1)
            return DecodeSlice(advertisements, 0, count);

        // Divide large batches into contiguous slices across CPU cores (at least 2048 items per worker).
        int workerCount = Math.Min(Environment.ProcessorCount, count / (ParallelThreshold / 2));
        workerCount = Math.Max(1, workerCount);
        var chunks = new DecodedSensorBatch[workerCount];
        // Ceiling division ensures every item is covered across workerCount chunks.
        int chunkSize = (count + workerCount - 1) / workerCount;

        // Decode each worker's non-overlapping slice independently in parallel (no shared locks needed!).
        Parallel.For(0, workerCount, chunkIndex =>
        {
            int start = chunkIndex * chunkSize;
            int length = Math.Min(chunkSize, count - start);
            chunks[chunkIndex] = length > 0
                ? DecodeSlice(advertisements, start, length)
                : DecodedSensorBatch.Empty;
        });

        // Combine all worker chunks back into a single unified DecodedSensorBatch in original chunk order.
        return MergeChunks(chunks);
    }

    /// <summary>
    /// Decodes a contiguous slice <c>[start .. start + length)</c> of advertisements on a single thread.
    /// </summary>
    /// <param name="advertisements">Full input advertisement list.</param>
    /// <param name="start">Zero-based start index of this slice.</param>
    /// <param name="length">Number of advertisements in this slice.</param>
    /// <returns>A <see cref="DecodedSensorBatch"/> covering only this slice.</returns>
    private static DecodedSensorBatch DecodeSlice(
        IReadOnlyList<BleAdvertisementProjection> advertisements,
        int start,
        int length)
    {
        // Pre-allocate thread-local lists so each parallel worker operates without contention.
        var decodedTelegrams = new List<LoggedTelegramEntry>(length * 4);
        var temperatureItems = new List<ChartItem>(length);
        var humidityItems = new List<ChartItem>(length);
        var illuminationItems = new List<ChartItem>(length);
        var voltageItems = new List<ChartItem>(length);
        var rssiItems = new List<ChartItem>(length);
        // Maps MAC address -> index in orderedSensors for O(1) sensor summary updates.
        var sensorIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        var orderedSensors = new List<SensorSummaryInfo>();

        // Running min/max/avg accumulators for each channel in this slice.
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
            // EnOcean 0x03DA packets must have at least 4 bytes sequence counter + 4 bytes security signature = 8 bytes.
            if (payload is null || payload.Length < 8)
                continue;

            // ReadOnlySpan<byte> creates a stack-only view over the byte array with zero heap allocations when slicing.
            ReadOnlySpan<byte> span = payload;
            double unixTimestamp = (item.ReceivedAt.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
            string deviceAddress = item.DeviceAddress ?? string.Empty;
            SensorAuthStatus authStatus = InferAuthStatus(span);

            // Record non-zero RSSI values into the RSSI chart channel and stats.
            if (item.Rssi != 0)
            {
                float rssiVal = item.Rssi;
                rssiItems.Add(new ChartItem(unixTimestamp, rssiVal, deviceAddress, RssiUnit));
                rssiStats = rssiStats.Add(rssiVal, item.ReceivedAt);
            }

            // Bytes [0..4): 32-bit rolling sequence counter preventing replay attacks.
            decodedTelegrams.Add(new LoggedTelegramEntry(
                item.ReceivedAt,
                deviceAddress,
                item.Rssi,
                "Sequence Counter",
                Convert.ToHexString(span.Slice(0, 4))));

            // Last 4 bytes: AES-128-CCM security signature (MIC).
            decodedTelegrams.Add(new LoggedTelegramEntry(
                item.ReceivedAt,
                deviceAddress,
                item.Rssi,
                "Security Signature",
                Convert.ToHexString(span.Slice(span.Length - 4, 4))));

            // Track values seen inside this single packet so we can update the sensor's summary snapshot after the loop.
            bool hasMultiSensorDescriptor = false;
            float? packetTemp = null;
            float? packetHumidity = null;
            ushort? packetLux = null;
            double? packetVoltageMv = null;
            string? packetMagnet = null;

            // Sensor descriptors sit between the 4-byte sequence counter (pos = 4) and the 4-byte MIC (Length - 4).
            int pos = 4;
            int payloadEnd = span.Length - 4;
            while (pos < payloadEnd)
            {
                // Descriptor header byte layout:
                //   bits [5..0] (mask 0x3F) = descriptor type ID (0=Temp, 1=Voltage, 6=Humidity, etc.)
                //   bits [7..6] (shift >> 6, mask 0x03) = payload length code (0->1B, 1->2B, 2->4B, 3->rest of payload)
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

                // Guard against truncated/corrupt descriptors whose declared length exceeds remaining bytes.
                if (pos + dataLen > payloadEnd)
                {
                    int available = Math.Max(0, payloadEnd - pos);
                    LogInvalidDataLength(decodedTelegrams, item, deviceAddress, type, available, dataLen);
                    break;
                }

                // Zero-allocation slice pointing to just this descriptor's data bytes.
                ReadOnlySpan<byte> slice = span.Slice(pos, dataLen);
                pos += dataLen;

                // Decode each EnOcean BLE descriptor type according to the STM 550B specification.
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
                        // Signed 16-bit little-endian integer scaled by 0.01 °C (e.g., 2245 -> 22.45 °C).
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
                        // Signed 16-bit little-endian integer scaled by 0.5 mV per LSB.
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
                        // Single unsigned byte scaled by 0.5% (0..200 -> 0..100%).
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
                        // Unsigned 16-bit little-endian lux reading; prefer type 5 (dedicated light sensor) over type 4 (solar cell) if both exist.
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
                        // Single byte in 0.5 % r.h. steps.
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
                        // Bit-packed 32-bit word: bits [31..30]=status, [29..20]=X, [19..10]=Y, [9..0]=Z (10 bits each, offset 512, 0.01g/LSB).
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
                        // Binary literal 0b10 (decimal 2) indicates magnet contact is Closed; otherwise Open.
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
                        // Dump vendor/optional payload bytes as uppercase hex.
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
                        // Log unrecognized descriptor IDs instead of failing the rest of the packet.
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

            // Label multi-descriptor frames as STM 550B; otherwise use the generic EnOcean BLE manufacturer ID label.
            string profile = hasMultiSensorDescriptor ? "STM 550B" : "EnOcean 0x03DA";

            // Upsert this device's SensorSummaryInfo within this slice, keeping whichever packet has the newer timestamp.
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
                // First time seeing this MAC address in this slice: append a new SensorSummaryInfo entry.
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

        // Return the decoded batch for this slice (to be returned directly or merged with other parallel slices).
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

    /// <summary>
    /// Appends a diagnostic log entry when a descriptor's declared byte length doesn't match the bytes available.
    /// </summary>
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

    /// <summary>
    /// Translates a numeric STM 550B descriptor type ID into its human-readable property label.
    /// </summary>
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

    /// <summary>
    /// Inspects the trailing 4-byte security signature (MIC) to infer whether the sensor packet is unencrypted
    /// (all-zero MIC) or encrypted without an imported key in the UI (<see cref="SensorAuthStatus.MissingKey"/>).
    /// </summary>
    private static SensorAuthStatus InferAuthStatus(ReadOnlySpan<byte> payload)
    {
        // EnOcean BLE 0x03DA frames end with a 4-byte AES-128-CCM security signature (MIC).
        if (payload.Length < 8)
            return SensorAuthStatus.Unencrypted;

        int sigStart = payload.Length - 4;
        // Bitwise OR across the last 4 bytes is non-zero if any signature byte is non-zero.
        bool hasNonZeroMic = (payload[sigStart] | payload[sigStart + 1] | payload[sigStart + 2] | payload[sigStart + 3]) != 0;
        return hasNonZeroMic ? SensorAuthStatus.MissingKey : SensorAuthStatus.Unencrypted;
    }

    /// <summary>
    /// Merges per-worker <see cref="DecodedSensorBatch"/> results from <see cref="Parallel.For"/> back into one combined batch.
    /// </summary>
    /// <param name="chunks">Array of partial batches in slice order.</param>
    /// <returns>One unified <see cref="DecodedSensorBatch"/> with combined lists, merged stats, and consolidated sensor cards.</returns>
    private static DecodedSensorBatch MergeChunks(DecodedSensorBatch[] chunks)
    {
        // First pass: sum exact element counts across all chunks so each combined List can be pre-sized once.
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

        // Allocate right-sized destination collections to avoid repeated list reallocations during merging.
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

        // Second pass: append each chunk's items, fold statistics, and merge per-device sensor summaries.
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

            // Merge per-sensor summary cards: sum packet counts and keep the newest non-null readings.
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
