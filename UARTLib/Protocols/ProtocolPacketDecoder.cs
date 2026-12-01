// ============================================================================
// File: ProtocolPacketDecoder.cs
// Role: Generic, JSON-driven packet matcher and field decoder. Given a parsed
//       ProtocolFrame, it checks PacketDefinition rules in priority order,
//       slices out bytes or bitfields, applies endianness/scaling/lookup tables,
//       or delegates EnOcean ERP1/ERP2 radio telegrams to EepRegistry.
//       Think of ProtocolPacketDecoder like a "universal translator": it turns
//       opaque byte arrays into a DecodedProtocolPacket filled with named
//       values, units, and a one-line summary.
// C# Keywords Used:
//   - public / private: Controls visibility of decoder API vs. helper methods.
//   - sealed: Prevents inheritance from this decoder service class.
//   - readonly: Ensures the definition, registry, and sorted rules are fixed
//               at construction time.
//   - out: Output parameter keyword (`TryExtractField`) returning both a bool
//          success flag and the decoded DecodedFieldValue together.
//   - ReadOnlySpan&lt;byte&gt;: Zero-copy slice view over Data/OptionalData/RawFrame.
//   - ^1 (index-from-end): Accesses the last byte of an array cleanly.
// ============================================================================

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UARTLib.Protocols;

/// <summary>
/// Generic packet matcher and field extractor driven by <see cref="ProtocolDefinition"/>.
/// Supports EnOcean EEP sub-decoding when the loaded protocol carries <c>erp1</c>/<c>erp2</c> tags.
/// </summary>
/// <remarks>
/// Packet matching rules are pre-sorted in descending <see cref="PacketDefinition.Priority"/> order
/// during construction so specific packet rules are always evaluated before generic ones.
/// </remarks>
public sealed class ProtocolPacketDecoder
{
    private readonly ProtocolDefinition _definition;
    private readonly EepRegistry _eepRegistry;
    private readonly List<PacketDefinition> _orderedPackets;

    /// <summary>
    /// Initializes a decoder for <paramref name="definition"/>, sorting packet rules from highest to lowest priority.
    /// </summary>
    /// <remarks>
    /// Defaults to <see cref="EepRegistry.Default"/> when <paramref name="eepRegistry"/> is omitted.
    /// </remarks>
    /// <param name="definition">Protocol definition containing packet rules and lookup tables.</param>
    /// <param name="eepRegistry">Optional EnOcean Equipment Profile registry; defaults to <see cref="EepRegistry.Default"/>.</param>
    public ProtocolPacketDecoder(ProtocolDefinition definition, EepRegistry? eepRegistry = null)
    {
        // Store protocol rules and EEP registry, then pre-sort packet rules by Priority descending.
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _eepRegistry = eepRegistry ?? EepRegistry.Default;
        // Pre-sort packet rules by Priority descending so more specific rules match before generic fallbacks.
        _orderedPackets = _definition.Packets
            .OrderByDescending(p => p.Priority)
            .ToList();
    }

