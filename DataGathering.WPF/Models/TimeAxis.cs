namespace DataGathering.WPF.Models;

public class TimeAxis : IAxisPreprocessor
{
    public string Label => "Time";

    public string DataToText(double rawData)
    {
        DateTime dateTime = DateTime.UtcNow;
        DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        dateTime = epoch.AddSeconds(rawData).ToLocalTime();
        return dateTime.ToString("HH:mm:ss");
    }
}
