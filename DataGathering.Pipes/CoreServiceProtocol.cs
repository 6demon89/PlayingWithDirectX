// ============================================================================
// File: CoreServiceProtocol.cs
// Role: Defines the JSON protocol contract — action names, unified envelope,
//       DTOs (Data Transfer Objects), and JSON serialization helpers.
//
// How Named Pipes IPC works in this solution:
//   DataGathering.CoreService (background service) and DataGathering.WPF
//   (desktop UI) are separate programs that exchange plain UTF-8 text over a
//   Windows Named Pipe. To pass structured commands, hardware packets, and
//   status snapshots through that text tunnel, both sides wrap every message
//   in a "JSON envelope" (PipeEnvelope) containing an Action name, an optional
//   CorrelationId (to match each request with its reply), and a Payload object
//   holding one of the DTO classes defined below.
// ============================================================================

using System.Text.Json;
using System.Text.Json.Serialization;

namespace DataGathering.Pipes;

/// <summary>
/// Central catalog of action-name string constants used inside <see cref="PipeEnvelope.Action"/>
/// for communicating between <c>DataGathering.WPF</c> and <c>DataGathering.CoreService</c>.
/// A <c>static class</c> serves purely as a container for shared constants and cannot be instantiated.
/// </summary>
public static class PipeActions
{
    /// <summary>
    /// Wildcard serial number ("*") meaning "subscribe/unsubscribe across all dongles".
    /// </summary>
    public const string AllDonglesWildcard = "*";

    // Request / Response actions (WPF -> CoreService -> WPF)
    /// <summary>Lightweight health-check action verifying CoreService is reachable.</summary>
    public const string Ping = "ping";

    /// <summary>Fetches overall CoreService status, counts, and sync state.</summary>
    public const string GetStatus = "get_status";

    /// <summary>Lists all currently known USB dongles and their connection/streaming status.</summary>
    public const string GetDevices = "get_devices";

    /// <summary>Triggers CoreService to scan USB/FTDI ports for newly attached dongles.</summary>
    public const string ScanDevices = "scan_devices";

    /// <summary>Connects to a specific dongle by serial number.</summary>
    public const string ConnectDevice = "connect_device";

    /// <summary>Disconnects a specific dongle by serial number.</summary>
    public const string DisconnectDevice = "disconnect_device";

    /// <summary>Starts live packet streaming on a specific dongle.</summary>
    public const string StartDevice = "start_device";

    /// <summary>Stops live packet streaming on a specific dongle.</summary>
    public const string StopDevice = "stop_device";

    /// <summary>Subscribes this pipe client to live push events for selected dongles.</summary>
    public const string Subscribe = "subscribe";

    /// <summary>Unsubscribes this pipe client from live push events for selected dongles.</summary>
    public const string Unsubscribe = "unsubscribe";

    /// <summary>Sends a raw or structured ESP3 (EnOcean Serial Protocol 3) packet through a dongle.</summary>
    public const string SendEsp3 = "send_esp3";

    /// <summary>Sends an ESP3 Common Command (e.g., read ID, write Base ID) to a dongle.</summary>
    public const string SendCommonCommand = "send_common_command";

    /// <summary>Sends an EnOcean Radio ERP1 telegram through a dongle.</summary>
    public const string SendRadioErp1 = "send_radio_erp1";

    /// <summary>Sends an EnOcean Radio ERP2 telegram through a dongle.</summary>
    public const string SendRadioErp2 = "send_radio_erp2";

    /// <summary>Sends a custom protocol-profile command (JSON/text/binary) through a dongle.</summary>
    public const string SendProtocolCommand = "send_protocol_command";

    /// <summary>Requests the currently active protocol profile metadata.</summary>
    public const string GetActiveProtocol = "get_active_protocol";

    /// <summary>Lists all available protocol profiles discovered by CoreService.</summary>
    public const string ListProtocols = "list_protocols";

    /// <summary>Loads or activates a protocol profile from a file path or JSON string.</summary>
    public const string LoadProtocol = "load_protocol";

    /// <summary>Queries persisted UART records stored in CoreService's database.</summary>
    public const string GetStoredUartData = "get_stored_uart_data";

    /// <summary>Queries persisted Bluetooth Low Energy (BLE) advertisement records.</summary>
    public const string GetStoredBleData = "get_stored_ble_data";

