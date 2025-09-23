namespace DataGathering.WPF;

public class TemperaturAxis : IAxisPreprocessor
{
    public string Label => "Temperature";

    public string DataToText(float rawData)
    {
        return rawData.ToString("0°C");
    }
}
