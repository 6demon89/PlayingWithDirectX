namespace DataGathering.DataContext;

public class FTDIDevice
{
    public int Id { get; set; }
    public string SerialNumber { get; set; }
    public string AppName { get; set; } = string.Empty;
    public string Frequency { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
    public string EurID { get; set; } = string.Empty;

    public List<UartData> Data { get; set; } = new();

    public override string ToString()
    {
        return $"Id:{Id}\tSerial:{SerialNumber}\tAppName:{AppName}\tFreq:{Frequency}\t" +
            $"AppVer:{AppVersion}\tEurID:{EurID}\tUartDataCount:{Data.Count}";
    }

}