    /// <summary>
    /// Decodes a <see cref="ProtocolFrame"/> into a <see cref="DecodedProtocolPacket"/> using EEP radio decoding
    /// (if tagged for ERP1/ERP2), JSON <see cref="PacketDefinition"/> rules, or a raw fallback.
    /// </summary>
    /// <remarks>
    /// Always returns a valid <see cref="DecodedProtocolPacket"/> even if no JSON rule matches the frame.
    /// </remarks>
    /// <param name="frame">Parsed wire frame to decode.</param>
    /// <param name="direction">Traffic direction ("RX" for received, "TX" for transmitted).</param>
    /// <returns>The decoded packet with extracted fields and summary.</returns>
    public DecodedProtocolPacket Decode(ProtocolFrame frame, string direction = "RX")
    {
        // Reject null frames immediately.
        ArgumentNullException.ThrowIfNull(frame);

        // Translate the numeric PacketType byte into a readable name (e.g., "RadioErp1").
        string packetTypeName = ResolvePacketTypeName(frame.PacketType);

        // If the loaded profile supports ERP1/ERP2 radio telegrams, reuse the full EEP engine for radio frames.
        if ((_definition.HasTag("erp1") && frame.PacketType == (byte)Esp3PacketType.RadioErp1) ||
            (_definition.HasTag("erp2") && frame.PacketType == (byte)Esp3PacketType.RadioErp2))
        {
            var esp3 = frame.ToEsp3Packet();
            var eep = _eepRegistry.DecodeEsp3(esp3);
            return new DecodedProtocolPacket
            {
                ProtocolId = _definition.Id,
                ProtocolName = _definition.Name,
                PacketDefinitionId = frame.PacketType == (byte)Esp3PacketType.RadioErp2 ? "radio_erp2" : "radio_erp1",
                PacketName = eep.Protocol,
                PacketType = frame.PacketType,
                PacketTypeName = packetTypeName,
                RorgHex = eep.RorgHex,
                RorgName = eep.RorgName,
                ProfileId = eep.ProfileId,
                ProfileTitle = eep.ProfileTitle,
                SenderHex = eep.SenderHex,
                DestinationHex = eep.DestinationHex,
                StatusByte = eep.StatusByte,
                RssiDbm = eep.RssiDbm,
                IsTeachIn = eep.IsTeachIn,
                Summary = eep.Summary,
                // Project each EEP field into a DecodedFieldValue record using LINQ Select.
                Fields = eep.Fields.Select(f => new DecodedFieldValue(f.Name, f.Value, f.Unit, f.NumericValue)).ToList(),
                Frame = frame
            };
        }

        // Try matching against the priority-sorted JSON packet definitions.
        PacketDefinition? matched = FindMatchingPacket(frame, direction);
        if (matched is not null)
            return BuildFromPacketDefinition(matched, frame, packetTypeName);

        // If no packet rule matched, return a generic raw summary showing hex/text payload.
        return BuildFallback(frame, packetTypeName);
    }

