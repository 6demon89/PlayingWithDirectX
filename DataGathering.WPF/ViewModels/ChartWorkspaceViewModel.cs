using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.ViewModels;

public sealed partial class ChartWorkspaceViewModel : ObservableObject
{
    private readonly HashSet<string> _hiddenSeries = new(StringComparer.Ordinal);
    private readonly Func<DataRange, Task> _selectRangeAsync;
    private readonly Action _toggleInspector;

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
    [NotifyPropertyChangedFor(nameof(IsTemperatureTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsHumidityTabSelected))]
    private int _selectedTabIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Is12hRangeSelected))]
    [NotifyPropertyChangedFor(nameof(Is24hRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsWeekRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsAllRangeSelected))]
    private DataRange _selectedRange = DataRange.Last24Hours;

    [ObservableProperty]
    private bool _showGrid = true;

    [ObservableProperty]
    private bool _showCrosshair = true;

    [ObservableProperty]
    private bool _isInspectorVisible = true;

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

    public bool IsTemperatureTabSelected => SelectedTabIndex == 0;
    public bool IsHumidityTabSelected => SelectedTabIndex == 1;

    public bool Is12hRangeSelected => SelectedRange == DataRange.Last12Hours;
    public bool Is24hRangeSelected => SelectedRange is DataRange.Last24Hours or DataRange.Today;
    public bool IsWeekRangeSelected => SelectedRange == DataRange.ThisWeek;
    public bool IsAllRangeSelected => SelectedRange == DataRange.All;

    public string ActiveZoomDisplay => SelectedTabIndex == 0 ? TemperatureZoomDisplay : HumidityZoomDisplay;

    public string ActivePointCountDisplay => SelectedTabIndex == 0
        ? $"{ChartItemsTemperature.Count:N0} pts"
        : $"{ChartItemsHumidity.Count:N0} pts";

    private ChartCommandRouter ActiveRouter => SelectedTabIndex == 0 ? TemperatureRouter : HumidityRouter;

    public ChartWorkspaceViewModel(
        IAxisPreprocessor xAxisTime,
        IAxisPreprocessor yAxisTemperature,
        IAxisPreprocessor yAxisHumidity,
        Func<DataRange, Task> selectRangeAsync,
        Action toggleInspector)
    {
        XAxisTime = xAxisTime;
        YAxisTemperature = yAxisTemperature;
        YAxisHumidity = yAxisHumidity;
        _selectRangeAsync = selectRangeAsync;
        _toggleInspector = toggleInspector;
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
    private void SelectTemperatureTab() => SelectedTabIndex = 0;

    [RelayCommand]
    private void SelectHumidityTab() => SelectedTabIndex = 1;

    [RelayCommand]
    private void PanLeft() => ActiveRouter.RequestPanLeft();

    [RelayCommand]
    private void PanRight() => ActiveRouter.RequestPanRight();

    [RelayCommand]
    private void ZoomIn() => ActiveRouter.RequestZoomIn();

    [RelayCommand]
    private void ZoomOut() => ActiveRouter.RequestZoomOut();

    [RelayCommand]
    private void ResetView() => ActiveRouter.RequestResetView();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select12hAsync() => _selectRangeAsync(DataRange.Last12Hours);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select24hAsync() => _selectRangeAsync(DataRange.Last24Hours);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectWeekAsync() => _selectRangeAsync(DataRange.ThisWeek);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectAllAsync() => _selectRangeAsync(DataRange.All);

    [RelayCommand]
    private void ToggleInspector() => _toggleInspector();
}