    /// <summary>Fetches the current status of the Android LAN sync server.</summary>
    public const string GetSyncStatus = "get_sync_status";

    // Unsolicited Push Events (CoreService -> Subscribed WPF clients)
    /// <summary>Push event fired when a dongle receives a radio/serial packet.</summary>
    public const string Esp3PacketReceived = "event.esp3_received";

    /// <summary>Push event fired when CoreService transmits a packet through a dongle.</summary>
    public const string Esp3PacketSent = "event.esp3_sent";

    /// <summary>Push event carrying raw hex UART bytes when raw streaming is subscribed.</summary>
    public const string RawDataReceived = "event.raw_received";

    /// <summary>Push event carrying a batch of newly received BLE advertisements.</summary>
    public const string BleAdvertisementsReceived = "event.ble_received";

    /// <summary>Push event notifying clients that a dongle connected.</summary>
    public const string DeviceConnected = "event.device_connected";

    /// <summary>Push event notifying clients that a dongle disconnected.</summary>
    public const string DeviceDisconnected = "event.device_disconnected";

    /// <summary>Push event notifying clients that a dongle's status or counters changed.</summary>
    public const string DeviceStatusChanged = "event.device_status_changed";

    /// <summary>Push event notifying clients of an error on a specific dongle.</summary>
    public const string DeviceError = "event.device_error";

    /// <summary>Push event notifying clients that Android sync status updated.</summary>
    public const string AndroidSyncUpdated = "event.android_sync_updated";

    /// <summary>Push event notifying clients that the active protocol profile changed.</summary>
    public const string ProtocolChanged = "event.protocol_changed";
}

/// <summary>
/// Unified JSON message envelope used for every request, response, and streaming push event
/// traveling over the Named Pipe.
/// <c>sealed</c> prevents other classes from inheriting from this type.
/// </summary>
public sealed class PipeEnvelope
{
    /// <summary>Gets or sets the action name (one of the constants in <see cref="PipeActions"/>).</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the unique request ID used to pair a response back to the exact
    /// request awaiting it, or <c>null</c> for unsolicited push events.
    /// </summary>
    public string? CorrelationId { get; set; }

    /// <summary>Gets or sets the optional target/source dongle serial number associated with this message.</summary>
    public string? SerialNumber { get; set; }

    /// <summary>Gets or sets whether the requested operation succeeded (<c>true</c> by default).</summary>
    public bool Success { get; set; } = true;

    /// <summary>Gets or sets an error description when <see cref="Success"/> is <c>false</c> (or on error events).</summary>
    public string? Error { get; set; }

    /// <summary>
    /// Gets or sets the embedded JSON payload (<see cref="JsonElement"/>?) so the outer envelope
    /// can be parsed first before deserializing the inner DTO for the specific <see cref="Action"/>.
    /// </summary>
    public JsonElement? Payload { get; set; }

