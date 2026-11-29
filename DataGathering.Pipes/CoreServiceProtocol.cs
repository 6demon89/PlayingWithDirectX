using System.Text.Json;
using System.Text.Json.Serialization;

namespace DataGathering.Pipes;

/// <summary>
/// High-performance JSON NamedPipe action constants for DolphinView-style Core Service communication.
/// </summary>
public static class PipeActions
{
    public const string AllDonglesWildcard = "*";

    // Request / Response actions (WPF -> CoreService -> WPF)
    public const string Ping = "ping";
    public const string GetStatus = "get_status";
    public const string GetDevices = "get_devices";
    public const string ScanDevices = "scan_devices";
    public const string ConnectDevice = "connect_device";
    public const string DisconnectDevice = "disconnect_device";
    public const string StartDevice = "start_device";
    public const string StopDevice = "stop_device";
    public const string Subscribe = "subscribe";
    public const string Unsubscribe = "unsubscribe";
    public const string SendEsp3 = "send_esp3";
    public const string SendCommonCommand = "send_common_command";
    public const string SendRadioErp1 = "send_radio_erp1";
    public const string SendRadioErp2 = "send_radio_erp2";
    public const string SendProtocolCommand = "send_protocol_command";
    public const string GetActiveProtocol = "get_active_protocol";
    public const string ListProtocols = "list_protocols";
    public const string LoadProtocol = "load_protocol";
    public const string GetStoredUartData = "get_stored_uart_data";
    public const string GetStoredBleData = "get_stored_ble_data";
    public const string GetSyncStatus = "get_sync_status";

    // Unsolicited Push Events (CoreService -> Subscribed WPF clients)
    public const string Esp3PacketReceived = "event.esp3_received";
    public const string Esp3PacketSent = "event.esp3_sent";
    public const string RawDataReceived = "event.raw_received";
    public const string BleAdvertisementsReceived = "event.ble_received";
    public const string DeviceConnected = "event.device_connected";
    public const string DeviceDisconnected = "event.device_disconnected";
    public const string DeviceStatusChanged = "event.device_status_changed";
    public const string DeviceError = "event.device_error";
    public const string AndroidSyncUpdated = "event.android_sync_updated";
    public const string ProtocolChanged = "event.protocol_changed";
}

