// ============================================================================
// File: TelemetrySummaryViewModel.cs
// Role in WPF MVVM Architecture:
//   ViewModel for the top KPI / summary cards in the BLE Telemetry workspace
//   (Temperature, Humidity, Illumination, Capacitor Voltage, point counts, and
//   last update time). It formats numeric SensorStatistics into human-readable
//   display strings and lets clicking a KPI card switch the active chart tab.
// ============================================================================

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Holds formatted summary readings, min/max ranges, tooltips, and selection states
/// for the BLE telemetry summary cards at the top of the dashboard.
/// Inherits from <see cref="ObservableObject"/> (from CommunityToolkit.Mvvm) so the UI
/// automatically refreshes whenever any property changes.
/// Marked <c>sealed</c> (cannot be inherited) and <c>partial</c> (so the MVVM source
/// generator can add public properties and commands in a hidden generated file).
/// </summary>
public sealed partial class TelemetrySummaryViewModel : ObservableObject
{
    /// <summary>
    /// Optional callback delegate (<c>Action&lt;int&gt;</c> means a method taking one integer channel index
    /// and returning nothing; <c>?</c> means it can be <c>null</c> before configuration).
    /// Invoked when the user clicks a summary card to jump to that chart tab.
    /// </summary>
    private Action<int>? _selectChannel;

    /// <summary>
    /// Latest formatted temperature reading (e.g. "23.45 °C", or "—" when no data).
    /// <c>[ObservableProperty]</c> generates a public <c>Temperature</c> property that raises change notifications.
    /// </summary>
    [ObservableProperty] private string _temperature = "—";

    /// <summary>
    /// Minimum temperature in the active range, shown below/beside the main reading.
    /// </summary>
    [ObservableProperty] private string _temperatureLow = "—";

    /// <summary>
    /// Maximum temperature in the active range.
    /// </summary>
    [ObservableProperty] private string _temperatureHigh = "—";

    /// <summary>
    /// Detailed hover tooltip text for the Temperature KPI card.
    /// </summary>
    [ObservableProperty] private string _temperatureTooltip = "Latest Temperature";

    /// <summary>
    /// Latest formatted relative humidity reading (e.g. "48.2 %").
    /// </summary>
    [ObservableProperty] private string _humidity = "—";

    /// <summary>
    /// Minimum humidity in the active range.
    /// </summary>
    [ObservableProperty] private string _humidityLow = "—";

    /// <summary>
    /// Maximum humidity in the active range.
    /// </summary>
    [ObservableProperty] private string _humidityHigh = "—";

    /// <summary>
    /// Detailed hover tooltip text for the Humidity KPI card.
    /// </summary>
    [ObservableProperty] private string _humidityTooltip = "Latest Relative Humidity";

    /// <summary>
    /// Latest formatted ambient light reading in lux (e.g. "420 lx").
    /// </summary>
    [ObservableProperty] private string _illumination = "—";

    /// <summary>
    /// Indicates whether at least one illumination reading exists in the active range (controls card visibility/styling).
    /// </summary>
    [ObservableProperty] private bool _hasIlluminationData;

    /// <summary>
    /// Detailed hover tooltip text for the Illumination KPI card.
    /// </summary>
    [ObservableProperty] private string _illuminationTooltip = "Latest Ambient Illumination";

    /// <summary>
    /// Latest formatted solar/storage capacitor voltage in millivolts (e.g. "3120 mV").
    /// </summary>
    [ObservableProperty] private string _voltage = "—";

    /// <summary>
    /// Indicates whether at least one voltage reading exists in the active range.
    /// </summary>
    [ObservableProperty] private bool _hasVoltageData;

    /// <summary>
    /// Detailed hover tooltip text for the Voltage KPI card.
    /// </summary>
    [ObservableProperty] private string _voltageTooltip = "Latest Solar/Storage Capacitor Voltage";

    /// <summary>
    /// Timestamp string (HH:mm:ss) of the most recent summary update, or "Never" initially.
    /// </summary>
    [ObservableProperty] private string _lastUpdateTime = "Never";

    /// <summary>
    /// Total count of temperature data points in the active time window.
    /// </summary>
    [ObservableProperty] private int _totalTemperaturePoints;

    /// <summary>
    /// Total count of humidity data points in the active time window.
    /// </summary>
    [ObservableProperty] private int _totalHumidityPoints;

    /// <summary>
    /// Number of distinct BLE sensors currently loaded.
    /// </summary>
    [ObservableProperty] private int _activeSensorCount;

    /// <summary>
    /// Formatted total point count (with thousands separators, e.g. "12,340") shown in the UI.
    /// </summary>
    [ObservableProperty] private string _totalPointsDisplay = "0";

    /// <summary>
    /// Human-readable label describing the active time window (e.g. "Today", "This Week").
    /// </summary>
    [ObservableProperty] private string _activeRangeLabel = "Today";