    /// <summary>Gets or sets the UTC timestamp when this envelope was created.</summary>
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Gets whether this envelope represents an unsolicited push event (actions starting with <c>"event."</c>)
    /// rather than a request/response message. Uses an expression-bodied property (<c>=&gt;</c>).
    /// </summary>
    public bool IsEvent => Action.StartsWith("event.", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Data Transfer Object (DTO — a plain data container with no business logic) describing
/// one USB/FTDI hardware dongle, its firmware/chip details, and live traffic counters.
/// </summary>
public sealed class DongleInfoDto
{
    /// <summary>Gets or sets the hardware serial number uniquely identifying this dongle.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ID of the protocol profile bound to this dongle.</summary>
    public string ProtocolId { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable name of the protocol profile bound to this dongle.</summary>
    public string ProtocolName { get; set; } = string.Empty;

    /// <summary>Gets or sets the firmware application name reported by the dongle.</summary>
    public string AppName { get; set; } = string.Empty;

    /// <summary>Gets or sets the firmware application description reported by the dongle.</summary>
    public string AppDescription { get; set; } = string.Empty;

    /// <summary>Gets or sets the dongle's firmware version string.</summary>
    public string AppVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the dongle's ESP3/protocol API version string.</summary>
    public string ApiVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the chip ID/version string reported by the hardware.</summary>
    public string ChipVersion { get; set; } = string.Empty;

    /// <summary>Gets or sets the unique EnOcean Chip ID (EurID) in hexadecimal.</summary>
    public string EurID { get; set; } = string.Empty;

    /// <summary>Gets or sets the dongle's programmable Base ID in hexadecimal.</summary>
    public string BaseId { get; set; } = string.Empty;

    /// <summary>Gets or sets how many Base ID write cycles remain on the chip, or <c>null</c> if unknown.</summary>
    public byte? RemainingBaseIdWrites { get; set; }

    /// <summary>Gets or sets the radio frequency band (e.g., 868 MHz, 902 MHz).</summary>
    public string Frequency { get; set; } = string.Empty;

    /// <summary>Gets or sets the active communication protocol label (e.g., ESP3).</summary>
    public string Protocol { get; set; } = string.Empty;

    /// <summary>Gets or sets the hardware device family classification.</summary>
    public string DeviceFamily { get; set; } = string.Empty;

    /// <summary>Gets or sets the FTDI USB chip type string (e.g., FT232R).</summary>
    public string FtdiDeviceType { get; set; } = string.Empty;

    /// <summary>Gets or sets the FTDI USB device description string.</summary>
    public string FtdiDescription { get; set; } = string.Empty;

    /// <summary>Gets or sets the list of protocol IDs supported by this dongle.</summary>
    public string[] SupportedProtocols { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets extra key-value hardware metadata reported by the driver or profile.</summary>
    public Dictionary<string, string> Metadata { get; set; } = new();

    /// <summary>Gets or sets whether the serial/FTDI port to this dongle is currently open.</summary>
    public bool IsConnected { get; set; }

    /// <summary>Gets or sets whether this dongle is actively streaming incoming packets.</summary>
    public bool IsStreaming { get; set; }

    /// <summary>Gets or sets total packets received from this dongle.</summary>
    public long RxPacketCount { get; set; }

    /// <summary>Gets or sets total packets transmitted to this dongle.</summary>
    public long TxPacketCount { get; set; }

    /// <summary>Gets or sets total raw bytes received from this dongle.</summary>
    public long RxByteCount { get; set; }

    /// <summary>Gets or sets total raw bytes transmitted to this dongle.</summary>
    public long TxByteCount { get; set; }

    /// <summary>Gets or sets total communication/parse errors observed on this dongle.</summary>
    public long ErrorCount { get; set; }

    /// <summary>Gets or sets the UTC timestamp of the last packet or status activity, or <c>null</c> if none yet.</summary>
    public DateTime? LastActivityUtc { get; set; }
}

/// <summary>
/// DTO representing a single decoded EnOcean Equipment Profile (EEP) field inside a packet
/// (for example, Temperature = 21.5 °C).
/// </summary>
public sealed class EepFieldDto
{
    /// <summary>Gets or sets the field's display name (e.g., "Temperature").</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the formatted value text (e.g., "21.5").</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>Gets or sets the measurement unit (e.g., "°C", "%").</summary>
    public string Unit { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional numeric value for charting or calculations (<c>double?</c> allows <c>null</c>).</summary>
    public double? NumericValue { get; set; }
}

/// <summary>
/// DTO describing a decoded ESP3 / protocol packet sent to or received from a dongle.
/// </summary>
public sealed class Esp3PacketDto
{
    /// <summary>Gets or sets the serial number of the dongle that sent or received this packet.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets traffic direction: <c>"RX"</c> (received) or <c>"TX"</c> (transmitted).</summary>
    public string Direction { get; set; } = "RX";

    /// <summary>Gets or sets the protocol profile ID used to decode this packet.</summary>
    public string ProtocolId { get; set; } = string.Empty;

    /// <summary>Gets or sets the protocol name (defaults to <c>"ESP3"</c>).</summary>
    public string Protocol { get; set; } = "ESP3";

    /// <summary>Gets or sets the matched packet definition ID from the protocol profile.</summary>
    public string PacketDefinitionId { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable packet definition name.</summary>
    public string PacketDefinitionName { get; set; } = string.Empty;

    /// <summary>Gets or sets the numeric ESP3 packet type byte (e.g., 1 = Radio ERP1, 2 = Response).</summary>
    public byte PacketType { get; set; }

    /// <summary>Gets or sets the human-readable name for <see cref="PacketType"/>.</summary>
    public string PacketTypeName { get; set; } = string.Empty;

    /// <summary>Gets or sets the EnOcean RORG (Radio Organization byte) formatted in hex.</summary>
    public string RorgHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable RORG name (e.g., "4BS", "1BS", "RPS").</summary>
    public string RorgName { get; set; } = string.Empty;

    /// <summary>Gets or sets the matched EEP profile ID (e.g., "A5-02-05").</summary>
    public string ProfileId { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable title of the matched EEP profile.</summary>
    public string ProfileTitle { get; set; } = string.Empty;

    /// <summary>Gets or sets whether this radio telegram is a device teach-in (pairing) message.</summary>
    public bool IsTeachIn { get; set; }

    /// <summary>Gets or sets the radio signal strength in dBm, if provided by the hardware (<c>int?</c>).</summary>
    public int? RssiDbm { get; set; }

    /// <summary>Gets or sets the main packet payload bytes as a hex string.</summary>
    public string DataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the ESP3 optional-data bytes as a hex string.</summary>
    public string OptionalDataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the complete raw frame bytes (including sync/header/CRCs) in hex.</summary>
    public string RawFrameHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the sender device ID in hexadecimal.</summary>
    public string SenderHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the destination device ID in hexadecimal (defaults to broadcast <c>"FFFFFFFF"</c>).</summary>
    public string DestinationHex { get; set; } = "FFFFFFFF";

    /// <summary>Gets or sets the EnOcean radio status byte.</summary>
    public byte StatusByte { get; set; }

    /// <summary>Gets or sets the ESP3 response return code byte when applicable (<c>byte?</c>).</summary>
    public byte? ReturnCode { get; set; }

    /// <summary>Gets or sets the human-readable name for <see cref="ReturnCode"/>.</summary>
    public string? ReturnCodeName { get; set; }

    /// <summary>Gets or sets a single-line human-readable summary of the packet.</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>Gets or sets the list of decoded EEP fields extracted from the packet payload.</summary>
    public List<EepFieldDto> DecodedFields { get; set; } = new();

    /// <summary>Gets or sets the UTC timestamp when the packet was processed.</summary>
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// DTO carrying a chunk of raw, unparsed UART bytes received from a dongle.
/// </summary>
public sealed class RawUartDataDto
{
    /// <summary>Gets or sets the serial number of the source dongle.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the raw UART bytes encoded as a hexadecimal string.</summary>
    public string DataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the UTC timestamp when these bytes were read.</summary>
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// DTO for requesting CoreService to send an arbitrary ESP3 packet through a dongle.
/// </summary>
public sealed class SendEsp3RequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ESP3 packet type byte.</summary>
    public byte PacketType { get; set; }

    /// <summary>Gets or sets the optional main data payload in hex.</summary>
    public string? DataHex { get; set; }

    /// <summary>Gets or sets the optional ESP3 optional-data section in hex.</summary>
    public string? OptionalDataHex { get; set; }

    /// <summary>Gets or sets a complete pre-built raw ESP3 frame in hex (overrides DataHex/PacketType if supplied).</summary>
    public string? RawFrameHex { get; set; }

    /// <summary>Gets or sets whether CoreService should wait for a response packet from the dongle.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets how long in milliseconds to wait for the dongle response.</summary>
    public int TimeoutMs { get; set; } = 1000;
}

/// <summary>
/// DTO for sending an ESP3 Common Command (type 0x05) to configure or query a dongle.
/// </summary>
public sealed class CommonCommandRequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ESP3 common command opcode byte.</summary>
    public byte CommandCode { get; set; }

    /// <summary>Gets or sets optional command parameter bytes in hex.</summary>
    public string? ParametersHex { get; set; }

    /// <summary>Gets or sets whether to wait for the dongle's response packet.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets the response wait timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 1000;
}

/// <summary>
/// DTO for transmitting an EnOcean Radio ERP1 telegram through a dongle.
/// </summary>
public sealed class RadioErp1RequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the RORG byte identifying the telegram format (e.g., 0xF6, 0xA5).</summary>
    public byte Rorg { get; set; }

    /// <summary>Gets or sets the telegram payload bytes in hex.</summary>
    public string PayloadHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the 4-byte sender ID in hex.</summary>
    public string SenderIdHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the ERP1 status byte.</summary>
    public byte Status { get; set; }

    /// <summary>Gets or sets optional ESP3 optional-data bytes in hex (e.g., destination ID, dBm).</summary>
    public string? OptionalDataHex { get; set; }

    /// <summary>Gets or sets whether to wait for the dongle's response packet.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets the response wait timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 1000;
}

/// <summary>
/// DTO for transmitting an EnOcean Radio ERP2 telegram through a dongle.
/// </summary>
public sealed class RadioErp2RequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ERP2 telegram payload bytes in hex.</summary>
    public string PayloadHex { get; set; } = string.Empty;

    /// <summary>Gets or sets optional ESP3 optional-data bytes in hex.</summary>
    public string? OptionalDataHex { get; set; }

    /// <summary>Gets or sets whether to wait for the dongle's response packet.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets the response wait timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 1000;
}

/// <summary>
/// DTO describing metadata for a serial/radio protocol profile loaded by CoreService.
/// </summary>
public sealed class ProtocolProfileInfoDto
{
    /// <summary>Gets or sets the unique identifier of the protocol profile.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the display name of the protocol profile.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the profile version string.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Gets or sets the hardware/protocol vendor name.</summary>
    public string Vendor { get; set; } = string.Empty;

    /// <summary>Gets or sets a human-readable description of the protocol.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Gets or sets the file path where this profile JSON lives on disk, if any.</summary>
    public string? FilePath { get; set; }

    /// <summary>Gets or sets FTDI chip types compatible with this protocol profile.</summary>
    public string[] SupportedFtdiChips { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the serial baud rate required by this protocol (<c>uint</c> = unsigned 32-bit integer).</summary>
    public uint BaudRate { get; set; }

    /// <summary>Gets or sets the packet framing mode name (e.g., ESP3, line-delimited).</summary>
    public string FramingMode { get; set; } = string.Empty;

    /// <summary>Gets or sets how many commands are defined in this profile.</summary>
    public int CommandCount { get; set; }

    /// <summary>Gets or sets how many packet definitions are included in this profile.</summary>
    public int PacketDefinitionCount { get; set; }

    /// <summary>Gets or sets descriptive tags associated with the protocol.</summary>
    public string[] Tags { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the optional raw protocol JSON definition text.</summary>
    public string? ProtocolJson { get; set; }
}

/// <summary>
/// DTO for requesting CoreService to load a protocol profile from a file path or inline JSON.
/// </summary>
public sealed class LoadProtocolRequestDto
{
    /// <summary>Gets or sets the path to a protocol JSON file on disk (optional if <see cref="ProtocolJson"/> is supplied).</summary>
    public string? FilePath { get; set; }

    /// <summary>Gets or sets raw protocol JSON content (optional if <see cref="FilePath"/> is supplied).</summary>
    public string? ProtocolJson { get; set; }

    /// <summary>Gets or sets whether CoreService should rescan connected dongles after loading the protocol.</summary>
    public bool RescanDevices { get; set; } = true;
}

/// <summary>
/// DTO for sending a protocol-defined, raw, or text command to a dongle.
/// </summary>
public sealed class ProtocolCommandRequestDto
{
    /// <summary>Gets or sets the target dongle serial number.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the ID of a named command defined in the active protocol profile.</summary>
    public string? CommandId { get; set; }

    /// <summary>Gets or sets optional command parameters in hexadecimal.</summary>
    public string? ParametersHex { get; set; }

    /// <summary>Gets or sets optional ESP3 optional-data bytes in hex.</summary>
    public string? OptionalDataHex { get; set; }

    /// <summary>Gets or sets an optional explicit packet type byte.</summary>
    public byte? PacketType { get; set; }

    /// <summary>Gets or sets optional payload data bytes in hex.</summary>
    public string? DataHex { get; set; }

    /// <summary>Gets or sets an optional complete raw frame in hex.</summary>
    public string? RawFrameHex { get; set; }

    /// <summary>Gets or sets an optional ASCII/UTF-8 text command for line-based protocols.</summary>
    public string? TextCommand { get; set; }

    /// <summary>Gets or sets whether to wait for a response from the dongle.</summary>
    public bool AwaitResponse { get; set; } = true;

    /// <summary>Gets or sets the response wait timeout in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 1000;
}

/// <summary>
/// DTO specifying which dongles a pipe client wants to subscribe to or unsubscribe from.
/// </summary>
public sealed class SubscriptionRequestDto
{
    /// <summary>
    /// Gets or sets the list of dongle serial numbers to filter events for
    /// (defaults to <c>["*"]</c> for all dongles).
    /// </summary>
    public string[] SerialNumbers { get; set; } = new[] { PipeActions.AllDonglesWildcard };

    /// <summary>Gets or sets whether the client also wants raw unparsed UART byte events.</summary>
    public bool IncludeRawBytes { get; set; }
}

/// <summary>
/// DTO containing filter criteria when querying stored UART history from CoreService.
/// </summary>
public sealed class StoredUartQueryDto
{
    /// <summary>Gets or sets an optional dongle serial number filter (<c>null</c> returns all dongles).</summary>
    public string? SerialNumber { get; set; }

    /// <summary>Gets or sets an optional inclusive UTC start time filter.</summary>
    public DateTime? FromUtc { get; set; }

    /// <summary>Gets or sets an optional inclusive UTC end time filter.</summary>
    public DateTime? ToUtc { get; set; }

    /// <summary>Gets or sets the maximum number of records to return (defaults to 500).</summary>
    public int Limit { get; set; } = 500;
}

/// <summary>
/// DTO representing one persisted raw UART record retrieved from storage.
/// </summary>
public sealed class StoredUartRecordDto
{
    /// <summary>Gets or sets the database primary-key ID.</summary>
    public int Id { get; set; }

    /// <summary>Gets or sets the serial number of the dongle that recorded these bytes.</summary>
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>Gets or sets the captured UART bytes formatted in hex.</summary>
    public string RawDataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the UTC timestamp when the record was captured.</summary>
    public DateTime ReceivedAtUtc { get; set; }
}

/// <summary>
/// DTO representing a single Bluetooth Low Energy (BLE) advertisement packet.
/// </summary>
public sealed class BleAdvertisementDto
{
    /// <summary>Gets or sets the database primary-key ID.</summary>
    public int Id { get; set; }

    /// <summary>Gets or sets the local timestamp when the advertisement was received.</summary>
    public DateTime ReceivedAt { get; set; }

    /// <summary>Gets or sets the BLE advertiser MAC/device address.</summary>
    public string DeviceAddress { get; set; } = string.Empty;

    /// <summary>Gets or sets the Received Signal Strength Indicator (RSSI) in dBm.</summary>
    public int Rssi { get; set; }

    /// <summary>Gets or sets the full BLE advertisement payload bytes in hex.</summary>
    public string AdvertisementDataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets the manufacturer-specific data bytes in hex.</summary>
    public string ManufacturerDataHex { get; set; } = string.Empty;

    /// <summary>Gets or sets where the advertisement originated (e.g., local scanner or Android sync).</summary>
    public string Source { get; set; } = string.Empty;
}

/// <summary>
/// DTO containing filter criteria when querying stored BLE advertisements from CoreService.
/// </summary>
public sealed class StoredBleQueryDto
{
    /// <summary>Gets or sets an optional local start-time filter.</summary>
    public DateTime? FromLocal { get; set; }

    /// <summary>Gets or sets an optional local end-time filter.</summary>
    public DateTime? ToLocal { get; set; }

    /// <summary>Gets or sets an optional cursor ID to return only records with <c>Id &gt; AfterIdExclusive</c>.</summary>
    public int? AfterIdExclusive { get; set; }

    /// <summary>Gets or sets the maximum number of BLE records to return (defaults to 1000).</summary>
    public int Limit { get; set; } = 1000;
}

/// <summary>
/// DTO describing the status of CoreService's Android companion LAN sync listener.
/// </summary>
public sealed class AndroidSyncStatusDto
{
    /// <summary>Gets or sets whether the Android HTTP sync server is currently running.</summary>
    public bool IsRunning { get; set; }

    /// <summary>Gets or sets the TCP HTTP port used to receive synced data from Android devices.</summary>
    public int HttpPort { get; set; }

    /// <summary>Gets or sets the UDP discovery port so Android phones can find CoreService on the LAN.</summary>
    public int DiscoveryPort { get; set; }

    /// <summary>Gets or sets the cumulative count of telegrams synced from Android devices.</summary>
    public long TotalSyncedTelegrams { get; set; }

    /// <summary>Gets or sets the UTC timestamp of the most recent Android sync, or <c>null</c> if none yet.</summary>
    public DateTime? LastSyncUtc { get; set; }

    /// <summary>Gets or sets the last sync error message, or <c>null</c> if healthy.</summary>
    public string? LastError { get; set; }
}

/// <summary>
/// DTO summarizing the overall runtime health and statistics of <c>DataGathering.CoreService</c>.
/// </summary>
public sealed class CoreServiceStatusDto
{
    /// <summary>Gets or sets the service name string.</summary>
    public string ServiceName { get; set; } = "DataGathering.CoreService";

    /// <summary>Gets or sets the service version string.</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>Gets or sets the UTC time when CoreService started.</summary>
    public DateTime StartedAtUtc { get; set; }

    /// <summary>Gets or sets how many dongles are currently connected.</summary>
    public int ConnectedDongleCount { get; set; }

    /// <summary>Gets or sets how many dongles are currently streaming packets.</summary>
    public int StreamingDongleCount { get; set; }

    /// <summary>Gets or sets how many WPF/CLI pipe clients are currently connected.</summary>
    public int ConnectedPipeClients { get; set; }

    /// <summary>Gets or sets how many database writes are currently queued in memory.</summary>
    public long PendingStorageWrites { get; set; }

    /// <summary>Gets or sets the total number of UART records saved to storage.</summary>
    public long TotalPersistedUartRecords { get; set; }

    /// <summary>Gets or sets the embedded Android sync status snapshot.</summary>
    public AndroidSyncStatusDto AndroidSync { get; set; } = new();
}

/// <summary>
/// Helper class providing consistent JSON serialization and deserialization for <see cref="PipeEnvelope"/>
/// messages sent between CoreService and pipe clients.
/// </summary>
public static class CorePipeJson
{
    /// <summary>
    /// Shared <see cref="JsonSerializerOptions"/> configured once (<c>static readonly</c>) for camelCase
    /// JSON property names, case-insensitive reading, and omitting <c>null</c> fields to keep messages compact.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Converts a <see cref="PipeEnvelope"/> object into a compact JSON string ready to send over the pipe.
    /// </summary>
    /// <param name="envelope">The envelope to serialize.</param>
    /// <returns>The JSON string representation of <paramref name="envelope"/>.</returns>
    public static string SerializeEnvelope(PipeEnvelope envelope) =>
        JsonSerializer.Serialize(envelope, Options);

    /// <summary>
    /// Parses a JSON string received from the pipe back into a <see cref="PipeEnvelope"/>,
    /// returning <c>null</c> if the input string is empty or whitespace.
    /// </summary>
    /// <param name="json">The raw JSON text received over the pipe.</param>
    /// <returns>The deserialized <see cref="PipeEnvelope"/>, or <c>null</c> if blank/null.</returns>
    public static PipeEnvelope? DeserializeEnvelope(string json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<PipeEnvelope>(json, Options);

    /// <summary>
    /// Builds and serializes a request <see cref="PipeEnvelope"/> with a correlation ID and optional typed payload.
    /// The generic type parameter <c>&lt;T&gt;</c> lets callers pass any DTO type as <paramref name="payload"/>.
    /// </summary>
    /// <typeparam name="T">Type of the request payload DTO.</typeparam>
    /// <param name="action">The action name (from <see cref="PipeActions"/>).</param>
    /// <param name="correlationId">Unique ID to match the eventual response back to this request.</param>
    /// <param name="payload">Optional request DTO (or <c>null</c> if the action needs no parameters).</param>
    /// <param name="serialNumber">Optional target dongle serial number.</param>
    /// <returns>A serialized JSON string ready to transmit over the Named Pipe.</returns>
    public static string CreateRequest<T>(string action, string correlationId, T? payload, string? serialNumber = null)
    {
        // Construct the envelope; if payload is non-null, convert it into a JsonElement so it embeds cleanly.
        var env = new PipeEnvelope
        {
            Action = action,
            CorrelationId = correlationId,
            SerialNumber = serialNumber,
            Payload = payload is null ? null : JsonSerializer.SerializeToElement(payload, Options),
            TimestampUtc = DateTime.UtcNow
        };
        return SerializeEnvelope(env);
    }

    /// <summary>
    /// Builds and serializes a successful response <see cref="PipeEnvelope"/> echoing the caller's
    /// <paramref name="correlationId"/>.
    /// </summary>
    /// <typeparam name="T">Type of the response payload DTO.</typeparam>
    /// <param name="action">The action name being answered.</param>
    /// <param name="correlationId">The request's correlation ID so the client can wake the matching waiter.</param>
    /// <param name="payload">Optional result DTO to return to the caller.</param>
    /// <param name="serialNumber">Optional dongle serial number related to the response.</param>
    /// <returns>A serialized JSON string representing the success response.</returns>
    public static string CreateSuccessResponse<T>(string action, string? correlationId, T? payload, string? serialNumber = null)
    {
        // Populate Success = true and serialize any non-null payload into a JsonElement.
        var env = new PipeEnvelope
        {
            Action = action,
            CorrelationId = correlationId,
            SerialNumber = serialNumber,
            Success = true,
            Payload = payload is null ? null : JsonSerializer.SerializeToElement(payload, Options),
            TimestampUtc = DateTime.UtcNow
        };
        return SerializeEnvelope(env);
    }

    /// <summary>
    /// Builds and serializes a failure response <see cref="PipeEnvelope"/> with <c>Success = false</c>
    /// and a descriptive <paramref name="error"/> message.
    /// </summary>
    /// <param name="action">The action name that failed.</param>
    /// <param name="correlationId">The request's correlation ID so the client receives the error.</param>
    /// <param name="error">Human-readable description of what failed.</param>
    /// <param name="serialNumber">Optional dongle serial number associated with the failure.</param>
    /// <returns>A serialized JSON string representing the error response.</returns>
    public static string CreateErrorResponse(string action, string? correlationId, string error, string? serialNumber = null)
    {
        // Mark Success = false and attach the error message without a payload.
        var env = new PipeEnvelope
        {
            Action = action,
            CorrelationId = correlationId,
            SerialNumber = serialNumber,
            Success = false,
            Error = error,
            TimestampUtc = DateTime.UtcNow
        };
        return SerializeEnvelope(env);
    }

    /// <summary>
    /// Builds and serializes an unsolicited push-event <see cref="PipeEnvelope"/> (with no correlation ID)
    /// sent from CoreService to subscribed clients.
    /// </summary>
    /// <typeparam name="T">Type of the event payload DTO.</typeparam>
    /// <param name="eventAction">The event action constant (starting with <c>"event."</c>).</param>
    /// <param name="payload">The event data DTO to broadcast.</param>
    /// <param name="serialNumber">Optional dongle serial number that originated the event.</param>
    /// <returns>A serialized JSON string representing the push event.</returns>
    public static string CreateEvent<T>(string eventAction, T payload, string? serialNumber = null)
    {
        // Push events have no CorrelationId because they are not answers to a specific client request.
        var env = new PipeEnvelope
        {
            Action = eventAction,
            SerialNumber = serialNumber,
            Success = true,
            Payload = JsonSerializer.SerializeToElement(payload, Options),
            TimestampUtc = DateTime.UtcNow
        };
        return SerializeEnvelope(env);
    }

    /// <summary>
    /// Extracts and deserializes the inner <see cref="PipeEnvelope.Payload"/> JSON into the strongly typed
    /// DTO <typeparamref name="T"/>, returning <c>default</c> (<c>null</c>) if the payload is missing or JSON null.
    /// </summary>
    /// <typeparam name="T">Target C# DTO type to deserialize the payload into.</typeparam>
    /// <param name="envelope">The received <see cref="PipeEnvelope"/> containing a <see cref="JsonElement"/> payload.</param>
    /// <returns>An instance of <typeparamref name="T"/>, or <c>default</c> if the payload is absent or null.</returns>
    public static T? ReadPayload<T>(PipeEnvelope envelope)
    {
        // Guard clause: return default(T) (null for classes) if no JSON payload is present.
        if (envelope.Payload is null || envelope.Payload.Value.ValueKind == JsonValueKind.Null)
            return default;
        // Deserialize the JsonElement directly into the requested DTO type using the shared JSON options.
        return envelope.Payload.Value.Deserialize<T>(Options);
    }
}

