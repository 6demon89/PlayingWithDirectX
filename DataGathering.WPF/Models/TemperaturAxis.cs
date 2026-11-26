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

public class IlluminationAxis : IAxisPreprocessor
{
    public string Label => "Illumination";

    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0 lx") : string.Empty;

    public string DataToText(double rawData, double visibleSpan) =>
        double.IsFinite(rawData) ? rawData.ToString("0 lx") : string.Empty;
}

public class VoltageAxis : IAxisPreprocessor
{
    public string Label => "Battery Voltage";

    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0 mV") : string.Empty;

    public string DataToText(double rawData, double visibleSpan) =>
        double.IsFinite(rawData) ? rawData.ToString("0 mV") : string.Empty;
}

public class RssiAxis : IAxisPreprocessor
{
    public string Label => "Signal (RSSI)";

    public string DataToText(double rawData) =>
        double.IsFinite(rawData) ? rawData.ToString("0 dBm") : string.Empty;

    public string DataToText(double rawData, double visibleSpan) =>
        double.IsFinite(rawData) ? rawData.ToString("0 dBm") : string.Empty;
}
