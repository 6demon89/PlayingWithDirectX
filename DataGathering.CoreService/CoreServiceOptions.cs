using DataGathering.DataContext;
using DataGathering.Pipes;

namespace DataGathering.CoreService;

public sealed class CoreServiceOptions
{
    public const string SectionName = "CoreService";

    public string PipeName { get; set; } = PipeServerNames.PipeName;
    public string? DatabasePath { get; set; }
    public bool EnableAndroidSync { get; set; } = true;
    public bool EnableLocalBleObserver { get; set; } = true;
    public ushort LocalBleCompanyId { get; set; } = 0x03DA;
    public int AndroidSyncHttpPort { get; set; } = HttpSyncServer.DefaultHttpPort;
    public int AndroidSyncDiscoveryPort { get; set; } = HttpSyncServer.DefaultDiscoveryPort;
    public string AndroidSyncListenHost { get; set; } = "+";
    public int StorageBatchSize { get; set; } = 100;
    public int StorageFlushIntervalMs { get; set; } = 200;
    public int StorageChannelCapacity { get; set; } = 20_000;
    public bool AutoStartDevices { get; set; } = true;
    public bool EnableHotPlugMonitoring { get; set; } = true;
    public int HotPlugConnectRetries { get; set; } = 4;
    public int HotPlugRetryBaseDelayMs { get; set; } = 250;
    public int ReconciliationIntervalSeconds { get; set; } = 15;
    public string? ProtocolProfilePath { get; set; }
    public string? ProtocolProfilesDirectory { get; set; }
}

