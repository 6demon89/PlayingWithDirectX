// ============================================================================
// File: ICoreServiceClient.cs
// Role: High-level RPC + push-event client contract (`ICoreServiceClient`) used
//       by the WPF desktop UI and diagnostic tools to talk to CoreService.
//
// How Named Pipes IPC works in this solution:
//   Think of this interface as the "remote control layout" for CoreService: it
//   promises which buttons you can press (async methods like GetDevicesAsync or
//   SendEsp3Async) and which live alerts you can listen to (events like
//   Esp3PacketReceived). Using an interface lets the UI and tests swap in mock
//   or real pipe clients (CoreServicePipeClient) without changing caller code.
//
// C# keywords used in this file:
//   `public interface` (a contract of methods/events with no implementation),
//   `: IDisposable` (inherits cleanup capability), `event Action<T>?` (nullable
//   push-notification delegate), `Task<T>` (asynchronous future result), and
//   `IReadOnlyList<T>` (a list callers can read without modifying).
// ============================================================================

namespace DataGathering.Pipes;

/// <summary>
/// High-performance asynchronous NamedPipe client contract for communicating with DataGathering.CoreService
/// (used by DataGathering.WPF and diagnostic tools for DolphinView-style multi-dongle control and ESP3 streaming).
/// Inherits <see cref="IDisposable"/> so callers can cleanly close the underlying pipe connection.
/// </summary>
public interface ICoreServiceClient : IDisposable
{
    /// <summary>Gets whether the underlying Named Pipe is currently connected to CoreService.</summary>
    bool IsConnected { get; }

    /// <summary>Raised when a subscribed dongle receives a decoded ESP3/protocol packet.</summary>
    event Action<Esp3PacketDto>? Esp3PacketReceived;

    /// <summary>Raised when CoreService transmits an ESP3/protocol packet on a subscribed dongle.</summary>
    event Action<Esp3PacketDto>? Esp3PacketSent;

    /// <summary>Raised when raw unparsed UART bytes arrive (if subscribed with <c>includeRawBytes: true</c>).</summary>
    event Action<RawUartDataDto>? RawDataReceived;

    /// <summary>Raised when a USB hardware dongle connects in CoreService.</summary>
    event Action<DongleInfoDto>? DeviceConnected;

    /// <summary>Raised when a USB hardware dongle disconnects (passes the dongle's serial number).</summary>
    event Action<string>? DeviceDisconnected;

    /// <summary>Raised when a dongle's status or traffic counters update.</summary>
    event Action<DongleInfoDto>? DeviceStatusChanged;

    /// <summary>Raised when a dongle reports an error (passes serial number and error message).</summary>
    event Action<string, string>? DeviceError;

    /// <summary>Raised when the Android companion sync service updates its status.</summary>
    event Action<AndroidSyncStatusDto>? AndroidSyncUpdated;

    /// <summary>Raised when the active protocol profile changes in CoreService.</summary>
    event Action<ProtocolProfileInfoDto>? ProtocolChanged;

    /// <summary>Raised when a batch of BLE advertisements arrives from CoreService.</summary>
    event Action<IReadOnlyList<BleAdvertisementDto>>? BleAdvertisementsReceived;

    /// <summary>Raised when the Named Pipe connection to CoreService closes or drops.</summary>
    event Action? Disconnected;

