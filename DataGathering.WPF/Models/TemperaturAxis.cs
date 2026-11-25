using DataGathering.Charts;

namespace DataGathering.WPF.Models;

public class TemperaturAxis : IAxisPreprocessor
{
    public string Label => "Temperature";

    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0.0 °C") : string.Empty;

    public string DataToText(double rawData, double visibleSpan)
    {
        if (!double.IsFinite(rawData))
            return string.Empty;

        return visibleSpan < 2d
            ? rawData.ToString("0.00 °C")
            : rawData.ToString("0.0 °C");
    }
}

public class HumidityAxis : IAxisPreprocessor
{
    public string Label => "Humidity";

    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0.0 %") : string.Empty;

    public string DataToText(double rawData, double visibleSpan)
    {
        if (!double.IsFinite(rawData))
            return string.Empty;

        return visibleSpan < 2d
            ? rawData.ToString("0.00 %")
            : rawData.ToString("0.0 %");
    }
}
