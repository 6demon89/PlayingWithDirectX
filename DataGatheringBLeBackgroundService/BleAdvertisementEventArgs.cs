namespace DataGatheringBLeBackgroundService;

public class BleAdvertisementEventArgs : EventArgs
{
    public DateTime RecievedAt { get; set; } = DateTime.Now;
    public string? DeviceAddress { get; set; }
    public int Rssi { get; set; }
    public byte[]? AdvertisementData { get; set; }
    public string? ManufacturerDataHex { get; set; }
}