    /// <summary>
    /// Evaluates whether <paramref name="frame"/> satisfies every filter in <paramref name="condition"/>.
    /// </summary>
    /// <remarks>
    /// Used both for packet classification and for verifying probe command replies.
    /// </remarks>
    /// <param name="condition">Optional match criteria (null always returns <c>true</c>).</param>
    /// <param name="frame">Frame to test.</param>
    /// <returns><c>true</c> if all specified constraints match.</returns>
    public bool MatchesCondition(PacketMatchCondition? condition, ProtocolFrame frame)
    {
        // Null condition means "match anything".
        if (condition is null)
            return true;

        // Check header packet type byte if constrained.
        if (condition.PacketType.HasValue && condition.PacketType.Value != frame.PacketType)
            return false;

        int dataLen = frame.Data.Length;
        int optLen = frame.OptionalData.Length;

        // Check payload and optional-data length bounds.
        if (condition.MinDataLength.HasValue && dataLen < condition.MinDataLength.Value)
            return false;
        if (condition.MaxDataLength.HasValue && dataLen > condition.MaxDataLength.Value)
            return false;
        if (condition.ExactDataLength.HasValue && dataLen != condition.ExactDataLength.Value)
            return false;
        if (condition.MinOptionalLength.HasValue && optLen < condition.MinOptionalLength.Value)
            return false;
        if (condition.ExactOptionalLength.HasValue && optLen != condition.ExactOptionalLength.Value)
            return false;

        // Check every byte-pattern rule (e.g., command opcode or status bit check).
        foreach (var rule in condition.MatchBytes)
        {
            byte[] source = GetSourceBytes(frame, rule.Source);
            // Negative offsets count backward from the end of the buffer (e.g., -1 is the last byte).
            int idx = rule.Offset < 0 ? source.Length + rule.Offset : rule.Offset;
            byte[] expected = ProtocolDefinitionLoader.ParseHexOrEmpty(rule.ValueHex);
            byte[] mask = ProtocolDefinitionLoader.ParseHexOrEmpty(rule.MaskHex);

            // Fail if the requested slice falls outside the buffer bounds.
            if (idx < 0 || idx + expected.Length > source.Length)
                return false;

            // Compare each byte after applying the optional bitmask ("&" keeps only masked bits).
            for (int i = 0; i < expected.Length; i++)
            {
                byte m = i < mask.Length ? mask[i] : (byte)0xFF;
                if ((source[idx + i] & m) != (expected[i] & m))
                    return false;
            }
        }

        // Check optional regular expression against UTF-8 decoded payload (useful for AT responses).
        if (!string.IsNullOrWhiteSpace(condition.TextRegex))
        {
            string text = Encoding.UTF8.GetString(frame.Data);
            if (!Regex.IsMatch(text, condition.TextRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return false;
        }

        // Every configured constraint passed.
        return true;
    }

    /// <summary>
    /// Extracts key-value metadata strings defined on a <see cref="ProbeStepDefinition"/> from a probe reply frame.
    /// </summary>
    /// <remarks>
    /// Skips fields that are out of bounds or decode to an empty string.
    /// </remarks>
    /// <param name="step">Probe step listing the fields to extract.</param>
    /// <param name="response">Received response frame.</param>
    /// <returns>Case-insensitive dictionary of extracted field names and values.</returns>
    public Dictionary<string, string> ExtractProbeFields(ProbeStepDefinition step, ProtocolFrame response)
    {
        // Guard against null arguments.
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(response);

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Extract each configured field; "out var extracted" receives the decoded field on success.
        foreach (var field in step.ExtractFields)
        {
            if (TryExtractField(field, response, out var extracted) && !string.IsNullOrEmpty(extracted.Value))
                values[field.Name] = extracted.Value;
        }
        return values;
    }

    /// <summary>
    /// Slices bytes from <paramref name="frame"/> according to <paramref name="field"/> and decodes them
    /// into a <see cref="DecodedFieldValue"/> using the requested encoding, bitfield slice, scaling, and lookup table.
    /// </summary>
    /// <remarks>
    /// Supports negative offsets (counting from the end of the source buffer) and sentinel <c>0xFF</c> suppression.
    /// </remarks>
    /// <param name="field">Field extraction rule.</param>
    /// <param name="frame">Frame containing Data, OptionalData, and RawFrame buffers.</param>
    /// <param name="result">Output parameter populated with the decoded field (empty value on failure).</param>
    /// <returns><c>true</c> if the slice was in bounds and decoded; otherwise <c>false</c>.</returns>
    public bool TryExtractField(PacketFieldDefinition field, ProtocolFrame frame, out DecodedFieldValue result)
    {
        result = new DecodedFieldValue(field.Name, string.Empty, field.Unit, null, field.Role);
        byte[] source = GetSourceBytes(frame, field.Source);

        // Resolve negative offsets from the end of the source array and check bounds.
        int offset = field.ByteOffset < 0 ? source.Length + field.ByteOffset : field.ByteOffset;
        if (offset < 0 || offset >= source.Length)
            return false;

        // Calculate how many bytes can be read after skipping EndTrimBytes at the tail.
        int maxAvailable = Math.Max(0, source.Length - offset - field.EndTrimBytes);
        int length = field.ByteLength.HasValue
            ? Math.Min(field.ByteLength.Value, maxAvailable)
            : maxAvailable;

        if (length <= 0)
            return false;

        // AsSpan creates a zero-copy view over source[offset .. offset+length].
        var slice = source.AsSpan(offset, length);
        // Skip sentinel fields filled with 0xFF (commonly meaning "value not available") when requested.
        if (field.IgnoreIfAllFF && IsAllBytes(slice, 0xFF))
            return false;

        string enc = field.Encoding.Trim().ToLowerInvariant();
        double? numeric = null;
        string displayValue;

        // Decode the byte slice according to the JSON field's "encoding" setting.
        switch (enc)
        {
            case "ascii":
            case "utf8":
                displayValue = ExtractString(slice, enc == "utf8");
                break;

            case "version4":
                // Format 4 bytes as dotted firmware/API version "A.B.C.D"; fall back to hex if fewer than 4 bytes.
                displayValue = slice.Length >= 4
                    ? string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}", slice[0], slice[1], slice[2], slice[3])
                    : Convert.ToHexString(slice);
                break;

            case "bool":
            {
                // Extract bitfield/unsigned integer; any non-zero value maps to TrueLabel.
                ulong raw = ExtractBitsOrUnsigned(slice, field.BitOffset, field.BitLength, field.Endianness);
                bool flag = raw != 0;
                numeric = flag ? 1 : 0;
                displayValue = flag ? field.TrueLabel : field.FalseLabel;
                break;
            }

            case "uint":
            {
                // Unsigned integer, optionally translated through a lookup table or formatted with a .NET format string.
                ulong raw = ExtractBitsOrUnsigned(slice, field.BitOffset, field.BitLength, field.Endianness);
                numeric = raw;
                displayValue = !string.IsNullOrWhiteSpace(field.LookupTable)
                    ? (_definition.LookupValue(field.LookupTable, $"0x{raw:X2}")
                       ?? _definition.LookupValue(field.LookupTable, raw.ToString(CultureInfo.InvariantCulture))
                       ?? FormatNumeric(raw, field.Format))
                    : FormatNumeric(raw, field.Format);
                break;
            }

            case "int":
            {
                // Two's-complement signed integer (supports negative numbers).
                long rawSigned = ExtractSigned(slice, field.Endianness);
                numeric = rawSigned;
                displayValue = FormatNumeric(rawSigned, field.Format);
                break;
            }

            case "scaled":
            {
                // Linear conversion: physicalValue = raw * Scale + Offset (default 2 decimal places "F2").
                ulong raw = ExtractBitsOrUnsigned(slice, field.BitOffset, field.BitLength, field.Endianness);
                double scaled = raw * field.Scale + field.Offset;
                numeric = scaled;
                displayValue = FormatNumeric(scaled, string.IsNullOrWhiteSpace(field.Format) ? "F2" : field.Format);
                break;
            }

            case "neg_dbm":
            {
                // EnOcean RSSI convention: 0xFF means unknown; otherwise dBm = -(unsigned byte).
                if (slice[0] == 0xFF)
                    return false;
                int dbm = -slice[0];
                numeric = dbm;
                displayValue = dbm.ToString(CultureInfo.InvariantCulture);
                break;
            }

            case "enum":
            {
                // Enumerated value: try looking up by 0xXX hex, raw hex string, or decimal key; fallback to hex.
                ulong raw = ExtractBitsOrUnsigned(slice, field.BitOffset, field.BitLength, field.Endianness);
                numeric = raw;
                string hexKey = $"0x{raw:X2}";
                displayValue = _definition.LookupValue(field.LookupTable, hexKey)
                    ?? _definition.LookupValue(field.LookupTable, Convert.ToHexString(slice))
                    ?? _definition.LookupValue(field.LookupTable, raw.ToString(CultureInfo.InvariantCulture))
                    ?? hexKey;
                break;
            }

            case "hex":
            default:
            {
                // Raw uppercase hex string, optionally translated via LookupTable.
                string hex = Convert.ToHexString(slice);
                displayValue = !string.IsNullOrWhiteSpace(field.LookupTable)
                    ? (_definition.LookupValue(field.LookupTable, $"0x{hex}")
                       ?? _definition.LookupValue(field.LookupTable, hex)
                       ?? hex)
                    : hex;
                break;
            }
        }

        // Populate output DecodedFieldValue with formatted display text and optional numeric/role metadata.
        result = new DecodedFieldValue(field.Name, displayValue, field.Unit, numeric, field.Role);
        return true;
    }

    /// <summary>
    /// Scans <see cref="_orderedPackets"/> (already sorted by priority) and returns the first definition
    /// matching <paramref name="direction"/> and <see cref="PacketDefinition.Match"/>.
    /// </summary>
    /// <remarks>
    /// Rules with <c>Direction == "Both"</c> match regardless of whether <paramref name="direction"/> is "RX" or "TX".
    /// </remarks>
    /// <param name="frame">Frame to match.</param>
    /// <param name="direction">"RX" or "TX".</param>
    /// <returns>The highest-priority matching <see cref="PacketDefinition"/>, or <c>null</c>.</returns>
    private PacketDefinition? FindMatchingPacket(ProtocolFrame frame, string direction)
    {
        // Evaluate rules from highest priority to lowest and return the first full match.
        foreach (var pkt in _orderedPackets)
        {
            // Skip rules restricted to the opposite traffic direction.
            if (!string.Equals(pkt.Direction, "Both", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(pkt.Direction, direction, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (MatchesCondition(pkt.Match, frame))
                return pkt;
        }
        return null;
    }

    /// <summary>
    /// Extracts all fields defined on <paramref name="def"/>, maps special roles (returncode, sender, rssi, etc.)
    /// onto <see cref="DecodedProtocolPacket"/> properties, and renders the summary string.
    /// </summary>
    /// <remarks>
    /// Falls back to <c>Data[0]</c> for return codes on response frames when no field explicitly has role <c>"returncode"</c>.
    /// </remarks>
    /// <param name="def">Matched packet definition.</param>
    /// <param name="frame">Source frame.</param>
    /// <param name="packetTypeName">Friendly name of <c>frame.PacketType</c>.</param>
    /// <returns>Populated <see cref="DecodedProtocolPacket"/>.</returns>
    private DecodedProtocolPacket BuildFromPacketDefinition(
        PacketDefinition def,
        ProtocolFrame frame,
        string packetTypeName)
    {
        var extractedFields = new List<DecodedFieldValue>(def.Fields.Count);
        // Seed template placeholders available to SummaryTemplate even before fields are extracted.
        var templateMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PacketName"] = def.Name,
            ["PacketType"] = packetTypeName,
            ["DataHex"] = Convert.ToHexString(frame.Data),
            ["OptionalHex"] = Convert.ToHexString(frame.OptionalData),
            ["DataText"] = Encoding.UTF8.GetString(frame.Data).Trim()
        };

        byte? returnCode = null;
        string? returnCodeName = null;
        string senderHex = string.Empty;
        string destHex = "FFFFFFFF";
        // Index "^1" accesses the last element of frame.Data in modern C#.
        byte statusByte = frame.Data.Length > 0 ? frame.Data[^1] : (byte)0;
        int? rssiDbm = null;
        string rorgHex = $"0x{frame.PacketType:X2}";
        string rorgName = packetTypeName;

        // Extract every configured field and route role-tagged values to top-level packet properties.
        foreach (var fieldDef in def.Fields)
        {
            if (!TryExtractField(fieldDef, frame, out var fv))
                continue;

            extractedFields.Add(fv);
            templateMap[fv.Name] = fv.Value;

            switch (fieldDef.Role?.Trim().ToLowerInvariant())
            {
                case "returncode":
                    returnCode = fv.NumericValue.HasValue ? (byte)fv.NumericValue.Value : (byte?)null;
                    returnCodeName = fv.Value;
                    break;
                case "sender":
                    senderHex = fv.Value;
                    break;
                case "destination":
                    destHex = fv.Value;
                    break;
                case "status":
                    if (fv.NumericValue.HasValue)
                        statusByte = (byte)fv.NumericValue.Value;
                    break;
                case "rssi":
                    if (fv.NumericValue.HasValue)
                        rssiDbm = (int)fv.NumericValue.Value;
                    break;
                case "rorg":
                    rorgName = fv.Value;
                    break;
            }
        }

        // For response frames without an explicit "returncode" field, infer return code from Data[0].
        if (frame.IsResponse && returnCode is null && frame.Data.Length > 0)
        {
            returnCode = frame.Data[0];
            returnCodeName = _definition.LookupValue("returnCodes", $"0x{frame.Data[0]:X2}") ?? $"0x{frame.Data[0]:X2}";
        }

        // Render SummaryTemplate; if blank, build a "Name · Field=Value" summary automatically.
        string summary = FormatTemplate(def.SummaryTemplate, templateMap);
        if (string.IsNullOrWhiteSpace(summary))
        {
            summary = extractedFields.Count > 0
                ? $"{def.Name} · {string.Join(" · ", extractedFields.Select(f => string.IsNullOrEmpty(f.Unit) ? $"{f.Name}={f.Value}" : $"{f.Name}={f.Value} {f.Unit}"))}"
                : def.Name;
        }

        return new DecodedProtocolPacket
        {
            ProtocolId = _definition.Id,
            ProtocolName = _definition.Name,
            PacketDefinitionId = def.Id,
            PacketName = def.Name,
            PacketType = frame.PacketType,
            PacketTypeName = packetTypeName,
            ReturnCode = returnCode,
            ReturnCodeName = returnCodeName,
            RorgHex = rorgHex,
            RorgName = rorgName,
            ProfileId = def.Id,
            ProfileTitle = def.Name,
            SenderHex = senderHex,
            DestinationHex = destHex,
            StatusByte = statusByte,
            RssiDbm = rssiDbm,
            Summary = summary,
            Fields = extractedFields,
            Frame = frame
        };
    }

    /// <summary>
    /// Produces a basic decoded packet containing raw hex and printable text when no <see cref="PacketDefinition"/> matched.
    /// </summary>
    /// <remarks>
    /// Uses printable UTF-8 text as the summary in <see cref="ProtocolFramingMode.Delimiter"/> mode when available.
    /// </remarks>
    /// <param name="frame">Unmatched wire frame.</param>
    /// <param name="packetTypeName">Friendly name for <c>frame.PacketType</c>.</param>
    /// <returns>Fallback <see cref="DecodedProtocolPacket"/>.</returns>
    private DecodedProtocolPacket BuildFallback(ProtocolFrame frame, string packetTypeName)
    {
        // Convert primary and optional payloads to uppercase hex strings plus an optional text preview.
        string dataHex = Convert.ToHexString(frame.Data);
        string optHex = Convert.ToHexString(frame.OptionalData);
        string textPreview = _framingTextPreview(frame.Data);

        // For delimiter (text/AT) protocols, prefer the readable text preview as the summary line.
        string summary = _definition.Communication.Framing.Mode == ProtocolFramingMode.Delimiter && !string.IsNullOrEmpty(textPreview)
            ? textPreview
            : (optHex.Length > 0 ? $"{packetTypeName} · Data={dataHex} · Opt={optHex}" : $"{packetTypeName} · Data={dataHex}");

        // Populate standard diagnostic fields so raw packets remain inspectable in the UI.
        var fields = new List<DecodedFieldValue>
        {
            new("PacketType", $"{packetTypeName} (0x{frame.PacketType:X2})", string.Empty),
            new("Data", dataHex, "hex")
        };
        if (optHex.Length > 0)
            fields.Add(new("OptionalData", optHex, "hex"));
        if (!string.IsNullOrEmpty(textPreview))
            fields.Add(new("Text", textPreview, string.Empty));

        return new DecodedProtocolPacket
        {
            ProtocolId = _definition.Id,
            ProtocolName = _definition.Name,
            PacketDefinitionId = "raw",
            PacketName = packetTypeName,
            PacketType = frame.PacketType,
            PacketTypeName = packetTypeName,
            RorgHex = $"0x{frame.PacketType:X2}",
            RorgName = packetTypeName,
            ProfileId = packetTypeName,
            ProfileTitle = _definition.Name,
            Summary = summary,
            Fields = fields,
            Frame = frame
        };
    }

    /// <summary>
    /// Resolves a numeric <paramref name="packetType"/> byte to a human-readable name via the
    /// <c>packetTypes</c> lookup table or <see cref="Esp3PacketType"/> enum (when tagged <c>esp3</c>).
    /// </summary>
    /// <remarks>
    /// Falls back to a formatted <c>"0xXX"</c> hex string when no name mapping exists.
    /// </remarks>
    /// <param name="packetType">Header packet type byte.</param>
    /// <returns>Display name or hex string such as "0x01".</returns>
    private string ResolvePacketTypeName(byte packetType)
    {
        // Try JSON lookup table first, then Esp3PacketType enum for ESP3 profiles, then hex fallback.
        return _definition.LookupValue("packetTypes", $"0x{packetType:X2}")
            ?? (Enum.IsDefined(typeof(Esp3PacketType), packetType) && _definition.HasTag("esp3")
                ? ((Esp3PacketType)packetType).ToString()
                : $"0x{packetType:X2}");
    }

    /// <summary>
    /// Selects which byte array inside <paramref name="frame"/> a rule targets ("optional", "raw", or default "data").
    /// </summary>
    /// <remarks>
    /// Matching is case-insensitive and ignores leading/trailing whitespace.
    /// </remarks>
    /// <param name="frame">Frame owning the buffers.</param>
    /// <param name="source">Source buffer name.</param>
    /// <returns>The selected byte array.</returns>
    private static byte[] GetSourceBytes(ProtocolFrame frame, string source) => source.Trim().ToLowerInvariant() switch
    {
        "optional" => frame.OptionalData,
        "raw" => frame.RawFrame,
        _ => frame.Data
    };

    /// <summary>
    /// Returns <c>true</c> if every byte in <paramref name="slice"/> equals <paramref name="target"/>.
    /// </summary>
    /// <remarks>
    /// Used to detect <c>0xFF</c> sentinel payloads indicating an absent or uninitialized sensor value.
    /// </remarks>
    /// <param name="slice">Byte span to inspect.</param>
    /// <param name="target">Byte value to compare against (e.g., 0xFF).</param>
    /// <returns><c>true</c> if all bytes match <paramref name="target"/>.</returns>
    private static bool IsAllBytes(ReadOnlySpan<byte> slice, byte target)
    {
        // Return false on the first byte that differs from target.
        for (int i = 0; i < slice.Length; i++)
        {
            if (slice[i] != target)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Decodes ASCII or UTF-8 text from <paramref name="slice"/>, stopping before any null (0x00) or 0xFF padding byte.
    /// </summary>
    /// <remarks>
    /// Trims surrounding whitespace from the resulting string.
    /// </remarks>
    /// <param name="slice">Byte slice containing text.</param>
    /// <param name="utf8">True for UTF-8 decoding; false for 7-bit ASCII.</param>
    /// <returns>Trimmed string.</returns>
    private static string ExtractString(ReadOnlySpan<byte> slice, bool utf8)
    {
        int len = 0;
        // Stop at C-style null terminator (0x00) or erased flash padding (0xFF).
        while (len < slice.Length && slice[len] != 0x00 && slice[len] != 0xFF)
            len++;
        return (utf8 ? Encoding.UTF8 : Encoding.ASCII).GetString(slice.Slice(0, len)).Trim();
    }

    /// <summary>
    /// Assembles up to 8 bytes into an unsigned 64-bit integer (<c>ulong</c>) respecting big/little endianness,
    /// then optionally shifts and masks out a specific bitfield.
    /// </summary>
    /// <remarks>
    /// Caps assembly at 8 bytes (64 bits) to fit cleanly within <c>ulong</c>.
    /// </remarks>
    /// <param name="slice">Bytes to read.</param>
    /// <param name="bitOffset">Optional starting bit position (0 = least-significant bit).</param>
    /// <param name="bitLength">Optional number of bits to extract.</param>
    /// <param name="endianness">"little" for least-significant byte first; otherwise big-endian.</param>
    /// <returns>Extracted unsigned integer value.</returns>
    private static ulong ExtractBitsOrUnsigned(ReadOnlySpan<byte> slice, int? bitOffset, int? bitLength, string endianness)
    {
        ulong value = 0;
        bool little = string.Equals(endianness, "little", StringComparison.OrdinalIgnoreCase);
        int count = Math.Min(slice.Length, 8);
        // Combine bytes into a 64-bit integer: shift left by 8 bits per byte and OR in the next byte.
        for (int i = 0; i < count; i++)
        {
            int idx = little ? (count - 1 - i) : i;
            value = (value << 8) | slice[idx];
        }

        // If bit slicing is configured, shift down by BitOffset and keep only BitLength bits with a bitmask.
        if (bitOffset.HasValue || bitLength.HasValue)
        {
            int shift = bitOffset ?? 0;
            int width = Math.Clamp(bitLength ?? (count * 8 - shift), 1, 64);
            // (1UL << width) - 1 creates a mask of 'width' consecutive 1-bits (e.g., width=4 -> 0b1111 = 0xF).
            ulong mask = width == 64 ? ulong.MaxValue : ((1UL << width) - 1UL);
            value = (value >> shift) & mask;
        }

        return value;
    }

    /// <summary>
    /// Reads a two's-complement signed integer of 1..8 bytes and sign-extends its top bit into a 64-bit <c>long</c>.
    /// </summary>
    /// <remarks>
    /// Uses <c>unchecked</c> conversion after manual sign extension to preserve exact two's-complement bit patterns.
    /// </remarks>
    /// <param name="slice">Bytes to interpret as signed two's complement.</param>
    /// <param name="endianness">"little" or "big".</param>
    /// <returns>Signed 64-bit integer value.</returns>
    private static long ExtractSigned(ReadOnlySpan<byte> slice, string endianness)
    {
        ulong u = ExtractBitsOrUnsigned(slice, null, null, endianness);
        int bits = Math.Min(slice.Length, 8) * 8;
        // If the sign bit (highest bit of the N-byte slice) is 1, fill all upper bits up to bit 63 with 1s.
        if (bits < 64 && (u & (1UL << (bits - 1))) != 0)
        {
            ulong signExtend = ulong.MaxValue << bits;
            return unchecked((long)(u | signExtend));
        }
        return unchecked((long)u);
    }

    /// <summary>
    /// Formats a numeric value using <see cref="CultureInfo.InvariantCulture"/> (always uses '.' for decimals).
    /// </summary>
    /// <remarks>
    /// Ensures consistent decimal formatting across all Windows regional locales.
    /// </remarks>
    /// <param name="val">Numeric value to format.</param>
    /// <param name="format">Optional .NET format specifier (e.g., "F2").</param>
    /// <returns>Formatted number string.</returns>
    private static string FormatNumeric(double val, string? format) =>
        string.IsNullOrWhiteSpace(format)
            ? val.ToString(CultureInfo.InvariantCulture)
            : val.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>
    /// Replaces <c>{Key}</c> placeholders inside <paramref name="template"/> with values from <paramref name="values"/>.
    /// </summary>
    /// <remarks>
    /// Unmatched placeholders resolve to empty string, and surrounding whitespace is trimmed.
    /// </remarks>
    /// <param name="template">Template string with curly-brace placeholders.</param>
    /// <param name="values">Lookup dictionary of placeholder names to decoded strings.</param>
    /// <returns>Rendered summary text.</returns>
    private static string FormatTemplate(string? template, IReadOnlyDictionary<string, string> values)
    {
        // Guard clause: empty template produces empty summary.
        if (string.IsNullOrWhiteSpace(template))
            return string.Empty;

        // Regex.Replace calls the lambda for every "{Placeholder}" match and substitutes the dictionary value.
        return Regex.Replace(template, @"\{([A-Za-z0-9_ .-]+)\}", match =>
        {
            string key = match.Groups[1].Value;
            return values.TryGetValue(key, out string? v) ? v : string.Empty;
        }).Trim();
    }

    /// <summary>
    /// Checks if <paramref name="data"/> contains only printable UTF-8 text (plus CR/LF/Tab)
    /// and returns a trimmed preview string, or empty if binary control bytes are present.
    /// </summary>
    /// <remarks>
    /// Prevents garbled control characters from being shown as text summaries for binary packets.
    /// </remarks>
    /// <param name="data">Payload bytes to inspect.</param>
    /// <returns>Printable text preview, or empty string for binary payloads.</returns>
    private static string _framingTextPreview(byte[] data)
    {
        // Empty payload produces an empty text preview.
        if (data.Length == 0) return string.Empty;
        // Reject buffers containing non-printable ASCII control bytes (0x00..0x1F) other than \r, \n, \t.
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (b < 0x20 && b is not ((byte)'\r' or (byte)'\n' or (byte)'\t'))
                return string.Empty;
        }
        return Encoding.UTF8.GetString(data).Trim();
    }
}

