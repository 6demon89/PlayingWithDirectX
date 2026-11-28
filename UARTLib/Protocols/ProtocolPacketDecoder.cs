using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UARTLib.Protocols;

public sealed record DecodedFieldValue(
    string Name,
    string Value,
    string Unit,
    double? NumericValue = null,
    string? Role = null);

public sealed class DecodedProtocolPacket
{
    public string ProtocolId { get; init; } = string.Empty;
    public string ProtocolName { get; init; } = string.Empty;
    public string PacketDefinitionId { get; init; } = string.Empty;
    public string PacketName { get; init; } = string.Empty;
    public byte PacketType { get; init; }
    public string PacketTypeName { get; init; } = string.Empty;
    public byte? ReturnCode { get; init; }
    public string? ReturnCodeName { get; init; }
    public string RorgHex { get; init; } = string.Empty;
    public string RorgName { get; init; } = string.Empty;
    public string ProfileId { get; init; } = string.Empty;
    public string ProfileTitle { get; init; } = string.Empty;
    public string SenderHex { get; init; } = string.Empty;
    public string DestinationHex { get; init; } = "FFFFFFFF";
    public byte StatusByte { get; init; }
    public int? RssiDbm { get; init; }
    public bool IsTeachIn { get; init; }
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyList<DecodedFieldValue> Fields { get; init; } = Array.Empty<DecodedFieldValue>();
    public required ProtocolFrame Frame { get; init; }
}

/// <summary>
/// Generic packet matcher and field extractor driven by <see cref="ProtocolDefinition"/>.
/// Supports EnOcean EEP sub-decoding when the loaded protocol carries <c>erp1</c>/<c>erp2</c> tags.
/// </summary>
public sealed class ProtocolPacketDecoder
{
    private readonly ProtocolDefinition _definition;
    private readonly EepRegistry _eepRegistry;
    private readonly List<PacketDefinition> _orderedPackets;

