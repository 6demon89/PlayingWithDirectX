using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.ViewModels;

public sealed partial class TelemetrySummaryViewModel : ObservableObject
{
    private Action<int>? _selectChannel;

    [ObservableProperty] private string _temperature = "—";
    [ObservableProperty] private string _temperatureLow = "—";
    [ObservableProperty] private string _temperatureHigh = "—";
    [ObservableProperty] private string _temperatureTooltip = "Latest Temperature";

    [ObservableProperty] private string _humidity = "—";
    [ObservableProperty] private string _humidityLow = "—";
    [ObservableProperty] private string _humidityHigh = "—";
    [ObservableProperty] private string _humidityTooltip = "Latest Relative Humidity";

    [ObservableProperty] private string _illumination = "—";
    [ObservableProperty] private bool _hasIlluminationData;
    [ObservableProperty] private string _illuminationTooltip = "Latest Ambient Illumination";

    [ObservableProperty] private string _voltage = "—";
    [ObservableProperty] private bool _hasVoltageData;
    [ObservableProperty] private string _voltageTooltip = "Latest Solar/Storage Capacitor Voltage";

    [ObservableProperty] private string _lastUpdateTime = "Never";
    [ObservableProperty] private int _totalTemperaturePoints;
    [ObservableProperty] private int _totalHumidityPoints;
    [ObservableProperty] private int _activeSensorCount;
    [ObservableProperty] private string _totalPointsDisplay = "0";
    [ObservableProperty] private string _activeRangeLabel = "Today";

    [ObservableProperty] private bool _isTemperatureSelected = true;
    [ObservableProperty] private bool _isHumiditySelected;
    [ObservableProperty] private bool _isIlluminationSelected;
    [ObservableProperty] private bool _isVoltageSelected;
    [ObservableProperty] private bool _isRssiSelected;

    public void ConfigureChannelCallback(Action<int> selectChannel)
    {
        _selectChannel = selectChannel;
    }

    public void SetActiveChannel(int tabIndex)
    {
        IsTemperatureSelected = tabIndex == 0;
        IsHumiditySelected = tabIndex == 1;
        IsIlluminationSelected = tabIndex == 2;
        IsVoltageSelected = tabIndex == 3;
        IsRssiSelected = tabIndex == 4;
    }

    [RelayCommand]
    private void SelectTemperature() => _selectChannel?.Invoke(0);

    [RelayCommand]
    private void SelectHumidity() => _selectChannel?.Invoke(1);

    [RelayCommand]
    private void SelectIllumination() => _selectChannel?.Invoke(2);

    [RelayCommand]
    private void SelectVoltage() => _selectChannel?.Invoke(3);

    public void Update(
        SensorStatistics temperatureStats,
        SensorStatistics humidityStats,
        SensorStatistics illuminationStats,
        SensorStatistics voltageStats,
        int totalChartPoints,
        int sensorCount,
        DateTime updateTimestamp)
    {
        if (temperatureStats.HasData)
        {
            Temperature = string.Create(CultureInfo.InvariantCulture, $"{temperatureStats.Latest:0.00} °C");
            TemperatureLow = string.Create(CultureInfo.InvariantCulture, $"{temperatureStats.Min:0.0}°");
            TemperatureHigh = string.Create(CultureInfo.InvariantCulture, $"{temperatureStats.Max:0.0}°");
            TemperatureTooltip = string.Create(
                CultureInfo.InvariantCulture,
                $"Temperature — Latest: {temperatureStats.Latest:0.00} °C · Avg: {temperatureStats.Average:0.00} °C · Range: {temperatureStats.Min:0.00}..{temperatureStats.Max:0.00} °C (Click to chart)");
        }
        else
        {
            Temperature = "—";
            TemperatureLow = "—";
            TemperatureHigh = "—";
            TemperatureTooltip = "No temperature readings in active range";
        }

        if (humidityStats.HasData)
        {
            Humidity = string.Create(CultureInfo.InvariantCulture, $"{humidityStats.Latest:0.0} %");
            HumidityLow = string.Create(CultureInfo.InvariantCulture, $"{humidityStats.Min:0.#}%");
            HumidityHigh = string.Create(CultureInfo.InvariantCulture, $"{humidityStats.Max:0.#}%");
            HumidityTooltip = string.Create(
                CultureInfo.InvariantCulture,
                $"Humidity — Latest: {humidityStats.Latest:0.0} % r.h. · Avg: {humidityStats.Average:0.0} % · Range: {humidityStats.Min:0.#}..{humidityStats.Max:0.#} % (Click to chart)");
        }
        else
        {
            Humidity = "—";
            HumidityLow = "—";
            HumidityHigh = "—";
            HumidityTooltip = "No humidity readings in active range";
        }

        HasIlluminationData = illuminationStats.HasData;
        if (illuminationStats.HasData)
        {
            Illumination = string.Create(CultureInfo.InvariantCulture, $"{illuminationStats.Latest:0} lx");
            IlluminationTooltip = string.Create(
                CultureInfo.InvariantCulture,
                $"Illumination — Latest: {illuminationStats.Latest:0} lx · Avg: {illuminationStats.Average:0} lx · Peak: {illuminationStats.Max:0} lx (Click to chart)");
        }
        else
        {
            Illumination = "—";
            IlluminationTooltip = "No illumination readings in active range";
        }

        HasVoltageData = voltageStats.HasData;
        if (voltageStats.HasData)
        {
            Voltage = string.Create(CultureInfo.InvariantCulture, $"{voltageStats.Latest:0} mV");
            VoltageTooltip = string.Create(
                CultureInfo.InvariantCulture,
                $"Energy Storage Voltage — Latest: {voltageStats.Latest:0} mV · Avg: {voltageStats.Average:0} mV · Range: {voltageStats.Min:0}..{voltageStats.Max:0} mV (Click to chart)");
        }
        else
        {
            Voltage = "—";
            VoltageTooltip = "No voltage readings in active range";
        }

        TotalTemperaturePoints = temperatureStats.Count;
        TotalHumidityPoints = humidityStats.Count;
        ActiveSensorCount = sensorCount;
        TotalPointsDisplay = totalChartPoints.ToString("N0", CultureInfo.InvariantCulture);
        LastUpdateTime = updateTimestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
