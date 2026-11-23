using CommunityToolkit.Mvvm.ComponentModel;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.ViewModels;

public sealed partial class TelemetrySummaryViewModel : ObservableObject
{
    [ObservableProperty]
    private string _temperature = "—";

    [ObservableProperty]
    private string _temperatureLow = "—";

    [ObservableProperty]
    private string _temperatureHigh = "—";

    [ObservableProperty]
    private string _humidity = "—";

    [ObservableProperty]
    private string _humidityLow = "—";

    [ObservableProperty]
    private string _humidityHigh = "—";

    [ObservableProperty]
    private string _lastUpdateTime = "Never";

    [ObservableProperty]
    private int _totalTemperaturePoints;

    [ObservableProperty]
    private int _totalHumidityPoints;

    [ObservableProperty]
    private int _activeSensorCount;

    [ObservableProperty]
    private string _totalPointsDisplay = "0";

    public void Update(
        SensorStatistics temperatureStats,
        SensorStatistics humidityStats,
        int temperaturePoints,
        int humidityPoints,
        int sensorCount,
        DateTime updateTimestamp)
    {
        if (temperatureStats.HasData)
        {
            Temperature = $"{temperatureStats.Average:0.00} °C";
            TemperatureLow = $"{temperatureStats.Min:0.00} °C";
            TemperatureHigh = $"{temperatureStats.Max:0.00} °C";
        }
        else
        {
            Temperature = "—";
            TemperatureLow = "—";
            TemperatureHigh = "—";
        }

        if (humidityStats.HasData)
        {
            Humidity = $"{humidityStats.Average:0.00} % r.h.";
            HumidityLow = $"{humidityStats.Min:0.00} % r.h.";
            HumidityHigh = $"{humidityStats.Max:0.00} % r.h.";
        }
        else
        {
            Humidity = "—";
            HumidityLow = "—";
            HumidityHigh = "—";
        }

        TotalTemperaturePoints = temperaturePoints;
        TotalHumidityPoints = humidityPoints;
        ActiveSensorCount = sensorCount;
        TotalPointsDisplay = Math.Max(temperaturePoints, humidityPoints).ToString("N0");
        LastUpdateTime = updateTimestamp.ToString("HH:mm:ss dd.MM.yyyy");
    }
}

