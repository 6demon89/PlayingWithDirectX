// ============================================================================
// File: ProtocolDefinition.cs
// Role: Data-model classes and enums that map 1-to-1 with `.protocol.json` files.
//       Instead of hardcoding a single UART protocol in C#, the application loads
//       JSON files into these objects to describe hardware IDs, UART settings,
//       byte framing, probe commands, sendable commands, and packet decoders.
// ============================================================================

using System.Text.Json.Serialization;
using FTD2XX_NET;

namespace UARTLib.Protocols;

/// <summary>
/// Root JSON-serializable definition describing supported FTDI hardware, UART transport,
/// wire framing, device identification/probing, user-sendable commands, and packet definitions.
/// Declared <c>sealed</c> so other classes cannot inherit from it (a small performance and safety guarantee).
/// </summary>
public sealed class ProtocolDefinition
{
    /// <summary>Version of the protocol JSON schema itself (currently "1.0").</summary>
    public string SchemaVersion { get; set; } = "1.0";
    /// <summary>Unique machine-readable identifier for this protocol profile (e.g., "enocean-dolphin-esp3").</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Human-friendly display name shown in the UI.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Semantic version of this protocol profile.</summary>
    public string Version { get; set; } = "1.0.0";
    /// <summary>Hardware/protocol vendor name.</summary>
    public string Vendor { get; set; } = string.Empty;
    /// <summary>Short summary explaining what devices use this protocol.</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>Capability keywords (e.g., "esp3", "erp1", "erp2") that enable specialized decoder features.</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>Rules specifying which FTDI USB chips/VIDs/PIDs are compatible with this protocol.</summary>
    public HardwareIdentificationDefinition Hardware { get; set; } = new();
    /// <summary>UART serial port parameters and wire framing/checksum rules.</summary>
    public CommunicationProtocolDefinition Communication { get; set; } = new();
    /// <summary>Named key-value translation tables (e.g., mapping hex codes like "0x00" to "RET_OK").</summary>
    public Dictionary<string, Dictionary<string, string>> Lookups { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Startup probe sequence used to verify and classify a newly opened USB dongle.</summary>
    public DeviceIdentificationDefinition Identification { get; set; } = new();
    /// <summary>User-sendable commands defined by the protocol JSON.</summary>
    public List<ProtocolCommandDefinition> Commands { get; set; } = new();
    /// <summary>Incoming/outgoing packet matching and field extraction rules.</summary>
    public List<PacketDefinition> Packets { get; set; } = new();
    /// <summary>Optional sub-profile examples (such as RORG-specific payloads) for documentation or testing.</summary>
    public List<SubProfileDefinition> SubProfiles { get; set; } = new();

    /// <summary>
    /// Checks whether <see cref="Tags"/> contains <paramref name="tag"/> (case-insensitive).
    /// Uses expression-body syntax (<c>=&gt;</c>) as shorthand for a single-return method.
    /// </summary>
    /// <param name="tag">Tag name to look for.</param>
    /// <returns><c>true</c> if the tag is present; otherwise <c>false</c>.</returns>
    public bool HasTag(string tag) =>
        !string.IsNullOrWhiteSpace(tag) &&
        Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Finds a command in <see cref="Commands"/> matching either its <c>Id</c> or <c>Name</c> (case-insensitive).
    /// Returns <c>null</c> (<c>ProtocolCommandDefinition?</c>) if not found.
    /// </summary>
    /// <param name="commandIdOrName">Command ID or display name.</param>
    /// <returns>The matching command definition, or <c>null</c>.</returns>
    public ProtocolCommandDefinition? FindCommand(string? commandIdOrName)
    {
        // Guard clause: blank input cannot match any command.
        if (string.IsNullOrWhiteSpace(commandIdOrName))
            return null;

        // FirstOrDefault returns the first item satisfying the lambda predicate, or null if none match.
        return Commands.FirstOrDefault(c =>
            string.Equals(c.Id, commandIdOrName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Name, commandIdOrName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Looks up a human-readable label in <see cref="Lookups"/> by table name and key,
    /// tolerating case differences and leading zeros (so "0x01" and "0x1" or "1" can still match).
    /// </summary>
    /// <param name="tableName">Name of the lookup table in JSON (e.g., "returnCodes").</param>
    /// <param name="key">Raw code or string key to translate.</param>
    /// <returns>The mapped display string, or <c>null</c> if missing.</returns>
    public string? LookupValue(string? tableName, string? key)
    {
        // Guard clause: require both a table name and a key.
        if (string.IsNullOrWhiteSpace(tableName) || string.IsNullOrWhiteSpace(key))
            return null;

        // TryGetValue retrieves the dictionary without throwing if the table name doesn't exist.
        if (!Lookups.TryGetValue(tableName, out var table))
            return null;

        // Fast exact match (respecting the dictionary's comparer).
        if (table.TryGetValue(key, out var val))
            return val;

        // Fallback scan: strip whitespace and leading '0's so keys like "01" and "1" still match.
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
    /// <summary>USB Vendor ID tokens required in a Windows PnP DeviceID (default "VID_0403" is FTDI).</summary>
    public List<string> VendorIdTokens { get; set; } = new() { "VID_0403" };
    /// <summary>Optional USB Product ID tokens (e.g., "PID_6001"); empty means any PID is accepted.</summary>
    public List<string> ProductIdTokens { get; set; } = new();
    /// <summary>Allowed FTDI chip model enum names (e.g., "FT_DEVICE_232R"); empty or "*" allows all.</summary>
    public List<string> SupportedFtdiChips { get; set; } = new();
    /// <summary>If non-empty, the FTDI USB description must contain at least one of these substrings.</summary>
    public List<string> DescriptionContainsAny { get; set; } = new();
    /// <summary>If the FTDI USB description contains any of these substrings, the device is rejected.</summary>
    public List<string> DescriptionExcludes { get; set; } = new();
    /// <summary>If non-empty, the device serial number must begin with one of these prefixes.</summary>
    public List<string> SerialPrefixes { get; set; } = new();

    /// <summary>
    /// Checks whether a Windows Plug-and-Play (PnP) device ID string satisfies the VID and PID token filters.
    /// </summary>
    /// <param name="deviceId">PnP device ID string (e.g., "USB\\VID_0403&amp;PID_6001\\...").</param>
    /// <returns><c>true</c> if the ID matches configured VID/PID filters.</returns>
    public bool IsDeviceIdSupported(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;

        // If VID filters exist, at least one non-empty VID token must appear in deviceId.
        if (VendorIdTokens.Count > 0 &&
            !VendorIdTokens.Any(v => !string.IsNullOrWhiteSpace(v) &&
                                     deviceId.Contains(v, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // If PID filters exist, at least one non-empty PID token must appear in deviceId.
        if (ProductIdTokens.Count > 0 &&
            !ProductIdTokens.Any(p => !string.IsNullOrWhiteSpace(p) &&
                                      deviceId.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Checks whether the FTDI chip type reported by the D2XX driver is supported by this protocol.
    /// </summary>
    /// <param name="deviceType">Chip enum value from the FTDI driver.</param>
    /// <returns><c>true</c> if supported; <c>false</c> for unknown chips or unlisted models.</returns>
    public bool IsFtdiChipSupported(FTDI.FT_DEVICE deviceType)
    {
        // Unknown chip types cannot be used safely.
        if (deviceType == FTDI.FT_DEVICE.FT_DEVICE_UNKNOWN)
            return false;

        // An empty allowlist means any known FTDI chip is allowed.
        if (SupportedFtdiChips.Count == 0)
            return true;

        string name = deviceType.ToString();
        return SupportedFtdiChips.Any(c =>
            string.Equals(c, "*", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Evaluates all hardware filters (serial number, FTDI chip type, description include/exclude)
    /// against an enumerated <see cref="FtdiDeviceInfo"/> entry.
    /// </summary>
    /// <param name="info">Enumerated FTDI device metadata.</param>
    /// <returns><c>true</c> if the device passes every filter.</returns>
    public bool MatchesFtdiDevice(FtdiDeviceInfo info)
    {
        // Fail fast with ArgumentNullException if a caller passes null.
        ArgumentNullException.ThrowIfNull(info);

        // Require a non-empty serial number so devices can be reopened deterministically.
        if (string.IsNullOrWhiteSpace(info.SerialNumber))
            return false;

        if (!IsFtdiChipSupported(info.DeviceType))
            return false;

        // Check serial-number prefix allowlist if configured.
        if (SerialPrefixes.Count > 0 &&
            !SerialPrefixes.Any(p => !string.IsNullOrWhiteSpace(p) &&
                                     info.SerialNumber.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // Reject if any excluded keyword is present in the USB description.
        if (DescriptionExcludes.Count > 0 &&
            DescriptionExcludes.Any(ex => !string.IsNullOrWhiteSpace(ex) &&
                                          info.Description.Contains(ex, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // If include keywords are specified, require at least one match in the description.
        if (DescriptionContainsAny.Count > 0 &&
            !DescriptionContainsAny.Any(inc => !string.IsNullOrWhiteSpace(inc) &&
                                               info.Description.Contains(inc, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }
}

/// <summary>
/// Groups the physical UART serial parameters and the logical wire framing rules for a protocol.
/// </summary>
public sealed class CommunicationProtocolDefinition
{
    /// <summary>Electrical/serial settings (baud rate, data bits, stop bits, parity, timeouts).</summary>
    public UartTransportDefinition Uart { get; set; } = new();
    /// <summary>Byte-stream framing, length fields, and checksum configuration.</summary>
    public FramingDefinition Framing { get; set; } = new();
}

/// <summary>
/// Serial port (UART) configuration settings plus computed helpers that translate JSON strings
/// into constants expected by the FTDI D2XX driver.
/// </summary>
public sealed class UartTransportDefinition
{
    /// <summary>Symbol rate in bits per second (e.g., 57600 for EnOcean ESP3, 115200 for many AT modems).</summary>
    public uint BaudRate { get; set; } = 57600;
    /// <summary>Number of data bits per serial character (typically 8, or 7).</summary>
    public byte DataBits { get; set; } = 8;
    /// <summary>Number of stop bits after each serial character (1 or 2).</summary>
    public byte StopBits { get; set; } = 1;
    /// <summary>Error-checking bit mode: "None", "Odd", "Even", "Mark", or "Space".</summary>
    public string Parity { get; set; } = "None";
    /// <summary>Flow-control handshake mode: "None", "RTS_CTS", "DTR_DSR", or "XON_XOFF".</summary>
    public string FlowControl { get; set; } = "None";
    /// <summary>Software flow-control XON ("resume") byte when FlowControl is XON_XOFF.</summary>
    public byte XonChar { get; set; } = 0x11;
    /// <summary>Software flow-control XOFF ("pause") byte when FlowControl is XON_XOFF.</summary>
    public byte XoffChar { get; set; } = 0x13;
    /// <summary>FTDI USB receive-buffer flush timer in milliseconds (lower = snappier responses).</summary>
    public byte LatencyMs { get; set; } = 2;
    /// <summary>FTDI driver read timeout in milliseconds.</summary>
    public uint ReadTimeoutMs { get; set; } = 200;
    /// <summary>FTDI driver write timeout in milliseconds.</summary>
    public uint WriteTimeoutMs { get; set; } = 200;
    /// <summary>Default timeout in milliseconds when waiting for a startup probe reply.</summary>
    public int ProbeTimeoutMs { get; set; } = 600;
    /// <summary>Default timeout in milliseconds when waiting for a command reply.</summary>
    public int DefaultCommandTimeoutMs { get; set; } = 1000;
    /// <summary>How many times to retry a probe before considering the device unsupported.</summary>
    public int ProbeRetries { get; set; } = 2;
    /// <summary>Sleep interval in milliseconds between USB RX buffer polls.</summary>
    public int PollIntervalMs { get; set; } = 1;

    /// <summary>
    /// Translates <see cref="DataBits"/> into the FTDI D2XX constant.
    /// <c>[JsonIgnore]</c> tells <c>System.Text.Json</c> not to read or write this computed property in JSON.
    /// </summary>
    [JsonIgnore]
    public byte FtdiDataBits => DataBits == 7 ? FTDI.FT_DATA_BITS.FT_BITS_7 : FTDI.FT_DATA_BITS.FT_BITS_8;

    /// <summary>
    /// Translates <see cref="StopBits"/> into the FTDI D2XX stop-bits constant.
    /// </summary>
    [JsonIgnore]
    public byte FtdiStopBits => StopBits == 2 ? FTDI.FT_STOP_BITS.FT_STOP_BITS_2 : FTDI.FT_STOP_BITS.FT_STOP_BITS_1;

    /// <summary>
    /// Translates the <see cref="Parity"/> text string into the FTDI D2XX parity constant.
    /// </summary>
    [JsonIgnore]
    public byte FtdiParity => Parity.Trim().ToUpperInvariant() switch
    {
        "ODD" => FTDI.FT_PARITY.FT_PARITY_ODD,
        "EVEN" => FTDI.FT_PARITY.FT_PARITY_EVEN,
        "MARK" => FTDI.FT_PARITY.FT_PARITY_MARK,
        "SPACE" => FTDI.FT_PARITY.FT_PARITY_SPACE,
        _ => FTDI.FT_PARITY.FT_PARITY_NONE
    };

    /// <summary>
    /// Translates the <see cref="FlowControl"/> text string into the FTDI D2XX flow-control constant.
    /// </summary>
    [JsonIgnore]
    public ushort FtdiFlowControl => FlowControl.Trim().ToUpperInvariant() switch
    {
        "RTS_CTS" or "RTSCTS" => FTDI.FT_FLOW_CONTROL.FT_FLOW_RTS_CTS,
        "DTR_DSR" or "DTRDSR" => FTDI.FT_FLOW_CONTROL.FT_FLOW_DTR_DSR,
        "XON_XOFF" or "XONXOFF" => FTDI.FT_FLOW_CONTROL.FT_FLOW_XON_XOFF,
        _ => FTDI.FT_FLOW_CONTROL.FT_FLOW_NONE
    };
}

/// <summary>
/// Selects how raw serial bytes are split into discrete frames (packets).
/// <c>[JsonConverter(typeof(JsonStringEnumConverter))]</c> allows JSON files to use readable strings
/// like <c>"SyncLengthCrc"</c> instead of integer enum numbers.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProtocolFramingMode
{
    /// <summary>Frame starts with sync byte(s) (e.g. 0x55), followed by a length/type header, optional header CRC, payload, and data CRC.</summary>
    SyncLengthCrc,
    /// <summary>Frame starts immediately with a header containing payload length (no leading sync byte).</summary>
    LengthPrefixed,
    /// <summary>Text or binary lines terminated by a delimiter sequence such as CR+LF ("0D0A").</summary>
    Delimiter,
    /// <summary>Every frame has the exact same fixed byte count.</summary>
    FixedLength,
    /// <summary>Each incoming USB read chunk is emitted directly as a frame without parsing boundaries.</summary>
    Raw
}

/// <summary>
/// Determines how the sniffer recognizes an incoming frame as a response to a pending command.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProtocolResponseMatchMode
{
    /// <summary>Only frames whose <c>PacketType</c> equals <see cref="FramingDefinition.ResponsePacketType"/> count as responses.</summary>
    PacketType,
    /// <summary>Any parsed frame (common in AT/text protocols without binary packet type IDs) can satisfy a command wait.</summary>
    AnyPacket
}

/// <summary>
/// Describes the wire layout of frames so <see cref="ProtocolFrameCodec"/> and <see cref="ProtocolStreamParser"/>
/// can build outgoing frames and slice incoming byte streams.
/// </summary>
public sealed class FramingDefinition
{
    /// <summary>Overall framing strategy (SyncLengthCrc, LengthPrefixed, Delimiter, FixedLength, or Raw).</summary>
    public ProtocolFramingMode Mode { get; set; } = ProtocolFramingMode.SyncLengthCrc;
    /// <summary>Hex string of sync byte(s) marking the start of a frame (e.g. "55").</summary>
    public string SyncBytesHex { get; set; } = "55";
    /// <summary>Hex string of line/frame terminator bytes for Delimiter mode (e.g. "0D0A" for CR+LF).</summary>
    public string DelimiterHex { get; set; } = "0D0A";
    /// <summary>When <c>true</c>, delimiter bytes are removed from <c>ProtocolFrame.Data</c>.</summary>
    public bool StripDelimiter { get; set; } = true;
    /// <summary>Exact frame byte count used when <see cref="Mode"/> is <see cref="ProtocolFramingMode.FixedLength"/>.</summary>
    public int FixedFrameLength { get; set; }
    /// <summary>Byte length of the header section (after sync bytes and before header checksum).</summary>
    public int HeaderLength { get; set; } = 4;
    /// <summary>Slice inside the header storing the main payload length.</summary>
    public FieldSliceDefinition? DataLengthField { get; set; }
    /// <summary>Optional slice inside the header storing the secondary/optional payload length.</summary>
    public FieldSliceDefinition? OptionalLengthField { get; set; }
    /// <summary>Optional slice inside the header storing the packet type byte.</summary>
    public FieldSliceDefinition? PacketTypeField { get; set; }
    /// <summary>Checksum protecting the header bytes (optional).</summary>
    public ChecksumDefinition? HeaderChecksum { get; set; }
    /// <summary>Checksum protecting the payload bytes (optional).</summary>
    public ChecksumDefinition? DataChecksum { get; set; }
    /// <summary>When <c>true</c>, rejects frames where both Data and OptionalData are 0 bytes.</summary>
    public bool RequireNonZeroPayload { get; set; } = true;
    /// <summary>When <c>true</c>, replays failed header bytes back into the parser queue to find a later sync byte.</summary>
    public bool ResyncOnHeaderChecksumError { get; set; } = true;
    /// <summary>Safety cap on total payload bytes to prevent malformed headers from allocating huge buffers.</summary>
    public int MaxPayloadLength { get; set; } = 65535;
    /// <summary>Packet type byte value identifying command responses (e.g., 0x02 in EnOcean ESP3).</summary>
    public byte? ResponsePacketType { get; set; } = 0x02;
    /// <summary>Strategy for identifying response frames (by PacketType or AnyPacket).</summary>
    public ProtocolResponseMatchMode ResponseMatchMode { get; set; } = ProtocolResponseMatchMode.PacketType;
}

/// <summary>
/// Locates an integer field inside a frame header by byte offset, byte length, and endianness (byte order).
/// </summary>
public sealed class FieldSliceDefinition
{
    /// <summary>Zero-based byte offset from the start of the header.</summary>
    public int Offset { get; set; }
    /// <summary>Number of bytes occupied by the integer field (e.g., 1 or 2).</summary>
    public int Length { get; set; } = 1;
    /// <summary>Byte order: "big" (most-significant byte first, network order) or "little" (least-significant byte first).</summary>
    public string Endianness { get; set; } = "big";
}

/// <summary>
/// Parameters configuring a checksum/CRC calculation in <see cref="ChecksumEngine"/>.
/// </summary>
public sealed class ChecksumDefinition
{
    /// <summary>Algorithm identifier: "None", "CRC8", "XOR8", "Sum8", "CRC16Modbus", or "CRC16CCITT".</summary>
    public string Algorithm { get; set; } = "None";
    /// <summary>Hexadecimal generator polynomial (for CRC algorithms).</summary>
    public string PolynomialHex { get; set; } = "07";
    /// <summary>Hexadecimal initial seed value.</summary>
    public string InitHex { get; set; } = "00";
    /// <summary>Hexadecimal final XOR mask applied to the finished checksum.</summary>
    public string XorOutHex { get; set; } = "00";
    /// <summary>If <c>true</c>, input bytes have their bit order reversed before entering the CRC.</summary>
    public bool ReflectIn { get; set; }
    /// <summary>If <c>true</c>, the final CRC register has its bit order reversed before XorOut.</summary>
    public bool ReflectOut { get; set; }
}

/// <summary>
/// Defines how a connected serial device is probed, verified, named, and classified into a device family.
/// </summary>
public sealed class DeviceIdentificationDefinition
{
    /// <summary>If <c>true</c>, any probe marked <c>Required</c> must succeed or the device is rejected.</summary>
    public bool RequireProbeSuccess { get; set; } = true;
    /// <summary>Ordered list of probe commands sent when opening the port.</summary>
    public List<ProbeStepDefinition> Probes { get; set; } = new();
    /// <summary>Fallback metadata key-value pairs applied if a probe did not extract a value.</summary>
    public Dictionary<string, string> Defaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Placeholder template (e.g., "{AppDescription} {Frequency} {Protocol}") used to build <c>AppName</c>.</summary>
    public string AppNameTemplate { get; set; } = "{AppDescription} {Frequency} {Protocol}";
    /// <summary>Classification rules checked in order to map extracted metadata to a device family.</summary>
    public List<DeviceFamilyRule> DeviceFamilies { get; set; } = new();
}

/// <summary>
/// A single request/response step executed during device identification probing.
/// </summary>
public sealed class ProbeStepDefinition
{
    /// <summary>Unique identifier for this probe step.</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Human-readable description of what this probe queries.</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>Optional ID of a command in <see cref="ProtocolDefinition.Commands"/> to send as the probe.</summary>
    public string? CommandId { get; set; }
    /// <summary>Optional explicit packet type byte if building a framed binary probe directly.</summary>
    public byte? PacketType { get; set; }
    /// <summary>Optional hex payload bytes for direct framed probes.</summary>
    public string? DataHex { get; set; }
    /// <summary>Optional hex secondary payload bytes for direct framed probes.</summary>
    public string? OptionalDataHex { get; set; }
    /// <summary>Optional complete pre-encoded frame in hex, sent verbatim without extra framing.</summary>
    public string? RawFrameHex { get; set; }
    /// <summary>Optional plain-text command (e.g., "ATI") for delimiter-based protocols.</summary>
    public string? TextCommand { get; set; }
    /// <summary>When <c>true</c>, failing this probe aborts device acceptance (if <c>RequireProbeSuccess</c> is enabled).</summary>
    public bool Required { get; set; }
    /// <summary>Optional per-probe retry override; falls back to UART/options defaults when null.</summary>
    public int? Retries { get; set; }
    /// <summary>Optional per-probe timeout override in milliseconds.</summary>
    public int? TimeoutMs { get; set; }
    /// <summary>Optional match criteria validating that the reply frame is the expected response.</summary>
    public PacketMatchCondition? ExpectedResponse { get; set; }
    /// <summary>List of metadata fields to slice out of the probe's response frame.</summary>
    public List<PacketFieldDefinition> ExtractFields { get; set; } = new();
}

/// <summary>
/// Rule matching extracted device metadata and FTDI details to a named device family.
/// </summary>
public sealed class DeviceFamilyRule
{
    /// <summary>Family identifier (can match an <see cref="EnOceanDeviceFamily"/> enum name).</summary>
    public string FamilyId { get; set; } = string.Empty;
    /// <summary>Human-friendly family label.</summary>
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>Description of this device family.</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>Any substring that must appear in the combined AppDescription + FtdiDescription text.</summary>
    public List<string> CombinedTextContainsAny { get; set; } = new();
    /// <summary>Any substring that must appear in the extracted radio frequency string.</summary>
    public List<string> FrequencyContainsAny { get; set; } = new();
    /// <summary>Exact protocol string match required (case-insensitive).</summary>
    public string? ProtocolEquals { get; set; }
    /// <summary>Allowed FTDI chip types for this family.</summary>
    public List<string> FtdiChipIn { get; set; } = new();
    /// <summary>If <c>true</c>, the device must have a non-empty <c>AppDescription</c> to match.</summary>
    public bool RequireNonEmptyAppDescription { get; set; }
    /// <summary>Communication protocols supported by devices in this family.</summary>
    public List<string> SupportedProtocols { get; set; } = new();
    /// <summary>UI command categories applicable to devices in this family.</summary>
    public List<string> SupportedCommandCategories { get; set; } = new();
}

/// <summary>
/// Describes a command the user or application can send to the connected serial device.
/// </summary>
public sealed class ProtocolCommandDefinition
{
    /// <summary>Unique command identifier (e.g., "co_rd_version").</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Human-readable command title.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Grouping category for UI organization.</summary>
    public string Category { get; set; } = "General";
    /// <summary>Explanation of what the command does.</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>Packet type byte used when framing this command.</summary>
    public byte PacketType { get; set; }
    /// <summary>Hex command opcode placed at the start of the payload.</summary>
    public string? CommandCodeHex { get; set; }
    /// <summary>Optional pre-built raw wire bytes in hex (bypasses framing when set).</summary>
    public string? RawTemplateHex { get; set; }
    /// <summary>Optional ASCII/UTF-8 text command (used by text/AT protocols).</summary>
    public string? TextCommand { get; set; }
    /// <summary>Structured input parameters accepted by this command.</summary>
    public List<CommandParameterDefinition> Parameters { get; set; } = new();
    /// <summary>Default parameter bytes in hex when the caller does not pass custom parameters.</summary>
    public string DefaultParametersHex { get; set; } = string.Empty;
    /// <summary>Default optional data bytes in hex when the caller does not pass custom optional data.</summary>
    public string DefaultOptionalDataHex { get; set; } = string.Empty;
    /// <summary>Whether sending this command normally waits for a reply frame.</summary>
    public bool AwaitResponse { get; set; } = true;
    /// <summary>Command-specific response timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 1000;
    /// <summary>Predefined parameter combinations exposed as quick presets in the UI.</summary>
    public List<CommandPresetDefinition> Presets { get; set; } = new();
    /// <summary>Device family IDs permitted to execute this command (empty means all).</summary>
    public List<string> SupportedFamilies { get; set; } = new();
}

/// <summary>
/// Metadata describing one parameter of a <see cref="ProtocolCommandDefinition"/>.
/// </summary>
public sealed class CommandParameterDefinition
{
    /// <summary>Parameter name shown in UI forms.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Help text explaining valid values.</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>Where the parameter bytes go ("data" or "optional").</summary>
    public string Target { get; set; } = "data";
    /// <summary>Input type hint ("hex", "uint", "enum", "text", etc.).</summary>
    public string Type { get; set; } = "hex";
    /// <summary>Expected fixed byte length if applicable.</summary>
    public int? ByteLength { get; set; }
    /// <summary>List of permitted byte lengths if multiple sizes are valid.</summary>
    public List<int>? AllowedByteLengths { get; set; }
    /// <summary>Optional default value string.</summary>
    public string? DefaultValue { get; set; }
    /// <summary>Whether the parameter must be supplied by the user.</summary>
    public bool Required { get; set; }
    /// <summary>Optional dropdown choices mapping label/key to value.</summary>
    public Dictionary<string, string>? Options { get; set; }
}

/// <summary>
/// Named preset supplying pre-filled hex arguments for a <see cref="ProtocolCommandDefinition"/>.
/// </summary>
public sealed class CommandPresetDefinition
{
    /// <summary>Preset display name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Short explanation of what the preset configures.</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>Hex parameter bytes for this preset.</summary>
    public string ParametersHex { get; set; } = string.Empty;
    /// <summary>Hex optional data bytes for this preset.</summary>
    public string OptionalDataHex { get; set; } = string.Empty;
}

/// <summary>
/// Declarative rule describing how to recognize a specific packet type and extract its fields.
/// </summary>
public sealed class PacketDefinition
{
    /// <summary>Unique packet definition ID.</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>Human-readable packet name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Description of when this packet occurs.</summary>
    public string Description { get; set; } = string.Empty;
    /// <summary>Traffic direction filter: "RX", "TX", or "Both".</summary>
    public string Direction { get; set; } = "Both";
    /// <summary>Matching precedence (higher priority definitions are tested first).</summary>
    public int Priority { get; set; }
    /// <summary>Conditions a frame must satisfy to be classified as this packet.</summary>
    public PacketMatchCondition Match { get; set; } = new();
    /// <summary>Fields to extract from matching frames.</summary>
    public List<PacketFieldDefinition> Fields { get; set; } = new();
    /// <summary>Template string (using <c>{FieldName}</c> placeholders) to format a one-line summary.</summary>
    public string SummaryTemplate { get; set; } = string.Empty;
}

/// <summary>
/// Conditions checked against a <see cref="ProtocolFrame"/> to decide if it matches a packet or probe response.
/// </summary>
public sealed class PacketMatchCondition
{
    /// <summary>Required header <c>PacketType</c> byte, or null to match any type.</summary>
    public byte? PacketType { get; set; }
    /// <summary>Minimum allowed <c>Data.Length</c>.</summary>
    public int? MinDataLength { get; set; }
    /// <summary>Maximum allowed <c>Data.Length</c>.</summary>
    public int? MaxDataLength { get; set; }
    /// <summary>Exact required <c>Data.Length</c>.</summary>
    public int? ExactDataLength { get; set; }
    /// <summary>Minimum allowed <c>OptionalData.Length</c>.</summary>
    public int? MinOptionalLength { get; set; }
    /// <summary>Exact required <c>OptionalData.Length</c>.</summary>
    public int? ExactOptionalLength { get; set; }
    /// <summary>Byte-pattern checks at specific offsets (with optional bitmasks).</summary>
    public List<ByteMatchRule> MatchBytes { get; set; } = new();
    /// <summary>Optional regular expression matched against UTF-8 decoded <c>Data</c>.</summary>
    public string? TextRegex { get; set; }
}

/// <summary>
/// Checks whether bytes at a specific offset match an expected hex pattern (optionally masked by bits).
/// </summary>
public sealed class ByteMatchRule
{
    /// <summary>Byte buffer to inspect: "data", "optional", or "raw".</summary>
    public string Source { get; set; } = "data";
    /// <summary>Byte index (negative values count backward from the end of the buffer).</summary>
    public int Offset { get; set; }
    /// <summary>Expected byte sequence in hex.</summary>
    public string ValueHex { get; set; } = "00";
    /// <summary>Optional bitmask in hex (1 bits are compared, 0 bits are ignored; defaults to 0xFF per byte).</summary>
    public string? MaskHex { get; set; }
}

/// <summary>
/// Describes how to slice, decode, scale, and format a single field from a packet buffer.
/// </summary>
public sealed class PacketFieldDefinition
{
    /// <summary>Field name used in decoded output and summary templates.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Source buffer: "data", "optional", or "raw".</summary>
    public string Source { get; set; } = "data";
    /// <summary>Starting byte offset (negative values index from the end of the buffer).</summary>
    public int ByteOffset { get; set; }
    /// <summary>Number of bytes to read (null reads until the end minus <see cref="EndTrimBytes"/>).</summary>
    public int? ByteLength { get; set; }
    /// <summary>Number of trailing bytes to exclude when <see cref="ByteLength"/> is omitted.</summary>
    public int EndTrimBytes { get; set; }
    /// <summary>Optional bit offset inside the sliced integer (0 = least-significant bit).</summary>
    public int? BitOffset { get; set; }
    /// <summary>Optional bit width to mask out after shifting by <see cref="BitOffset"/>.</summary>
    public int? BitLength { get; set; }
    /// <summary>Decoder type: "hex", "ascii", "utf8", "version4", "bool", "uint", "int", "scaled", "neg_dbm", or "enum".</summary>
    public string Encoding { get; set; } = "hex";
    /// <summary>Multi-byte order: "big" or "little".</summary>
    public string Endianness { get; set; } = "big";
    /// <summary>Optional lookup table name in <see cref="ProtocolDefinition.Lookups"/>.</summary>
    public string? LookupTable { get; set; }
    /// <summary>Multiplier applied when <see cref="Encoding"/> is "scaled".</summary>
    public double Scale { get; set; } = 1.0;
    /// <summary>Additive offset applied after <see cref="Scale"/> when <see cref="Encoding"/> is "scaled".</summary>
    public double Offset { get; set; }
    /// <summary>.NET numeric format string (e.g., "F2", "X4").</summary>
    public string? Format { get; set; }
    /// <summary>Engineering unit string (e.g., "dBm", "°C", "V").</summary>
    public string Unit { get; set; } = string.Empty;
    /// <summary>Semantic role hint ("returncode", "sender", "destination", "status", "rssi", "rorg").</summary>
    public string? Role { get; set; }
    /// <summary>Display text when a "bool" field is non-zero.</summary>
    public string TrueLabel { get; set; } = "True";
    /// <summary>Display text when a "bool" field is zero.</summary>
    public string FalseLabel { get; set; } = "False";
    /// <summary>If <c>true</c>, skips emitting the field when every byte in the slice equals 0xFF (sentinel for "not present").</summary>
    public bool IgnoreIfAllFF { get; set; }
}

/// <summary>
/// Sub-profile definition (e.g., an EnOcean Equipment Profile) associating a RORG byte and sample payload with fields.
/// </summary>
public sealed class SubProfileDefinition
{
    /// <summary>Sub-profile identifier (e.g., "A5-02-05").</summary>
    public string ProfileId { get; set; } = string.Empty;
    /// <summary>RORG (radio telegram organization) byte in hex.</summary>
    public string RorgHex { get; set; } = string.Empty;
    /// <summary>Human-readable sub-profile title.</summary>
    public string Title { get; set; } = string.Empty;
    /// <summary>Example payload hex bytes for documentation or testing.</summary>
    public string SamplePayloadHex { get; set; } = string.Empty;
    /// <summary>Field extraction rules for this sub-profile.</summary>
    public List<PacketFieldDefinition> Fields { get; set; } = new();
    /// <summary>One-line summary template for decoded sub-profile frames.</summary>
    public string SummaryTemplate { get; set; } = string.Empty;
}

