// ============================================================================
// File: CoreServiceOptions.cs
// Role in DataGathering.CoreService:
//   Holds all configurable settings for the background CoreService daemon (such
//   as Named Pipe name, SQLite database file path, Android HTTP sync ports,
//   Bluetooth Low Energy (BLE) scanning flags, database batching limits, and
//   FTDI USB dongle hot-plug / protocol profile paths).
//   In .NET, an "Options" class is populated automatically from appsettings.json,
//   environment variables, or command-line arguments via Dependency Injection (DI)
//   and injected wherever needed as IOptions<CoreServiceOptions>.
// ============================================================================

using DataGathering.DataContext;
using DataGathering.Pipes;

namespace DataGathering.CoreService;

/// <summary>
/// Configuration settings container for <c>DataGathering.CoreService</c>.
/// The <see langword="sealed"/> keyword means no other class can inherit from this one,
/// keeping the settings model simple and predictable.
/// </summary>
public sealed class CoreServiceOptions
{
    /// <summary>
    /// The section key (<c>"CoreService"</c>) inside <c>appsettings.json</c> where .NET reads these settings.
    /// <see langword="const"/> means this string value is fixed at compile time and never changes.
    /// </summary>
    public const string SectionName = "CoreService";

    /// <summary>
    /// Name of the Windows Named Pipe used for fast local inter-process communication (IPC)
    /// between the background service and the WPF desktop UI.
    /// Defaults to <see cref="PipeServerNames.PipeName"/>.
    /// </summary>
    public string PipeName { get; set; } = PipeServerNames.PipeName;

    /// <summary>
    /// Optional file system path to the SQLite database file.
    /// The <c>string?</c> type (with <c>?</c>) means it is nullable—when <see langword="null"/>,
    /// <c>DataStorage</c> chooses its default database location.
    /// </summary>
    public string? DatabasePath { get; set; }

    /// <summary>
    /// Enables or disables the embedded Android HTTP/UDP sync server (<see cref="AndroidSyncHostedService"/>)
    /// that receives BLE telemetry uploaded from Android companion devices.
    /// </summary>
    public bool EnableAndroidSync { get; set; } = true;

    /// <summary>
    /// Enables or disables local Windows Bluetooth Low Energy (BLE) advertisement scanning
    /// via <see cref="LocalBleObserverHostedService"/>.
    /// </summary>
    public bool EnableLocalBleObserver { get; set; } = true;

    /// <summary>
    /// 16-bit Bluetooth SIG Company Identifier (<see langword="ushort"/>, 0–65535) used to filter
    /// local BLE manufacturer advertisements. Defaults to <c>0x03DA</c> (EnOcean GmbH).
    /// </summary>
    public ushort LocalBleCompanyId { get; set; } = 0x03DA;

    /// <summary>
    /// TCP port number on which the Android HTTP sync server listens for incoming JSON uploads.
    /// </summary>
    public int AndroidSyncHttpPort { get; set; } = HttpSyncServer.DefaultHttpPort;

    /// <summary>
    /// UDP port number used by the discovery beacon so Android phones on the same Wi-Fi/LAN
    /// can automatically find this CoreService instance.
    /// </summary>
    public int AndroidSyncDiscoveryPort { get; set; } = HttpSyncServer.DefaultDiscoveryPort;

    /// <summary>
    /// Host binding passed to the HTTP listener (<c>"+"</c> means listen on all local network interfaces).
    /// </summary>
    public string AndroidSyncListenHost { get; set; } = "+";

    /// <summary>
    /// Maximum number of UART data packets grouped together into a single SQLite batch write
    /// to maximize disk throughput.
    /// </summary>
    public int StorageBatchSize { get; set; } = 100;

    /// <summary>
    /// Maximum wait time in milliseconds before flushing a partial batch of UART records to SQLite,
    /// ensuring low-traffic data still appears promptly on disk.
    /// </summary>
    public int StorageFlushIntervalMs { get; set; } = 200;

    /// <summary>
    /// Maximum number of queued UART writes allowed in the in-memory bounded <c>Channel</c> buffer
    /// before oldest items are dropped to protect memory usage under extreme load.
    /// </summary>
    public int StorageChannelCapacity { get; set; } = 20_000;

    /// <summary>
    /// When <see langword="true"/>, newly discovered FTDI USB dongles automatically begin
    /// reading/streaming UART bytes right away without waiting for a manual Start command.
    /// </summary>
    public bool AutoStartDevices { get; set; } = true;

    /// <summary>
    /// When <see langword="true"/>, watches Windows USB plug/unplug events (via WMI) so FTDI dongles
    /// plugged in later are automatically detected and connected.
    /// </summary>
    public bool EnableHotPlugMonitoring { get; set; } = true;

    /// <summary>
    /// Number of retry attempts when a freshly hot-plugged FTDI dongle is not yet ready
    /// to open immediately after the USB insertion event fires.
    /// </summary>
    public int HotPlugConnectRetries { get; set; } = 4;

    /// <summary>
    /// Base delay in milliseconds between hot-plug connection retries (multiplied by the attempt index).
    /// </summary>
    public int HotPlugRetryBaseDelayMs { get; set; } = 250;

    /// <summary>
    /// Interval in seconds between periodic safety scans that re-check connected FTDI dongles
    /// in case a USB hot-plug event was missed (0 or less disables periodic reconciliation).
    /// </summary>
    public int ReconciliationIntervalSeconds { get; set; } = 15;

    /// <summary>
    /// Optional path (or built-in profile ID) to a JSON protocol definition file loaded on startup
    /// (for example, EnOcean ESP3 or a custom UART framing profile).
    /// </summary>
    public string? ProtocolProfilePath { get; set; }

    /// <summary>
    /// Optional directory path scanned for additional custom JSON protocol profile files.
    /// </summary>
    public string? ProtocolProfilesDirectory { get; set; }
}