/// <summary>
/// Unified message envelope for all NamedPipe requests, responses, and streaming push events.
/// </summary>
public sealed class PipeEnvelope
{
    public string Action { get; set; } = string.Empty;
    public string? CorrelationId { get; set; }
    public string? SerialNumber { get; set; }
    public bool Success { get; set; } = true;
    public string? Error { get; set; }
    public JsonElement? Payload { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

    public bool IsEvent => Action.StartsWith("event.", StringComparison.OrdinalIgnoreCase);
}

public sealed class DongleInfoDto
{
    public string SerialNumber { get; set; } = string.Empty;
    public string ProtocolId { get; set; } = string.Empty;
    public string ProtocolName { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public string AppDescription { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public string ApiVersion { get; set; } = string.Empty;
    public string ChipVersion { get; set; } = string.Empty;
    public string EurID { get; set; } = string.Empty;
    public string BaseId { get; set; } = string.Empty;
    public byte? RemainingBaseIdWrites { get; set; }
    public string Frequency { get; set; } = string.Empty;
    public string Protocol { get; set; } = string.Empty;
    public string DeviceFamily { get; set; } = string.Empty;
    public string FtdiDeviceType { get; set; } = string.Empty;
    public string FtdiDescription { get; set; } = string.Empty;
    public string[] SupportedProtocols { get; set; } = Array.Empty<string>();
    public Dictionary<string, string> Metadata { get; set; } = new();
    public bool IsConnected { get; set; }
    public bool IsStreaming { get; set; }
    public long RxPacketCount { get; set; }
    public long TxPacketCount { get; set; }
    public long RxByteCount { get; set; }
    public long TxByteCount { get; set; }
    public long ErrorCount { get; set; }
    public DateTime? LastActivityUtc { get; set; }
}

public sealed class EepFieldDto
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public double? NumericValue { get; set; }
}

public sealed class Esp3PacketDto
{
    public string SerialNumber { get; set; } = string.Empty;
    public string Direction { get; set; } = "RX";
    public string ProtocolId { get; set; } = string.Empty;
    public string Protocol { get; set; } = "ESP3";
    public string PacketDefinitionId { get; set; } = string.Empty;
    public string PacketDefinitionName { get; set; } = string.Empty;
    public byte PacketType { get; set; }
    public string PacketTypeName { get; set; } = string.Empty;
    public string RorgHex { get; set; } = string.Empty;
    public string RorgName { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public string ProfileTitle { get; set; } = string.Empty;
    public bool IsTeachIn { get; set; }
    public int? RssiDbm { get; set; }
    public string DataHex { get; set; } = string.Empty;
    public string OptionalDataHex { get; set; } = string.Empty;
    public string RawFrameHex { get; set; } = string.Empty;
    public string SenderHex { get; set; } = string.Empty;
    public string DestinationHex { get; set; } = "FFFFFFFF";
    public byte StatusByte { get; set; }
    public byte? ReturnCode { get; set; }
    public string? ReturnCodeName { get; set; }
    public string Summary { get; set; } = string.Empty;
    public List<EepFieldDto> DecodedFields { get; set; } = new();
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}

public sealed class RawUartDataDto
{
    public string SerialNumber { get; set; } = string.Empty;
    public string DataHex { get; set; } = string.Empty;
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}

public sealed class SendEsp3RequestDto
{
    public string SerialNumber { get; set; } = string.Empty;
    public byte PacketType { get; set; }
    public string? DataHex { get; set; }
    public string? OptionalDataHex { get; set; }
    public string? RawFrameHex { get; set; }
    public bool AwaitResponse { get; set; } = true;
    public int TimeoutMs { get; set; } = 1000;
}

public sealed class CommonCommandRequestDto
{
    public string SerialNumber { get; set; } = string.Empty;
    public byte CommandCode { get; set; }
    public string? ParametersHex { get; set; }
    public bool AwaitResponse { get; set; } = true;
    public int TimeoutMs { get; set; } = 1000;
}

public sealed class RadioErp1RequestDto
{
    public string SerialNumber { get; set; } = string.Empty;
    public byte Rorg { get; set; }
    public string PayloadHex { get; set; } = string.Empty;
    public string SenderIdHex { get; set; } = string.Empty;
    public byte Status { get; set; }
    public string? OptionalDataHex { get; set; }
    public bool AwaitResponse { get; set; } = true;
    public int TimeoutMs { get; set; } = 1000;
}

public sealed class RadioErp2RequestDto
{
    public string SerialNumber { get; set; } = string.Empty;
    public string PayloadHex { get; set; } = string.Empty;
    public string? OptionalDataHex { get; set; }
    public bool AwaitResponse { get; set; } = true;
    public int TimeoutMs { get; set; } = 1000;
}

public sealed class ProtocolProfileInfoDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string Vendor { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? FilePath { get; set; }
    public string[] SupportedFtdiChips { get; set; } = Array.Empty<string>();
    public uint BaudRate { get; set; }
    public string FramingMode { get; set; } = string.Empty;
    public int CommandCount { get; set; }
    public int PacketDefinitionCount { get; set; }
    public string[] Tags { get; set; } = Array.Empty<string>();
    public string? ProtocolJson { get; set; }
}

public sealed class LoadProtocolRequestDto
{
    public string? FilePath { get; set; }
    public string? ProtocolJson { get; set; }
    public bool RescanDevices { get; set; } = true;
}

public sealed class ProtocolCommandRequestDto
{
    public string SerialNumber { get; set; } = string.Empty;
    public string? CommandId { get; set; }
    public string? ParametersHex { get; set; }
    public string? OptionalDataHex { get; set; }
    public byte? PacketType { get; set; }
    public string? DataHex { get; set; }
    public string? RawFrameHex { get; set; }
    public string? TextCommand { get; set; }
    public bool AwaitResponse { get; set; } = true;
    public int TimeoutMs { get; set; } = 1000;
}

public sealed class SubscriptionRequestDto
{
    public string[] SerialNumbers { get; set; } = new[] { PipeActions.AllDonglesWildcard };
    public bool IncludeRawBytes { get; set; }
}

public sealed class StoredUartQueryDto
{
    public string? SerialNumber { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    public int Limit { get; set; } = 500;
}

public sealed class StoredUartRecordDto
{
    public int Id { get; set; }
    public string SerialNumber { get; set; } = string.Empty;
    public string RawDataHex { get; set; } = string.Empty;
    public DateTime ReceivedAtUtc { get; set; }
}

public sealed class BleAdvertisementDto
{
    public int Id { get; set; }
    public DateTime ReceivedAt { get; set; }
    public string DeviceAddress { get; set; } = string.Empty;
    public int Rssi { get; set; }
    public string AdvertisementDataHex { get; set; } = string.Empty;
    public string ManufacturerDataHex { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
}

public sealed class StoredBleQueryDto
{
    public DateTime? FromLocal { get; set; }
    public DateTime? ToLocal { get; set; }
    public int? AfterIdExclusive { get; set; }
    public int Limit { get; set; } = 1000;
}

public sealed class AndroidSyncStatusDto
{
    public bool IsRunning { get; set; }
    public int HttpPort { get; set; }
    public int DiscoveryPort { get; set; }
    public long TotalSyncedTelegrams { get; set; }
    public DateTime? LastSyncUtc { get; set; }
    public string? LastError { get; set; }
}

public sealed class CoreServiceStatusDto
{
    public string ServiceName { get; set; } = "DataGathering.CoreService";
    public string Version { get; set; } = "1.0.0";
    public DateTime StartedAtUtc { get; set; }
    public int ConnectedDongleCount { get; set; }
    public int StreamingDongleCount { get; set; }
    public int ConnectedPipeClients { get; set; }
    public long PendingStorageWrites { get; set; }
    public long TotalPersistedUartRecords { get; set; }
    public AndroidSyncStatusDto AndroidSync { get; set; } = new();
}

public static class CorePipeJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string SerializeEnvelope(PipeEnvelope envelope) =>
        JsonSerializer.Serialize(envelope, Options);

    public static PipeEnvelope? DeserializeEnvelope(string json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<PipeEnvelope>(json, Options);

    public static string CreateRequest<T>(string action, string correlationId, T? payload, string? serialNumber = null)
    {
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

    public static string CreateSuccessResponse<T>(string action, string? correlationId, T? payload, string? serialNumber = null)
    {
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

    public static string CreateErrorResponse(string action, string? correlationId, string error, string? serialNumber = null)
    {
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

    public static string CreateEvent<T>(string eventAction, T payload, string? serialNumber = null)
    {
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

    public static T? ReadPayload<T>(PipeEnvelope envelope)
    {
        if (envelope.Payload is null || envelope.Payload.Value.ValueKind == JsonValueKind.Null)
            return default;
        return envelope.Payload.Value.Deserialize<T>(Options);
    }
}

