using System.Text.Json.Serialization;
using FTD2XX_NET;

namespace UARTLib.Protocols;

/// <summary>
/// Root JSON-serializable definition describing supported FTDI hardware, UART transport,
/// wire framing, device identification/probing, user-sendable commands, and packet definitions.
/// </summary>
public sealed class ProtocolDefinition
{
    public string SchemaVersion { get; set; } = "1.0";
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = "1.0.0";
    public string Vendor { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = new();

    public HardwareIdentificationDefinition Hardware { get; set; } = new();
    public CommunicationProtocolDefinition Communication { get; set; } = new();
    public Dictionary<string, Dictionary<string, string>> Lookups { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DeviceIdentificationDefinition Identification { get; set; } = new();
    public List<ProtocolCommandDefinition> Commands { get; set; } = new();
    public List<PacketDefinition> Packets { get; set; } = new();
    public List<SubProfileDefinition> SubProfiles { get; set; } = new();

    public bool HasTag(string tag) =>
        !string.IsNullOrWhiteSpace(tag) &&
        Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));

    public ProtocolCommandDefinition? FindCommand(string? commandIdOrName)
    {
        if (string.IsNullOrWhiteSpace(commandIdOrName))
            return null;

        return Commands.FirstOrDefault(c =>
            string.Equals(c.Id, commandIdOrName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Name, commandIdOrName, StringComparison.OrdinalIgnoreCase));
    }

