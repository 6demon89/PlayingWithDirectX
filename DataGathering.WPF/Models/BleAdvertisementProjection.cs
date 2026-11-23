namespace DataGathering.WPF.Models;

public readonly record struct BleAdvertisementProjection(
    int Id,
    DateTime ReceivedAt,
    string? DeviceAddress,
    int Rssi,
    byte[]? AdvertisementData);