    /// <summary>
    /// True when Temperature (tab 0) is the active chart channel; highlights the Temperature card.
    /// </summary>
    [ObservableProperty] private bool _isTemperatureSelected = true;

    /// <summary>
    /// True when Humidity (tab 1) is the active chart channel.
    /// </summary>
    [ObservableProperty] private bool _isHumiditySelected;

    /// <summary>
    /// True when Illumination (tab 2) is the active chart channel.
    /// </summary>
    [ObservableProperty] private bool _isIlluminationSelected;

    /// <summary>
    /// True when Voltage (tab 3) is the active chart channel.
    /// </summary>
    [ObservableProperty] private bool _isVoltageSelected;

    /// <summary>
    /// True when RSSI signal strength (tab 4) is the active chart channel.
    /// </summary>
    [ObservableProperty] private bool _isRssiSelected;

    /// <summary>
    /// Registers the callback executed when a user clicks one of the summary cards to switch chart channels.
    /// </summary>
    /// <param name="selectChannel">Delegate accepting the target tab index (0=Temp, 1=Humidity, 2=Lux, 3=Voltage, 4=RSSI).</param>
    public void ConfigureChannelCallback(Action<int> selectChannel)
    {
        // Store the callback provided by MainViewModel so card clicks can switch the ChartWorkspaceViewModel tab.
        _selectChannel = selectChannel;
    }

    /// <summary>
    /// Updates the five selection boolean flags so only the card matching <paramref name="tabIndex"/> appears highlighted.
    /// </summary>
    /// <param name="tabIndex">Zero-based index of the currently selected chart channel tab.</param>
    public void SetActiveChannel(int tabIndex)
    {
        // Set each boolean to true only if tabIndex equals that channel's fixed index.
        IsTemperatureSelected = tabIndex == 0;
        IsHumiditySelected = tabIndex == 1;
        IsIlluminationSelected = tabIndex == 2;
        IsVoltageSelected = tabIndex == 3;
        IsRssiSelected = tabIndex == 4;
    }

    /// <summary>
    /// Command bound to the Temperature KPI card click; switches the chart to tab 0.
    /// <c>[RelayCommand]</c> generates a public <c>SelectTemperatureCommand</c> property for XAML binding.
    /// The <c>?.</c> operator safely invokes the delegate only if it is non-null.
    /// </summary>
    [RelayCommand]
    private void SelectTemperature() => _selectChannel?.Invoke(0);

    /// <summary>
    /// Command bound to the Humidity KPI card click; switches the chart to tab 1.
    /// </summary>
    [RelayCommand]
    private void SelectHumidity() => _selectChannel?.Invoke(1);

    /// <summary>
    /// Command bound to the Illumination KPI card click; switches the chart to tab 2.
    /// </summary>
    [RelayCommand]
    private void SelectIllumination() => _selectChannel?.Invoke(2);

    /// <summary>
    /// Command bound to the Voltage KPI card click; switches the chart to tab 3.
    /// </summary>
    [RelayCommand]
    private void SelectVoltage() => _selectChannel?.Invoke(3);

    /// <summary>
    /// Formats and applies fresh sensor statistics and totals to all summary card properties.
    /// Uses <see cref="CultureInfo.InvariantCulture"/> so decimal points always render consistently (e.g. "22.50 °C").
    /// </summary>
    /// <param name="temperatureStats">Aggregated min/max/average/latest statistics for temperature.</param>
    /// <param name="humidityStats">Aggregated statistics for relative humidity.</param>
    /// <param name="illuminationStats">Aggregated statistics for ambient illumination.</param>
    /// <param name="voltageStats">Aggregated statistics for energy storage voltage.</param>
    /// <param name="totalChartPoints">Maximum point count across active chart channels.</param>
    /// <param name="sensorCount">Number of active BLE sensors discovered.</param>
    /// <param name="updateTimestamp">Local timestamp of when this refresh occurred.</param>
    public void Update(
        SensorStatistics temperatureStats,
        SensorStatistics humidityStats,
        SensorStatistics illuminationStats,
        SensorStatistics voltageStats,
        int totalChartPoints,
        int sensorCount,
        DateTime updateTimestamp)
    {
        // Format temperature KPI values if temperature samples exist; otherwise reset to placeholder dashes.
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

        // Format humidity KPI values if humidity samples exist; otherwise reset to placeholder dashes.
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

        // Track whether illumination data is available and format the latest lux value.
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

        // Track whether voltage data is available and format the latest millivolt reading.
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

        // Update overall point counters, active sensor count, and the formatted update clock time.
        TotalTemperaturePoints = temperatureStats.Count;
        TotalHumidityPoints = humidityStats.Count;
        ActiveSensorCount = sensorCount;
        TotalPointsDisplay = totalChartPoints.ToString("N0", CultureInfo.InvariantCulture);
        LastUpdateTime = updateTimestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
