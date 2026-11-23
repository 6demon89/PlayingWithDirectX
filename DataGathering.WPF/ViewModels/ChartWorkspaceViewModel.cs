using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.ViewModels;

public sealed partial class ChartWorkspaceViewModel : ObservableObject
{
    private readonly HashSet<string> _hiddenSeries = new(StringComparer.Ordinal);

    public IAxisPreprocessor XAxisTime { get; }
    public IAxisPreprocessor YAxisTemperature { get; }
    public IAxisPreprocessor YAxisHumidity { get; }

    public BatchObservableCollection<ChartItem> ChartItemsTemperature { get; } = new();
    public BatchObservableCollection<ChartItem> ChartItemsHumidity { get; } = new();

    public ChartCommandRouter TemperatureRouter { get; } = new();
    public ChartCommandRouter HumidityRouter { get; } = new();

    public IReadOnlySet<string> HiddenSeriesKeys => _hiddenSeries;
    public IReadOnlyList<float> LineThicknessOptions { get; } = [1f, 2f, 3f, 5f];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveZoomDisplay))]
    [NotifyPropertyChangedFor(nameof(ActivePointCountDisplay))]
    private int _selectedTabIndex;

    [ObservableProperty]
    private bool _showGrid = true;

    [ObservableProperty]
    private bool _showCrosshair = true;

    [ObservableProperty]
    private bool _showLegend = true;

    [ObservableProperty]
    private float _lineThickness = 2f;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveZoomDisplay))]
    private string _temperatureZoomDisplay = "1.0×";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveZoomDisplay))]
    private string _humidityZoomDisplay = "1.0×";

    [ObservableProperty]
    private int _seriesFilterVersion;

    public string ActiveZoomDisplay => SelectedTabIndex == 0 ? TemperatureZoomDisplay : HumidityZoomDisplay;

    public string ActivePointCountDisplay => SelectedTabIndex == 0
        ? $"{ChartItemsTemperature.Count:N0} pts"
        : $"{ChartItemsHumidity.Count:N0} pts";

    private ChartCommandRouter ActiveRouter => SelectedTabIndex == 0 ? TemperatureRouter : HumidityRouter;

    public ChartWorkspaceViewModel(
        IAxisPreprocessor xAxisTime,
        IAxisPreprocessor yAxisTemperature,
        IAxisPreprocessor yAxisHumidity)
    {
        XAxisTime = xAxisTime;
        YAxisTemperature = yAxisTemperature;
        YAxisHumidity = yAxisHumidity;
    }

    public void NotifyDataCountsChanged() => OnPropertyChanged(nameof(ActivePointCountDisplay));

    public void SetSeriesVisibility(string deviceAddress, bool isVisible)
    {
        bool changed = isVisible
            ? _hiddenSeries.Remove(deviceAddress)
            : _hiddenSeries.Add(deviceAddress);

        if (changed)
            SeriesFilterVersion++;
    }

    public void ClearHiddenSeries()
    {
        if (_hiddenSeries.Count == 0)
            return;

        _hiddenSeries.Clear();
        SeriesFilterVersion++;
    }

    [RelayCommand]
    private void ZoomIn() => ActiveRouter.RequestZoomIn();

    [RelayCommand]
    private void ZoomOut() => ActiveRouter.RequestZoomOut();

    [RelayCommand]
    private void ResetView() => ActiveRouter.RequestResetView();
}

