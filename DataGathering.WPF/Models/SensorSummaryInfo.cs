namespace DataGathering.WPF.Models;

public readonly record struct SensorSummaryInfo(
    string DeviceAddress,
    string DeviceProfile,
    int LastRssi,
    DateTime LastSeenAt,
    SensorAuthStatus AuthStatus);

