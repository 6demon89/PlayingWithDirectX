using DataGathering.WPF.Models;
using UARTLib;

namespace DataGathering.WPF.Services;

/// <summary>
/// Decodes persisted SQLite <see cref="StoredUartChunk"/> streams into structured <see cref="EnOceanTelemetrySample"/> rows
/// using an isolated <see cref="Esp3ParserContext"/> per FTDI dongle serial number.
/// </summary>
public static class EnOceanHistoryDecoder
{
    public static IReadOnlyList<EnOceanTelemetrySample> DecodeChunks(
        IReadOnlyList<StoredUartChunk> chunks,
        EepRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        if (chunks.Count == 0)
            return Array.Empty<EnOceanTelemetrySample>();

        EepRegistry eep = registry ?? EepRegistry.Default;
        var parsers = new Dictionary<string, Esp3ParserContext>(StringComparer.OrdinalIgnoreCase);
        var lastChunkUtcBySerial = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var pendingPackets = new List<Esp3Packet>(4);
        var samples = new List<EnOceanTelemetrySample>(chunks.Count);

        for (int i = 0; i < chunks.Count; i++)
        {
            StoredUartChunk chunk = chunks[i];
            if (chunk.RawData.Length == 0)
                continue;

            DateTime tsUtc = chunk.ReceivedAtUtc.Kind == DateTimeKind.Utc
                ? chunk.ReceivedAtUtc
                : chunk.ReceivedAtUtc.ToUniversalTime();

            string serial = chunk.SerialNumber ?? string.Empty;
            if (!parsers.TryGetValue(serial, out Esp3ParserContext? parser))
            {
                parser = new Esp3ParserContext();
                parser.PacketReceived += (_, pkt) => pendingPackets.Add(pkt);
                parsers[serial] = parser;
            }
            else if (lastChunkUtcBySerial.TryGetValue(serial, out DateTime prevUtc))
            {
                TimeSpan gap = tsUtc - prevUtc;
                if (gap.TotalSeconds > 5.0 || gap < TimeSpan.Zero)
                    parser.Reset();
            }

            lastChunkUtcBySerial[serial] = tsUtc;

            pendingPackets.Clear();
            parser.Feed(chunk.RawData);

            if (pendingPackets.Count == 0)
                continue;

            DateTime tsLocal = tsUtc.ToLocalTime();
            double unixSeconds = (tsUtc - DateTime.UnixEpoch).TotalSeconds;

            for (int p = 0; p < pendingPackets.Count; p++)
            {
                Esp3Packet packet = pendingPackets[p];
                if (packet.PacketType is not ((byte)Esp3PacketType.RadioErp1 or (byte)Esp3PacketType.RadioErp2))
                    continue;

                EepDecodedTelegram decoded = eep.DecodeEsp3(packet);
                string senderId = EnOceanIdNormalizer.Normalize(decoded.SenderHex);
                if (!EnOceanIdNormalizer.IsValidRadioSenderId(senderId))
                    continue;

                string rawHex = string.Empty;
                try { rawHex = Convert.ToHexString(packet.ToBytes()); } catch { }

                IReadOnlyList<EnOceanMetricPoint> metrics = EnOceanMetricExtractor.Extract(decoded.Fields, decoded.RssiDbm);

                samples.Add(new EnOceanTelemetrySample
                {
                    TimestampUtc = tsUtc,
                    TimestampLocal = tsLocal,
                    UnixSeconds = unixSeconds,
                    SerialNumber = serial,
                    SenderId = senderId,
                    Direction = "RX",
                    Protocol = decoded.Protocol,
                    RorgDisplay = string.IsNullOrEmpty(decoded.RorgName)
                        ? decoded.Protocol
                        : $"{decoded.RorgName} ({decoded.RorgHex})",
                    ProfileId = decoded.ProfileId,
                    ProfileTitle = decoded.ProfileTitle,
                    RssiDbm = decoded.RssiDbm,
                    Summary = decoded.Summary,
                    RawFrameHex = rawHex,
                    IsStoredHistory = true,
                    Metrics = metrics
                });
            }
        }

        return samples;
    }

    public static EnOceanTelemetrySample ReDecodeSample(
        EnOceanTelemetrySample sample,
        string? explicitProfileId = null,
        EepRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (string.IsNullOrWhiteSpace(sample.RawFrameHex))
            return sample;

        try
        {
            byte[] bytes = Convert.FromHexString(sample.RawFrameHex);
            var parser = new Esp3ParserContext();
            Esp3Packet? parsed = null;
            parser.PacketReceived += (_, pkt) => parsed ??= pkt;
            parser.Feed(bytes);

            if (parsed is null)
                return sample;

            EepRegistry eep = registry ?? EepRegistry.Default;
            EepDecodedTelegram decoded = eep.DecodeEsp3(parsed, explicitProfileId);
            IReadOnlyList<EnOceanMetricPoint> metrics = EnOceanMetricExtractor.Extract(decoded.Fields, decoded.RssiDbm);

            return new EnOceanTelemetrySample
            {
                TimestampUtc = sample.TimestampUtc,
                TimestampLocal = sample.TimestampLocal,
                UnixSeconds = sample.UnixSeconds,
                SerialNumber = sample.SerialNumber,
                SenderId = sample.SenderId,
                Direction = sample.Direction,
                Protocol = decoded.Protocol,
                RorgDisplay = string.IsNullOrEmpty(decoded.RorgName)
                    ? decoded.Protocol
                    : $"{decoded.RorgName} ({decoded.RorgHex})",
                ProfileId = decoded.ProfileId,
                ProfileTitle = decoded.ProfileTitle,
                RssiDbm = decoded.RssiDbm ?? sample.RssiDbm,
                Summary = decoded.Summary,
                RawFrameHex = sample.RawFrameHex,
                IsStoredHistory = sample.IsStoredHistory,
                Metrics = metrics
            };
        }
        catch
        {
            return sample;
        }
    }
}

