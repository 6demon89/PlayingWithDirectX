using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts;
using DataGathering.Charts.Models;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.ViewModels;

public sealed partial class ChartWorkspaceViewModel : ObservableObject
{
    private readonly HashSet<string> _hiddenSeries = new(StringComparer.Ordinal);
    private readonly Func<DataRange, Task> _selectRangeAsync;
    private readonly Func<DateTime, DateTime, Task> _applyCustomRangeAsync;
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
    public IReadOnlyList<ChartSeriesType> ChartTypeOptions { get; } =
    [
        ChartSeriesType.Line,
        ChartSeriesType.Area,
        ChartSeriesType.StepLine,
        ChartSeriesType.StepArea,
        ChartSeriesType.Scatter,
        ChartSeriesType.Bar,
        ChartSeriesType.Stem,
        ChartSeriesType.Spline
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveZoomDisplay))]
    [NotifyPropertyChangedFor(nameof(ActivePointCountDisplay))]
    [NotifyPropertyChangedFor(nameof(IsTemperatureTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsHumidityTabSelected))]
    private int _selectedTabIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTodayRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsWeekRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsAllRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsCustomRangeSelected))]
    private DataRange _selectedRange = DataRange.Today;

    [ObservableProperty]
    private DateTime? _customFromDate = DateTime.Today.AddDays(-1);

    [ObservableProperty]
    private string _customFromTimeText = "00:00:00";

    [ObservableProperty]
    private DateTime? _customToDate = DateTime.Today;

    [ObservableProperty]
    private string _customToTimeText = "23:59:59";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomRangeError))]
    private string _customRangeError = string.Empty;

    [ObservableProperty]
    private string _activeRangeSummary = "Today";

    [ObservableProperty]
    private ChartSeriesType _selectedChartType = ChartSeriesType.Line;

    [ObservableProperty]
    private bool _showGrid = true;

    [ObservableProperty]
    private bool _showCrosshair = true;

    [ObservableProperty]
    private bool _showMinimap;

    [ObservableProperty]
    private bool _showPerformanceOverlay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveInteractionMode))]
    private bool _isMeasureMode;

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

    public ChartInteractionMode ActiveInteractionMode =>
        IsMeasureMode ? ChartInteractionMode.Measure : ChartInteractionMode.Navigate;

    public bool IsTemperatureTabSelected => SelectedTabIndex == 0;
    public bool IsHumidityTabSelected => SelectedTabIndex == 1;

    public bool IsTodayRangeSelected => SelectedRange is DataRange.Today or DataRange.Last24Hours or DataRange.Last12Hours;
    public bool IsWeekRangeSelected => SelectedRange == DataRange.ThisWeek;
    public bool IsAllRangeSelected => SelectedRange == DataRange.All;
    public bool IsCustomRangeSelected => SelectedRange == DataRange.Custom;
    public bool HasCustomRangeError => !string.IsNullOrEmpty(CustomRangeError);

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
        Func<DateTime, DateTime, Task> applyCustomRangeAsync,
        Action toggleInspector)
    {
        XAxisTime = xAxisTime;
        YAxisTemperature = yAxisTemperature;
        YAxisHumidity = yAxisHumidity;
        _selectRangeAsync = selectRangeAsync;
        _applyCustomRangeAsync = applyCustomRangeAsync;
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

    [RelayCommand]
    private void FitYToVisible() => ActiveRouter.RequestFitYToVisible();

    [RelayCommand]
    private void UndoZoom() => ActiveRouter.RequestUndoZoom();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectTodayAsync()
    {
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.Today);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectWeekAsync()
    {
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.ThisWeek);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectAllAsync()
    {
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.All);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ApplyCustomRangeAsync()
    {
        if (!CustomFromDate.HasValue)
        {
            CustomRangeError = "Select a valid From date";
            return;
        }

        if (!CustomToDate.HasValue)
        {
            CustomRangeError = "Select a valid To date";
            return;
        }

        if (!TryParseTimeOfDay(CustomFromTimeText, out TimeSpan fromTime))
        {
            CustomRangeError = "Invalid From time (HH:mm:ss)";
            return;
        }

        if (!TryParseTimeOfDay(CustomToTimeText, out TimeSpan toTime))
        {
            CustomRangeError = "Invalid To time (HH:mm:ss)";
            return;
        }

        DateTime fromDateTime = CustomFromDate.Value.Date + fromTime;
        DateTime toDateTime = CustomToDate.Value.Date + toTime;
        if (fromDateTime > toDateTime)
        {
            CustomRangeError = "'From' DateTime must be <= 'To' DateTime";
            return;
        }

        CustomRangeError = string.Empty;
        await _applyCustomRangeAsync(fromDateTime, toDateTime).ConfigureAwait(false);
    }

    private static bool TryParseTimeOfDay(string? raw, out TimeSpan time)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            time = TimeSpan.Zero;
            return false;
        }

        string trimmed = raw.Trim();
        if (TimeOnly.TryParseExact(
            trimmed,
            ["HH:mm:ss", "H:mm:ss", "HH:mm", "H:mm"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out TimeOnly parsed))
        {
            time = parsed.ToTimeSpan();
            return true;
        }

        time = TimeSpan.Zero;
        return false;
    }

    [RelayCommand]
    private void ToggleInspector() => _toggleInspector();
}
