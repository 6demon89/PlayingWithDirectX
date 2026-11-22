namespace DataGathering.WPF.Models;

public class TimeAxis : IAxisPreprocessor
{
    public string Label => "Time";

    public string DataToText(double rawData)
    {
        DateTime dateTime = DateTime.UnixEpoch.AddSeconds(rawData).ToLocalTime();
        return dateTime.ToString("HH:mm:ss");
    }
}
