// ============================================================================
// File: PipeActions.cs
// Role: Central catalog of action-name string constants (`PipeActions`) used
//       inside PipeEnvelope.Action for Named Pipe communication.
//
// How Named Pipes IPC works in this solution:
//   DataGathering.CoreService (background service) and DataGathering.WPF
//   (desktop UI) talk over a Windows Named Pipe by exchanging JSON envelopes
//   (PipeEnvelope). Think of PipeActions as the shared "phrasebook" or
//   "subject-line dictionary": both sides use these exact constant strings
//   (such as "ping", "get_devices", or "event.esp3_received") so a typo never
//   causes one program to misunderstand the other.
//
// C# keywords used in this file:
//   `public static class` (a pure container of shared constants that cannot be
//   instantiated with `new`), and `public const string` (a compile-time fixed
//   text constant baked directly into callers).
// ============================================================================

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