    /// <summary>Asynchronously opens the Named Pipe connection to CoreService.</summary>
    /// <param name="timeout">Optional connect timeout (defaults to 5 seconds if <c>null</c>).</param>
    /// <param name="cancellationToken">Token to cancel waiting for the pipe.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous connect operation.</returns>
    Task ConnectAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default);

    /// <summary>Sends a ping request to verify CoreService is alive and responsive.</summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns><c>true</c> if CoreService answered successfully.</returns>
    Task<bool> PingAsync(CancellationToken cancellationToken = default);

    /// <summary>Requests a snapshot of CoreService's overall status and statistics.</summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A <see cref="CoreServiceStatusDto"/> snapshot.</returns>
    Task<CoreServiceStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the list of currently known dongles from CoreService.</summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A read-only list of <see cref="DongleInfoDto"/> objects.</returns>
    Task<IReadOnlyList<DongleInfoDto>> GetDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>Asks CoreService to rescan hardware ports for dongles and return the updated list.</summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A read-only list of discovered <see cref="DongleInfoDto"/> objects.</returns>
    Task<IReadOnlyList<DongleInfoDto>> ScanDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>Instructs CoreService to open the serial/FTDI connection to a specific dongle.</summary>
    /// <param name="serialNumber">The hardware serial number of the dongle.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>Updated <see cref="DongleInfoDto"/> for the connected dongle.</returns>
    Task<DongleInfoDto> ConnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default);

    /// <summary>Instructs CoreService to disconnect from a specific dongle.</summary>
    /// <param name="serialNumber">The hardware serial number of the dongle.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A <see cref="Task"/> representing completion.</returns>
    Task DisconnectDeviceAsync(string serialNumber, CancellationToken cancellationToken = default);

    /// <summary>Starts live data streaming on the specified dongle.</summary>
    /// <param name="serialNumber">The hardware serial number of the dongle.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A <see cref="Task"/> representing completion.</returns>
    Task StartDeviceAsync(string serialNumber, CancellationToken cancellationToken = default);

    /// <summary>Stops live data streaming on the specified dongle.</summary>
    /// <param name="serialNumber">The hardware serial number of the dongle.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A <see cref="Task"/> representing completion.</returns>
    Task StopDeviceAsync(string serialNumber, CancellationToken cancellationToken = default);

    /// <summary>Subscribes this client to live push events for the specified dongle serial numbers.</summary>
    /// <param name="serialNumbers">Optional array of serial numbers (<c>null</c> or empty subscribes to all via <c>"*"</c>).</param>
    /// <param name="includeRawBytes">If <c>true</c>, CoreService also streams raw UART byte events.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A <see cref="Task"/> representing completion.</returns>
    Task SubscribeAsync(string[]? serialNumbers = null, bool includeRawBytes = false, CancellationToken cancellationToken = default);

    /// <summary>Unsubscribes this client from live push events for the specified dongles.</summary>
    /// <param name="serialNumbers">Optional array of serial numbers (<c>null</c> unsubscribes from all via <c>"*"</c>).</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A <see cref="Task"/> representing completion.</returns>
    Task UnsubscribeAsync(string[]? serialNumbers = null, CancellationToken cancellationToken = default);

    /// <summary>Sends an ESP3 packet through a dongle and optionally returns the dongle's response packet.</summary>
    /// <param name="request">The ESP3 send request parameters.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The response <see cref="Esp3PacketDto"/>, or <c>null</c> if none was awaited/returned.</returns>
    Task<Esp3PacketDto?> SendEsp3Async(SendEsp3RequestDto request, CancellationToken cancellationToken = default);

    /// <summary>Sends an ESP3 Common Command to a dongle.</summary>
    /// <param name="request">The common command request parameters.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The response <see cref="Esp3PacketDto"/>, or <c>null</c> if none was returned.</returns>
    Task<Esp3PacketDto?> SendCommonCommandAsync(CommonCommandRequestDto request, CancellationToken cancellationToken = default);

    /// <summary>Transmits an EnOcean Radio ERP1 telegram via a dongle.</summary>
    /// <param name="request">The ERP1 radio request parameters.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The dongle's response <see cref="Esp3PacketDto"/>, or <c>null</c>.</returns>
    Task<Esp3PacketDto?> SendRadioErp1Async(RadioErp1RequestDto request, CancellationToken cancellationToken = default);

    /// <summary>Transmits an EnOcean Radio ERP2 telegram via a dongle.</summary>
    /// <param name="request">The ERP2 radio request parameters.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The dongle's response <see cref="Esp3PacketDto"/>, or <c>null</c>.</returns>
    Task<Esp3PacketDto?> SendRadioErp2Async(RadioErp2RequestDto request, CancellationToken cancellationToken = default);

    /// <summary>Sends a protocol-profile command (named, binary, or text) to a dongle.</summary>
    /// <param name="request">The protocol command request parameters.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The response <see cref="Esp3PacketDto"/>, or <c>null</c>.</returns>
    Task<Esp3PacketDto?> SendProtocolCommandAsync(ProtocolCommandRequestDto request, CancellationToken cancellationToken = default);

    /// <summary>Gets metadata for the currently active protocol profile in CoreService.</summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>The active <see cref="ProtocolProfileInfoDto"/>.</returns>
    Task<ProtocolProfileInfoDto> GetActiveProtocolAsync(CancellationToken cancellationToken = default);

    /// <summary>Lists all protocol profiles available in CoreService.</summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A read-only list of <see cref="ProtocolProfileInfoDto"/> entries.</returns>
    Task<IReadOnlyList<ProtocolProfileInfoDto>> ListProtocolsAsync(CancellationToken cancellationToken = default);

    /// <summary>Loads and activates a protocol profile in CoreService.</summary>
    /// <param name="request">Protocol file path or inline JSON definition.</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>Metadata for the newly loaded <see cref="ProtocolProfileInfoDto"/>.</returns>
    Task<ProtocolProfileInfoDto> LoadProtocolAsync(LoadProtocolRequestDto request, CancellationToken cancellationToken = default);

    /// <summary>Queries historical UART records saved by CoreService.</summary>
    /// <param name="query">Optional filter criteria (serial number, time range, limit).</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A read-only list of <see cref="StoredUartRecordDto"/> rows.</returns>
    Task<IReadOnlyList<StoredUartRecordDto>> GetStoredUartDataAsync(StoredUartQueryDto? query = null, CancellationToken cancellationToken = default);

    /// <summary>Queries historical Bluetooth Low Energy (BLE) advertisement records saved by CoreService.</summary>
    /// <param name="query">Optional filter criteria (time range, cursor ID, limit).</param>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>A read-only list of <see cref="BleAdvertisementDto"/> rows.</returns>
    Task<IReadOnlyList<BleAdvertisementDto>> GetStoredBleDataAsync(StoredBleQueryDto? query = null, CancellationToken cancellationToken = default);

    /// <summary>Gets the current status of CoreService's Android companion LAN sync server.</summary>
    /// <param name="cancellationToken">Token to cancel the request.</param>
    /// <returns>An <see cref="AndroidSyncStatusDto"/> snapshot.</returns>
    Task<AndroidSyncStatusDto> GetSyncStatusAsync(CancellationToken cancellationToken = default);
}
