namespace DataGathering.DataContext;

public class BleAdvertisement
{
    public int Id { get; set; }
    public DateTime RecievedAt { get; set; } = DateTime.Now;
    public string? DeviceAddress { get; set; }
    public int Rssi { get; set; }
    public byte[]? AdvertisementData { get; set; }
    public string? ManufacturerDataHex { get; set; }
}
