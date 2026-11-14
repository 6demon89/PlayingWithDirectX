using System.Runtime.InteropServices;

namespace DataGathering.DataContext;

public class UartData
{
    public int Id { get; set; }
    public byte[]? RawData { get; set; }
    public DateTime RecievedAt { get; set; } = DateTime.Now;

    public int FTDIDeviceId { get; set; }
    public FTDIDevice FTDIDevice { get; set; }

    public override string ToString()
    {
        var _ = RawData is null? "No Data": Convert.ToHexString(RawData);
        return $"ID:{Id}\tRecievedAt:{RecievedAt}\tData:{_}" +
            $"FTDIID:{FTDIDeviceId}";
    }
}
