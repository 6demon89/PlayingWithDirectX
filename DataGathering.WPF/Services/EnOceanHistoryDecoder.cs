// =============================================================================
// File: EnOceanHistoryDecoder.cs
// Layer: WPF Services (Historical EnOcean ESP3 Stream Decoder)
// Purpose:
//   Replays raw UART byte chunks saved in SQLite through the UARTLib ESP3
//   packet parser and EnOcean Equipment Profile (EEP) decoder. Maintains one
//   parser state machine per FTDI USB dongle serial number so split packets
//   across adjacent chunks reassemble cleanly without leaking across dongles.
// =============================================================================

using DataGathering.WPF.Models;
using UARTLib;

namespace DataGathering.WPF.Services;

/// <summary>
/// Decodes persisted SQLite <see cref="StoredUartChunk"/> streams into structured <see cref="EnOceanTelemetrySample"/> rows
/// using an isolated <see cref="Esp3ParserContext"/> per FTDI dongle serial number.
/// </summary>
/// <remarks>
/// <c>static class</c> means all decoding helpers are called directly on the class name without creating an instance.
/// </remarks>
public static class EnOceanHistoryDecoder
{
    /// <summary>
    /// Feeds a chronologically ordered list of raw UART chunks through per-dongle ESP3 parsers and decodes every
    /// radio telegram (ERP1/ERP2) into chart-ready <see cref="EnOceanTelemetrySample"/> records.
    /// </summary>
    /// <param name="chunks">
    /// Chronologically ordered raw UART byte chunks from SQLite.
    /// </param>
    /// <param name="registry">
    /// Optional <see cref="EepRegistry"/> used to interpret EEP payloads; defaults to <see cref="EepRegistry.Default"/> when <c>null</c>.
    /// </param>
    /// <returns>
    /// A read-only list of decoded <see cref="EnOceanTelemetrySample"/> objects with extracted metrics.
    /// </returns>
    public static IReadOnlyList<EnOceanTelemetrySample> DecodeChunks(
        IReadOnlyList<StoredUartChunk> chunks,
        EepRegistry? registry = null)
    {
        // Guard against null or empty chunk lists.
        ArgumentNullException.ThrowIfNull(chunks);
        if (chunks.Count == 0)
            return Array.Empty<EnOceanTelemetrySample>();

        // Use the caller's custom EEP registry if provided, otherwise fall back (??) to the built-in default registry.
        EepRegistry eep = registry ?? EepRegistry.Default;
        // One ESP3 byte-stream parser per FTDI dongle serial number (case-insensitive) so partial frames don't mix across dongles.
        var parsers = new Dictionary<string, Esp3ParserContext>(StringComparer.OrdinalIgnoreCase);
        // Tracks the last timestamp seen per dongle to detect time gaps where stale partial bytes should be discarded.
        var lastChunkUtcBySerial = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        // Reused buffer holding packets emitted by the parser during a single Feed() call.
        var pendingPackets = new List<Esp3Packet>(4);
        var samples = new List<EnOceanTelemetrySample>(chunks.Count);

        // Walk through every UART chunk in chronological order.
        for (int i = 0; i < chunks.Count; i++)
        {
            StoredUartChunk chunk = chunks[i];
            // Skip empty chunks that contain no UART bytes.
            if (chunk.RawData.Length == 0)
                continue;

            // Ensure the timestamp is normalized to UTC before computing time gaps and Unix epoch seconds.
            DateTime tsUtc = chunk.ReceivedAtUtc.Kind == DateTimeKind.Utc
                ? chunk.ReceivedAtUtc
                : chunk.ReceivedAtUtc.ToUniversalTime();

            // Normalize null serial numbers to empty string so Dictionary lookup never receives a null key.
            string serial = chunk.SerialNumber ?? string.Empty;
            if (!parsers.TryGetValue(serial, out Esp3ParserContext? parser))
            {
                // First time seeing this dongle: create a dedicated ESP3 parser and wire its PacketReceived event
                // using a lambda expression ((_, pkt) => ...) to collect completed frames into pendingPackets.
                parser = new Esp3ParserContext();
                parser.PacketReceived += (_, pkt) => pendingPackets.Add(pkt);
                parsers[serial] = parser;
            }
            else if (lastChunkUtcBySerial.TryGetValue(serial, out DateTime prevUtc))
            {
                // If more than 5 seconds elapsed (or time moved backwards), reset the parser so leftover partial bytes
                // from an interrupted stream don't corrupt the next valid ESP3 frame.
                TimeSpan gap = tsUtc - prevUtc;
                if (gap.TotalSeconds > 5.0 || gap < TimeSpan.Zero)
                    parser.Reset();
            }

            // Record this chunk's timestamp for the next gap check.
            lastChunkUtcBySerial[serial] = tsUtc;

            // Clear any packets from the previous chunk, then feed this chunk's bytes into the ESP3 state machine.
            pendingPackets.Clear();
            parser.Feed(chunk.RawData);

            // If no complete ESP3 packet finished in this chunk (e.g., only half a frame arrived so far), wait for the next chunk.
            if (pendingPackets.Count == 0)
                continue;

            // Precompute local time and Unix epoch seconds once for all packets extracted from this chunk.
            DateTime tsLocal = tsUtc.ToLocalTime();
            double unixSeconds = (tsUtc - DateTime.UnixEpoch).TotalSeconds;

            // Decode each completed ESP3 packet emitted from this chunk.
            for (int p = 0; p < pendingPackets.Count; p++)
            {
                Esp3Packet packet = pendingPackets[p];
                // Keep only EnOcean Radio ERP1 and ERP2 telegrams; ignore dongle responses, smart ack, etc.
                if (packet.PacketType is not ((byte)Esp3PacketType.RadioErp1 or (byte)Esp3PacketType.RadioErp2))
                    continue;

                // Decode the raw ESP3 payload via the EEP registry and normalize the 8-hex-digit sender ID.
                EepDecodedTelegram decoded = eep.DecodeEsp3(packet);
                string senderId = EnOceanIdNormalizer.Normalize(decoded.SenderHex);
                // Filter out invalid/broadcast sender IDs (such as 00000000 or FFFFFFFF).
                if (!EnOceanIdNormalizer.IsValidRadioSenderId(senderId))
                    continue;

                // Convert the full ESP3 packet back to an uppercase hex string so the user can inspect or re-decode it later.
                string rawHex = string.Empty;
                try { rawHex = Convert.ToHexString(packet.ToBytes()); } catch { }

                // Extract chartable numeric and discrete metrics (Temperature, Humidity, Contact, RSSI, etc.).
                IReadOnlyList<EnOceanMetricPoint> metrics = EnOceanMetricExtractor.Extract(decoded.Fields, decoded.RssiDbm);

                // Build an immutable EnOceanTelemetrySample representing this historical telegram.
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

    /// <summary>
    /// Re-decodes an existing <see cref="EnOceanTelemetrySample"/> from its stored <c>RawFrameHex</c> using an explicit
    /// EnOcean Equipment Profile ID (for example, when the user assigns or changes a sensor's EEP profile in the UI).
    /// </summary>
    /// <param name="sample">The previously decoded sample containing <c>RawFrameHex</c>.</param>
    /// <param name="explicitProfileId">Optional EEP profile ID override (e.g., <c>"A5-04-01"</c>).</param>
    /// <param name="registry">Optional EEP registry; defaults to <see cref="EepRegistry.Default"/>.</param>
    /// <returns>
    /// A new <see cref="EnOceanTelemetrySample"/> decoded with the requested profile, or the original <paramref name="sample"/>
    /// if raw hex is missing or cannot be re-parsed.
    /// </returns>
    public static EnOceanTelemetrySample ReDecodeSample(
        EnOceanTelemetrySample sample,
        string? explicitProfileId = null,
        EepRegistry? registry = null)
    {
        // Guard against null input; samples without RawFrameHex (such as synthetic demo samples) cannot be re-decoded.
        ArgumentNullException.ThrowIfNull(sample);
        if (string.IsNullOrWhiteSpace(sample.RawFrameHex))
            return sample;

        try
        {
            // Parse the saved hex string back into raw ESP3 bytes and run a one-shot parser to reconstruct Esp3Packet.
            byte[] bytes = Convert.FromHexString(sample.RawFrameHex);
            var parser = new Esp3ParserContext();
            Esp3Packet? parsed = null;
            // '??=' assigns 'parsed' only on the first packet received.
            parser.PacketReceived += (_, pkt) => parsed ??= pkt;
            parser.Feed(bytes);

            // If the hex bytes did not form a valid ESP3 packet, return the original sample untouched.
            if (parsed is null)
                return sample;

            // Decode using the caller-supplied explicit EEP profile and re-extract plottable chart metrics.
            EepRegistry eep = registry ?? EepRegistry.Default;
            EepDecodedTelegram decoded = eep.DecodeEsp3(parsed, explicitProfileId);
            IReadOnlyList<EnOceanMetricPoint> metrics = EnOceanMetricExtractor.Extract(decoded.Fields, decoded.RssiDbm);

            // Return an updated sample preserving the original timestamps, serial number, sender ID, and direction.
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
            // If hex decoding or ESP3 parsing throws, fall back gracefully to the original sample.
            return sample;
        }
    }
}

