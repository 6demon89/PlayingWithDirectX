namespace DataGathering.WPF.Models;

public readonly record struct SensorSummaryInfo(
    string DeviceAddress,
    string DeviceProfile,
    int LastRssi,
    DateTime LastSeenAt,
    SensorAuthStatus AuthStatus,
    float? LatestTemperature = null,
    float? LatestHumidity = null,
    int PacketCount = 0,
    ushort? LatestIlluminationLux = null,
    double? LatestVoltageMv = null,
    string? LatestMagnetState = null);