    public string? LookupValue(string? tableName, string? key)
    {
        if (string.IsNullOrWhiteSpace(tableName) || string.IsNullOrWhiteSpace(key))
            return null;

        if (!Lookups.TryGetValue(tableName, out var table))
            return null;

        if (table.TryGetValue(key, out var val))
            return val;

        string normalized = key.Trim().TrimStart('0').ToUpperInvariant();
        foreach (var kv in table)
        {
            if (string.Equals(kv.Key.Trim().ToUpperInvariant(), key.Trim().ToUpperInvariant(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kv.Key.Trim().TrimStart('0').ToUpperInvariant(), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return kv.Value;
            }
        }

        return null;
    }
}

/// <summary>
/// Hardware identification rules consumed by <see cref="DeviceMonitorService"/> and <see cref="FtdiUartManager"/>
/// to determine which FTDI USB dongles and PnP IDs are supported by the loaded protocol.
/// </summary>
public sealed class HardwareIdentificationDefinition
{
    public List<string> VendorIdTokens { get; set; } = new() { "VID_0403" };
    public List<string> ProductIdTokens { get; set; } = new();
    public List<string> SupportedFtdiChips { get; set; } = new();
    public List<string> DescriptionContainsAny { get; set; } = new();
    public List<string> DescriptionExcludes { get; set; } = new();
    public List<string> SerialPrefixes { get; set; } = new();

    public bool IsDeviceIdSupported(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;

        if (VendorIdTokens.Count > 0 &&
            !VendorIdTokens.Any(v => !string.IsNullOrWhiteSpace(v) &&
                                     deviceId.Contains(v, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (ProductIdTokens.Count > 0 &&
            !ProductIdTokens.Any(p => !string.IsNullOrWhiteSpace(p) &&
                                      deviceId.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }

    public bool IsFtdiChipSupported(FTDI.FT_DEVICE deviceType)
    {
        if (deviceType == FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN)
            return false;

        if (SupportedFtdiChips.Count == 0)
            return true;

        string name = deviceType.ToString();
        return SupportedFtdiChips.Any(c =>
            string.Equals(c, "*", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
    }

    public bool MatchesFtdiDevice(FtdiDeviceInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        if (string.IsNullOrWhiteSpace(info.SerialNumber))
            return false;

        if (!IsFtdiChipSupported(info.DeviceType))
            return false;

        if (SerialPrefixes.Count > 0 &&
            !SerialPrefixes.Any(p => !string.IsNullOrWhiteSpace(p) &&
                                     info.SerialNumber.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (DescriptionExcludes.Count > 0 &&
            DescriptionExcludes.Any(ex => !string.IsNullOrWhiteSpace(ex) &&
                                          info.Description.Contains(ex, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (DescriptionContainsAny.Count > 0 &&
            !DescriptionContainsAny.Any(inc => !string.IsNullOrWhiteSpace(inc) &&
                                               info.Description.Contains(inc, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }
}

public sealed class CommunicationProtocolDefinition
{
    public UartTransportDefinition Uart { get; set; } = new();
    public FramingDefinition Framing { get; set; } = new();
}

public sealed class UartTransportDefinition
{
    public uint BaudRate { get; set; } = 57600;
    public byte DataBits { get; set; } = 8;
    public byte StopBits { get; set; } = 1;
    public string Parity { get; set; } = "None";
    public string FlowControl { get; set; } = "None";
    public byte XonChar { get; set; } = 0x11;
    public byte XoffChar { get; set; } = 0x13;
    public byte LatencyMs { get; set; } = 2;
    public uint ReadTimeoutMs { get; set; } = 200;
    public uint WriteTimeoutMs { get; set; } = 200;
    public int ProbeTimeoutMs { get; set; } = 600;
    public int DefaultCommandTimeoutMs { get; set; } = 1000;
    public int ProbeRetries { get; set; } = 2;
    public int PollIntervalMs { get; set; } = 1;

    [JsonIgnore]
    public byte FtdiDataBits => DataBits == 7 ? FTDI.FT_DATA_BITS.FT_BITS_7 : FTDI.FT_DATA_BITS.FT_BITS_8;

    [JsonIgnore]
    public byte FtdiStopBits => StopBits == 2 ? FTDI.FT_STOP_BITS.FT_STOP_BITS_2 : FTDI.FT_STOP_BITS.FT_STOP_BITS_1;

    [JsonIgnore]
    public byte FtdiParity => Parity.Trim().ToUpperInvariant() switch
    {
        "ODD" => FTDI.FT_PARITY.FT_PARITY_ODD,
        "EVEN" => FTDI.FT_PARITY.FT_PARITY_EVEN,
        "MARK" => FTDI.FT_PARITY.FT_PARITY_MARK,
        "SPACE" => FTDI.FT_PARITY.FT_PARITY_SPACE,
        _ => FTDI.FT_PARITY.FT_PARITY_NONE
    };

    [JsonIgnore]
    public ushort FtdiFlowControl => FlowControl.Trim().ToUpperInvariant() switch
    {
        "RTS_CTS" or "RTSCTS" => FTDI.FT_FLOW_CONTROL.FT_FLOW_RTS_CTS,
        "DTR_DSR" or "DTRDSR" => FTDI.FT_FLOW_CONTROL.FT_FLOW_DTR_DSR,
        "XON_XOFF" or "XONXOFF" => FTDI.FT_FLOW_CONTROL.FT_FLOW_XON_XOFF,
        _ => FTDI.FT_FLOW_CONTROL.FT_FLOW_NONE
    };
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProtocolFramingMode
{
    SyncLengthCrc,
    LengthPrefixed,
    Delimiter,
    FixedLength,
    Raw
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProtocolResponseMatchMode
{
    PacketType,
    AnyPacket
}

public sealed class FramingDefinition
{
    public ProtocolFramingMode Mode { get; set; } = ProtocolFramingMode.SyncLengthCrc;
    public string SyncBytesHex { get; set; } = "55";
    public string DelimiterHex { get; set; } = "0D0A";
    public bool StripDelimiter { get; set; } = true;
    public int FixedFrameLength { get; set; }
    public int HeaderLength { get; set; } = 4;
    public FieldSliceDefinition? DataLengthField { get; set; }
    public FieldSliceDefinition? OptionalLengthField { get; set; }
    public FieldSliceDefinition? PacketTypeField { get; set; }
    public ChecksumDefinition? HeaderChecksum { get; set; }
    public ChecksumDefinition? DataChecksum { get; set; }
    public bool RequireNonZeroPayload { get; set; } = true;
    public bool ResyncOnHeaderChecksumError { get; set; } = true;
    public int MaxPayloadLength { get; set; } = 65535;
    public byte? ResponsePacketType { get; set; } = 0x02;
    public ProtocolResponseMatchMode ResponseMatchMode { get; set; } = ProtocolResponseMatchMode.PacketType;
}

public sealed class FieldSliceDefinition
{
    public int Offset { get; set; }
    public int Length { get; set; } = 1;
    public string Endianness { get; set; } = "big";
}

public sealed class ChecksumDefinition
{
    public string Algorithm { get; set; } = "None";
    public string PolynomialHex { get; set; } = "07";
    public string InitHex { get; set; } = "00";
    public string XorOutHex { get; set; } = "00";
    public bool ReflectIn { get; set; }
    public bool ReflectOut { get; set; }
}

public sealed class DeviceIdentificationDefinition
{
    public bool RequireProbeSuccess { get; set; } = true;
    public List<ProbeStepDefinition> Probes { get; set; } = new();
    public Dictionary<string, string> Defaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string AppNameTemplate { get; set; } = "{AppDescription} {Frequency} {Protocol}";
    public List<DeviceFamilyRule> DeviceFamilies { get; set; } = new();
}

public sealed class ProbeStepDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? CommandId { get; set; }
    public byte? PacketType { get; set; }
    public string? DataHex { get; set; }
    public string? OptionalDataHex { get; set; }
    public string? RawFrameHex { get; set; }
    public string? TextCommand { get; set; }
    public bool Required { get; set; }
    public int? Retries { get; set; }
    public int? TimeoutMs { get; set; }
    public PacketMatchCondition? ExpectedResponse { get; set; }
    public List<PacketFieldDefinition> ExtractFields { get; set; } = new();
}

public sealed class DeviceFamilyRule
{
    public string FamilyId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<string> CombinedTextContainsAny { get; set; } = new();
    public List<string> FrequencyContainsAny { get; set; } = new();
    public string? ProtocolEquals { get; set; }
    public List<string> FtdiChipIn { get; set; } = new();
    public bool RequireNonEmptyAppDescription { get; set; }
    public List<string> SupportedProtocols { get; set; } = new();
    public List<string> SupportedCommandCategories { get; set; } = new();
}

public sealed class ProtocolCommandDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "General";
    public string Description { get; set; } = string.Empty;
    public byte PacketType { get; set; }
    public string? CommandCodeHex { get; set; }
    public string? RawTemplateHex { get; set; }
    public string? TextCommand { get; set; }
    public List<CommandParameterDefinition> Parameters { get; set; } = new();
    public string DefaultParametersHex { get; set; } = string.Empty;
    public string DefaultOptionalDataHex { get; set; } = string.Empty;
    public bool AwaitResponse { get; set; } = true;
    public int TimeoutMs { get; set; } = 1000;
    public List<CommandPresetDefinition> Presets { get; set; } = new();
    public List<string> SupportedFamilies { get; set; } = new();
}

public sealed class CommandParameterDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Target { get; set; } = "data";
    public string Type { get; set; } = "hex";
    public int? ByteLength { get; set; }
    public List<int>? AllowedByteLengths { get; set; }
    public string? DefaultValue { get; set; }
    public bool Required { get; set; }
    public Dictionary<string, string>? Options { get; set; }
}

public sealed class CommandPresetDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ParametersHex { get; set; } = string.Empty;
    public string OptionalDataHex { get; set; } = string.Empty;
}

public sealed class PacketDefinition
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Direction { get; set; } = "Both";
    public int Priority { get; set; }
    public PacketMatchCondition Match { get; set; } = new();
    public List<PacketFieldDefinition> Fields { get; set; } = new();
    public string SummaryTemplate { get; set; } = string.Empty;
}

public sealed class PacketMatchCondition
{
    public byte? PacketType { get; set; }
    public int? MinDataLength { get; set; }
    public int? MaxDataLength { get; set; }
    public int? ExactDataLength { get; set; }
    public int? MinOptionalLength { get; set; }
    public int? ExactOptionalLength { get; set; }
    public List<ByteMatchRule> MatchBytes { get; set; } = new();
    public string? TextRegex { get; set; }
}

public sealed class ByteMatchRule
{
    public string Source { get; set; } = "data";
    public int Offset { get; set; }
    public string ValueHex { get; set; } = "00";
    public string? MaskHex { get; set; }
}

public sealed class PacketFieldDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Source { get; set; } = "data";
    public int ByteOffset { get; set; }
    public int? ByteLength { get; set; }
    public int EndTrimBytes { get; set; }
    public int? BitOffset { get; set; }
    public int? BitLength { get; set; }
    public string Encoding { get; set; } = "hex";
    public string Endianness { get; set; } = "big";
    public string? LookupTable { get; set; }
    public double Scale { get; set; } = 1.0;
    public double Offset { get; set; }
    public string? Format { get; set; }
    public string Unit { get; set; } = string.Empty;
    public string? Role { get; set; }
    public string TrueLabel { get; set; } = "True";
    public string FalseLabel { get; set; } = "False";
    public bool IgnoreIfAllFF { get; set; }
}

public sealed class SubProfileDefinition
{
    public string ProfileId { get; set; } = string.Empty;
    public string RorgHex { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string SamplePayloadHex { get; set; } = string.Empty;
    public List<PacketFieldDefinition> Fields { get; set; } = new();
    public string SummaryTemplate { get; set; } = string.Empty;
}

