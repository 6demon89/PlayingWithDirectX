namespace DataGathering.WPF.Models;

public class TimeAxis : IAxisPreprocessor
{
    public string Label => "Time";

    public string DataToText(double rawData) => DataToText(rawData, 3600d);

    public string DataToText(double rawData, double visibleSpan)
    {
        if (!double.IsFinite(rawData))
            return string.Empty;

        DateTime dateTime = DateTime.UnixEpoch.AddSeconds(rawData).ToLocalTime();
        if (visibleSpan >= 86400d)
            return dateTime.ToString("dd.MM HH:mm");
        if (visibleSpan < 120d)
            return dateTime.ToString("HH:mm:ss.f");

        return dateTime.ToString("HH:mm:ss");
    }
}
