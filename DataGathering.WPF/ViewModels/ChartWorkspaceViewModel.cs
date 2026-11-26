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
    private readonly Action? _loadSampleData;
    private readonly Action? _openGuide;

    public IAxisPreprocessor XAxisTime { get; }
    public IAxisPreprocessor YAxisTemperature { get; }
    public IAxisPreprocessor YAxisHumidity { get; }
    public IAxisPreprocessor YAxisIllumination { get; }
    public IAxisPreprocessor YAxisVoltage { get; }
    public IAxisPreprocessor YAxisRssi { get; }

    public BatchObservableCollection<ChartItem> ChartItemsTemperature { get; } = new();
    public BatchObservableCollection<ChartItem> ChartItemsHumidity { get; } = new();
    public BatchObservableCollection<ChartItem> ChartItemsIllumination { get; } = new();
    public BatchObservableCollection<ChartItem> ChartItemsVoltage { get; } = new();
    public BatchObservableCollection<ChartItem> ChartItemsRssi { get; } = new();

    public ChartCommandRouter ChartRouter { get; } = new();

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
    [NotifyPropertyChangedFor(nameof(ActiveChartItems))]
    [NotifyPropertyChangedFor(nameof(ActiveYAxis))]
    [NotifyPropertyChangedFor(nameof(ActivePointCountDisplay))]
    [NotifyPropertyChangedFor(nameof(IsTemperatureTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsHumidityTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsIlluminationTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsVoltageTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsRssiTabSelected))]
    [NotifyPropertyChangedFor(nameof(HasActiveChannelData))]
    [NotifyPropertyChangedFor(nameof(ShowNativeChartHost))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private int _selectedTabIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNativeChartHost))]
    private bool _isWorkspaceActive = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Is12HoursRangeSelected))]
    [NotifyPropertyChangedFor(nameof(Is24HoursRangeSelected))]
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
    private bool _autoFitYOnZoom;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveInteractionMode))]
    private bool _isMeasureMode;

    [ObservableProperty]
    private bool _isInspectorVisible = true;

    [ObservableProperty]
    private float _lineThickness = 2f;

    [ObservableProperty]
    private string _activeZoomDisplay = "1.0×";

    [ObservableProperty]
    private int _seriesFilterVersion;

    public ChartInteractionMode ActiveInteractionMode =>
        IsMeasureMode ? ChartInteractionMode.Measure : ChartInteractionMode.Navigate;

    public bool IsTemperatureTabSelected => SelectedTabIndex == 0;
    public bool IsHumidityTabSelected => SelectedTabIndex == 1;
    public bool IsIlluminationTabSelected => SelectedTabIndex == 2;
    public bool IsVoltageTabSelected => SelectedTabIndex == 3;
    public bool IsRssiTabSelected => SelectedTabIndex == 4;

    public BatchObservableCollection<ChartItem> ActiveChartItems => SelectedTabIndex switch
    {
        1 => ChartItemsHumidity,
        2 => ChartItemsIllumination,
        3 => ChartItemsVoltage,
        4 => ChartItemsRssi,
        _ => ChartItemsTemperature
    };

    public IAxisPreprocessor ActiveYAxis => SelectedTabIndex switch
    {
        1 => YAxisHumidity,
        2 => YAxisIllumination,
        3 => YAxisVoltage,
        4 => YAxisRssi,
        _ => YAxisTemperature
    };

    public bool HasIlluminationData => ChartItemsIllumination.Count > 0;
    public bool HasVoltageData => ChartItemsVoltage.Count > 0;
    public bool HasRssiData => ChartItemsRssi.Count > 0;

    public bool HasActiveChannelData => ActiveChartItems.Count > 0;
    public bool ShowNativeChartHost => IsWorkspaceActive && HasActiveChannelData;
    public bool ShowEmptyState => !HasActiveChannelData;

    public bool Is12HoursRangeSelected => SelectedRange == DataRange.Last12Hours;
    public bool Is24HoursRangeSelected => SelectedRange == DataRange.Last24Hours;
    public bool IsTodayRangeSelected => SelectedRange == DataRange.Today;
    public bool IsWeekRangeSelected => SelectedRange == DataRange.ThisWeek;
    public bool IsAllRangeSelected => SelectedRange == DataRange.All;
    public bool IsCustomRangeSelected => SelectedRange == DataRange.Custom;
    public bool HasCustomRangeError => !string.IsNullOrEmpty(CustomRangeError);

    public string ActivePointCountDisplay => $"{ActiveChartItems.Count:N0} pts";

    public ChartWorkspaceViewModel(
        IAxisPreprocessor xAxisTime,
        IAxisPreprocessor yAxisTemperature,
        IAxisPreprocessor yAxisHumidity,
        Func<DataRange, Task> selectRangeAsync,
        Func<DateTime, DateTime, Task> applyCustomRangeAsync,
        Action toggleInspector,
        Action? loadSampleData = null,
        Action? openGuide = null,
        IAxisPreprocessor? yAxisIllumination = null,
        IAxisPreprocessor? yAxisVoltage = null,
        IAxisPreprocessor? yAxisRssi = null)
    {
        XAxisTime = xAxisTime;
        YAxisTemperature = yAxisTemperature;
        YAxisHumidity = yAxisHumidity;
        YAxisIllumination = yAxisIllumination ?? new IlluminationAxis();
        YAxisVoltage = yAxisVoltage ?? new VoltageAxis();
        YAxisRssi = yAxisRssi ?? new RssiAxis();
        _selectRangeAsync = selectRangeAsync;
        _applyCustomRangeAsync = applyCustomRangeAsync;
        _toggleInspector = toggleInspector;
        _loadSampleData = loadSampleData;
        _openGuide = openGuide;
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        ChartRouter.RequestResetView();
    }

    public void NotifyDataCountsChanged()
    {
        OnPropertyChanged(nameof(ActivePointCountDisplay));
        OnPropertyChanged(nameof(HasIlluminationData));
        OnPropertyChanged(nameof(HasVoltageData));
        OnPropertyChanged(nameof(HasRssiData));
        OnPropertyChanged(nameof(HasActiveChannelData));
        OnPropertyChanged(nameof(ShowNativeChartHost));
        OnPropertyChanged(nameof(ShowEmptyState));
    }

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
    private void SelectIlluminationTab() => SelectedTabIndex = 2;

    [RelayCommand]
    private void SelectVoltageTab() => SelectedTabIndex = 3;

    [RelayCommand]
    private void SelectRssiTab() => SelectedTabIndex = 4;

    [RelayCommand]
    private void PanLeft() => ChartRouter.RequestPanLeft();

    [RelayCommand]
    private void PanRight() => ChartRouter.RequestPanRight();

    [RelayCommand]
    private void ZoomIn() => ChartRouter.RequestZoomIn();

    [RelayCommand]
    private void ZoomOut() => ChartRouter.RequestZoomOut();

    [RelayCommand]
    private void ResetView() => ChartRouter.RequestResetView();

    [RelayCommand]
    private void FitYToVisible() => ChartRouter.RequestFitYToVisible();

    [RelayCommand]
    private void UndoZoom() => ChartRouter.RequestUndoZoom();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select12HoursAsync()
    {
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.Last12Hours);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select24HoursAsync()
    {
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.Last24Hours);
    }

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

    [RelayCommand]
    private void SelectCustom()
    {
        CustomRangeError = string.Empty;
        SelectedRange = DataRange.Custom;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShowAllDataFromEmptyAsync() => SelectAllAsync();

    [RelayCommand]
    private void LoadSampleData() => _loadSampleData?.Invoke();

    [RelayCommand]
    private void OpenGuide() => _openGuide?.Invoke();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetCustomLast1HourAsync() => ApplyQuickWindowAsync(DateTime.Now.AddHours(-1), DateTime.Now);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetCustomLast6HoursAsync() => ApplyQuickWindowAsync(DateTime.Now.AddHours(-6), DateTime.Now);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetCustomYesterdayAsync()
    {
        DateTime yesterday = DateTime.Today.AddDays(-1);
        return ApplyQuickWindowAsync(yesterday, yesterday.AddDays(1).AddSeconds(-1));
    }

    private Task ApplyQuickWindowAsync(DateTime from, DateTime to)
    {
        CustomFromDate = from.Date;
        CustomFromTimeText = from.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        CustomToDate = to.Date;
        CustomToTimeText = to.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        CustomRangeError = string.Empty;
        return _applyCustomRangeAsync(from, to);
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