    public ProtocolPacketDecoder(ProtocolDefinition definition, EepRegistry? eepRegistry = null)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _eepRegistry = eepRegistry ?? EepRegistry.Default;
        _orderedPackets = _definition.Packets
            .OrderByDescending(p => p.Priority)
            .ToList();
    }

    public DecodedProtocolPacket Decode(ProtocolFrame frame, string direction = "RX")
    {
        ArgumentNullException.ThrowIfNull(frame);

        string packetTypeName = ResolvePacketTypeName(frame.PacketType);

        // If the loaded profile supports ERP1/ERP2 radio telegrams, reuse the full EEP engine for radio frames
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
                Fields = eep.Fields.Select(f => new DecodedFieldValue(f.Name, f.Value, f.Unit, f.NumericValue)).ToList(),
                Frame = frame
            };
        }

        PacketDefinition? matched = FindMatchingPacket(frame, direction);
        if (matched is not null)
            return BuildFromPacketDefinition(matched, frame, packetTypeName);

        return BuildFallback(frame, packetTypeName);
    }

    public bool MatchesCondition(PacketMatchCondition? condition, ProtocolFrame frame)
    {
        if (condition is null)
            return true;

        if (condition.PacketType.HasValue && condition.PacketType.Value != frame.PacketType)
            return false;

        int dataLen = frame.Data.Length;
        int optLen = frame.OptionalData.Length;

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

        foreach (var rule in condition.MatchBytes)
        {
            byte[] source = GetSourceBytes(frame, rule.Source);
            int idx = rule.Offset < 0 ? source.Length + rule.Offset : rule.Offset;
            byte[] expected = ProtocolDefinitionLoader.ParseHexOrEmpty(rule.ValueHex);
            byte[] mask = ProtocolDefinitionLoader.ParseHexOrEmpty(rule.MaskHex);

            if (idx < 0 || idx + expected.Length > source.Length)
                return false;

            for (int i = 0; i < expected.Length; i++)
            {
                byte m = i < mask.Length ? mask[i] : (byte)0xFF;
                if ((source[idx + i] & m) != (expected[i] & m))
                    return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(condition.TextRegex))
        {
            string text = Encoding.UTF8.GetString(frame.Data);
            if (!Regex.IsMatch(text, condition.TextRegex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return false;
        }

        return true;
    }

    public Dictionary<string, string> ExtractProbeFields(ProbeStepDefinition step, ProtocolFrame response)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(response);

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in step.ExtractFields)
        {
            if (TryExtractField(field, response, out var extracted) && !string.IsNullOrEmpty(extracted.Value))
                values[field.Name] = extracted.Value;
        }
        return values;
    }

    public bool TryExtractField(PacketFieldDefinition field, ProtocolFrame frame, out DecodedFieldValue result)
    {
        result = new DecodedFieldValue(field.Name, string.Empty, field.Unit, null, field.Role);
        byte[] source = GetSourceBytes(frame, field.Source);

        int offset = field.ByteOffset < 0 ? source.Length + field.ByteOffset : field.ByteOffset;
        if (offset < 0 || offset >= source.Length)
            return false;

        int maxAvailable = Math.Max(0, source.Length - offset - field.EndTrimBytes);
        int length = field.ByteLength.HasValue
            ? Math.Min(field.ByteLength.Value, maxAvailable)
            : maxAvailable;

        if (length <= 0)
            return false;

        var slice = source.AsSpan(offset, length);
        if (field.IgnoreIfAllFF && IsAllBytes(slice, 0xFF))
            return false;

        string enc = field.Encoding.Trim().ToLowerInvariant();
        double? numeric = null;
        string displayValue;

        switch (enc)
        {
            case "ascii":
            case "utf8":
                displayValue = ExtractString(slice, enc == "utf8");
                break;

            case "version4":
                displayValue = slice.Length >= 4
                    ? string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}", slice[0], slice[1], slice[2], slice[3])
                    : Convert.ToHexString(slice);
                break;

            case "bool":
            {
                ulong raw = ExtractBitsOrUnsigned(slice, field.BitOffset, field.BitLength, field.Endianness);
                bool flag = raw != 0;
                numeric = flag ? 1 : 0;
                displayValue = flag ? field.TrueLabel : field.FalseLabel;
                break;
            }

            case "uint":
            {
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
                long rawSigned = ExtractSigned(slice, field.Endianness);
                numeric = rawSigned;
                displayValue = FormatNumeric(rawSigned, field.Format);
                break;
            }

            case "scaled":
            {
                ulong raw = ExtractBitsOrUnsigned(slice, field.BitOffset, field.BitLength, field.Endianness);
                double scaled = raw * field.Scale + field.Offset;
                numeric = scaled;
                displayValue = FormatNumeric(scaled, string.IsNullOrWhiteSpace(field.Format) ? "F2" : field.Format);
                break;
            }

            case "neg_dbm":
            {
                if (slice[0] == 0xFF)
                    return false;
                int dbm = -slice[0];
                numeric = dbm;
                displayValue = dbm.ToString(CultureInfo.InvariantCulture);
                break;
            }

            case "enum":
            {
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
                string hex = Convert.ToHexString(slice);
                displayValue = !string.IsNullOrWhiteSpace(field.LookupTable)
                    ? (_definition.LookupValue(field.LookupTable, $"0x{hex}")
                       ?? _definition.LookupValue(field.LookupTable, hex)
                       ?? hex)
                    : hex;
                break;
            }
        }

        result = new DecodedFieldValue(field.Name, displayValue, field.Unit, numeric, field.Role);
        return true;
    }

    private PacketDefinition? FindMatchingPacket(ProtocolFrame frame, string direction)
    {
        foreach (var pkt in _orderedPackets)
        {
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

    private DecodedProtocolPacket BuildFromPacketDefinition(
        PacketDefinition def,
        ProtocolFrame frame,
        string packetTypeName)
    {
        var extractedFields = new List<DecodedFieldValue>(def.Fields.Count);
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
        byte statusByte = frame.Data.Length > 0 ? frame.Data[^1] : (byte)0;
        int? rssiDbm = null;
        string rorgHex = $"0x{frame.PacketType:X2}";
        string rorgName = packetTypeName;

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

        if (frame.IsResponse && returnCode is null && frame.Data.Length > 0)
        {
            returnCode = frame.Data[0];
            returnCodeName = _definition.LookupValue("returnCodes", $"0x{frame.Data[0]:X2}") ?? $"0x{frame.Data[0]:X2}";
        }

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

    private DecodedProtocolPacket BuildFallback(ProtocolFrame frame, string packetTypeName)
    {
        string dataHex = Convert.ToHexString(frame.Data);
        string optHex = Convert.ToHexString(frame.OptionalData);
        string textPreview = _framingTextPreview(frame.Data);

        string summary = _definition.Communication.Framing.Mode == ProtocolFramingMode.Delimiter && !string.IsNullOrEmpty(textPreview)
            ? textPreview
            : (optHex.Length > 0 ? $"{packetTypeName} · Data={dataHex} · Opt={optHex}" : $"{packetTypeName} · Data={dataHex}");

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

    private string ResolvePacketTypeName(byte packetType)
    {
        return _definition.LookupValue("packetTypes", $"0x{packetType:X2}")
            ?? (Enum.IsDefined(typeof(Esp3PacketType), packetType) && _definition.HasTag("esp3")
                ? ((Esp3PacketType)packetType).ToString()
                : $"0x{packetType:X2}");
    }

    private static byte[] GetSourceBytes(ProtocolFrame frame, string source) => source.Trim().ToLowerInvariant() switch
    {
        "optional" => frame.OptionalData,
        "raw" => frame.RawFrame,
        _ => frame.Data
    };

    private static bool IsAllBytes(ReadOnlySpan<byte> slice, byte target)
    {
        for (int i = 0; i < slice.Length; i++)
        {
            if (slice[i] != target)
                return false;
        }
        return true;
    }

    private static string ExtractString(ReadOnlySpan<byte> slice, bool utf8)
    {
        int len = 0;
        while (len < slice.Length && slice[len] != 0x00 && slice[len] != 0xFF)
            len++;
        return (utf8 ? Encoding.UTF8 : Encoding.ASCII).GetString(slice.Slice(0, len)).Trim();
    }

    private static ulong ExtractBitsOrUnsigned(ReadOnlySpan<byte> slice, int? bitOffset, int? bitLength, string endianness)
    {
        ulong value = 0;
        bool little = string.Equals(endianness, "little", StringComparison.OrdinalIgnoreCase);
        int count = Math.Min(slice.Length, 8);
        for (int i = 0; i < count; i++)
        {
            int idx = little ? (count - 1 - i) : i;
            value = (value << 8) | slice[idx];
        }

        if (bitOffset.HasValue || bitLength.HasValue)
        {
            int shift = bitOffset ?? 0;
            int width = Math.Clamp(bitLength ?? (count * 8 - shift), 1, 64);
            ulong mask = width == 64 ? ulong.MaxValue : ((1UL << width) - 1UL);
            value = (value >> shift) & mask;
        }

        return value;
    }

    private static long ExtractSigned(ReadOnlySpan<byte> slice, string endianness)
    {
        ulong u = ExtractBitsOrUnsigned(slice, null, null, endianness);
        int bits = Math.Min(slice.Length, 8) * 8;
        if (bits < 64 && (u & (1UL << (bits - 1))) != 0)
        {
            ulong signExtend = ulong.MaxValue << bits;
            return unchecked((long)(u | signExtend));
        }
        return unchecked((long)u);
    }

    private static string FormatNumeric(double val, string? format) =>
        string.IsNullOrWhiteSpace(format)
            ? val.ToString(CultureInfo.InvariantCulture)
            : val.ToString(format, CultureInfo.InvariantCulture);

    private static string FormatTemplate(string? template, IReadOnlyDictionary<string, string> values)
    {
        if (string.IsNullOrWhiteSpace(template))
            return string.Empty;

        return Regex.Replace(template, @"\{([A-Za-z0-9_ .-]+)\}", match =>
        {
            string key = match.Groups[1].Value;
            return values.TryGetValue(key, out string? v) ? v : string.Empty;
        }).Trim();
    }

    private static string _framingTextPreview(byte[] data)
    {
        if (data.Length == 0) return string.Empty;
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (b < 0x20 && b is not ((byte)'\r' or (byte)'\n' or (byte)'\t'))
                return string.Empty;
        }
        return Encoding.UTF8.GetString(data).Trim();
    }
}

