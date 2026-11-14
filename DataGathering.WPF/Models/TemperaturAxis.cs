namespace DataGathering.WPF.Models;

public class TemperaturAxis : IAxisPreprocessor
{
    public string Label => "Temperature";

    public string DataToText(double rawData)
    {
        return rawData.ToString("0°C");
    }
}

public class HumidityAxis : IAxisPreprocessor
{
    public string Label => "Humidity";

    public string DataToText(double rawData)
    {
        return rawData.ToString() + "% r.h";
    }
}
