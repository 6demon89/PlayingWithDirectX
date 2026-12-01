// ============================================================================
// File: ChartWorkspaceViewModel.cs
// Role in WPF MVVM Architecture:
//   ViewModel for the BLE Telemetry Chart Deck. Coordinates the 5 measurement
//   channels (Temperature, Humidity, Illumination, Voltage, RSSI), time-window
//   selectors (12h, 24h, Today, Week, All, Custom Date/Time), chart visual
//   options (series type, grid, crosshair, minimap, measure ruler, line width),
//   per-sensor visibility filtering, and pan/zoom commands via ChartCommandRouter.
// ============================================================================

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts;
using DataGathering.Charts.Models;
using DataGathering.WPF.Models;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Manages the BLE chart workspace state, channel tabs, time-range controls, custom date/time
/// validation, and chart toolbar commands.
/// Inherits <see cref="ObservableObject"/> so XAML bindings react automatically to property updates.
/// </summary>
public sealed partial class ChartWorkspaceViewModel : ObservableObject
{
    /// <summary>
    /// Set of BLE device addresses currently unchecked/hidden in the sidebar (<see cref="StringComparer.Ordinal"/>).
    /// </summary>
    private readonly HashSet<string> _hiddenSeries = new(StringComparer.Ordinal);

    /// <summary>
    /// Async callback provided by MainViewModel to reload data for a preset <see cref="DataRange"/>.
    /// </summary>
    private readonly Func<DataRange, Task> _selectRangeAsync;

    /// <summary>
    /// Async callback provided by MainViewModel to reload data for a user-defined custom DateTime window.
    /// </summary>
    private readonly Func<DateTime, DateTime, Task> _applyCustomRangeAsync;

    /// <summary>
    /// Callback to expand or collapse the bottom BLE Telegram Inspector drawer.
    /// </summary>
    private readonly Action _toggleInspector;

    /// <summary>
    /// Optional callback to load in-memory sample telemetry from the empty-state screen.
    /// </summary>
    private readonly Action? _loadSampleData;

    /// <summary>
    /// Optional callback to open the Quick Start Guide from the empty-state screen.
    /// </summary>
    private readonly Action? _openGuide;

    /// <summary>
    /// Shared X-axis preprocessor formatting Unix timestamps into readable dates/times.
    /// </summary>
    public IAxisPreprocessor XAxisTime { get; }

    /// <summary>
    /// Y-axis preprocessor for Temperature (°C).
    /// </summary>
    public IAxisPreprocessor YAxisTemperature { get; }

    /// <summary>
    /// Y-axis preprocessor for Relative Humidity (% r.h.).
    /// </summary>
    public IAxisPreprocessor YAxisHumidity { get; }

    /// <summary>
    /// Y-axis preprocessor for Ambient Illumination (lux).
    /// </summary>
    public IAxisPreprocessor YAxisIllumination { get; }

    /// <summary>
    /// Y-axis preprocessor for Energy Storage Voltage (mV).
    /// </summary>
    public IAxisPreprocessor YAxisVoltage { get; }

    /// <summary>
    /// Y-axis preprocessor for Radio Signal Strength (RSSI dBm).
    /// </summary>
    public IAxisPreprocessor YAxisRssi { get; }

    /// <summary>
    /// High-throughput observable collection of Temperature chart points bound to the GPU chart host.
    /// <see cref="BatchObservableCollection{T}"/> batches range updates into a single UI notification.
    /// </summary>
    public BatchObservableCollection<ChartItem> ChartItemsTemperature { get; } = new();

    /// <summary>
    /// Batch-observable collection of Humidity chart points.
    /// </summary>
    public BatchObservableCollection<ChartItem> ChartItemsHumidity { get; } = new();

    /// <summary>
    /// Batch-observable collection of Illumination chart points.
    /// </summary>
    public BatchObservableCollection<ChartItem> ChartItemsIllumination { get; } = new();

    /// <summary>
    /// Batch-observable collection of Capacitor Voltage chart points.
    /// </summary>
    public BatchObservableCollection<ChartItem> ChartItemsVoltage { get; } = new();

    /// <summary>
    /// Batch-observable collection of RSSI signal strength chart points.
    /// </summary>
    public BatchObservableCollection<ChartItem> ChartItemsRssi { get; } = new();

    /// <summary>
    /// Command router bridging ViewModel toolbar buttons (Zoom In/Out, Pan, Reset, Fit Y, Undo)
    /// to the native GPU chart control without holding a direct UI control reference.
    /// </summary>
    public ChartCommandRouter ChartRouter { get; } = new();

    /// <summary>
    /// Read-only view of device addresses currently hidden from the chart.
    /// </summary>
    public IReadOnlySet<string> HiddenSeriesKeys => _hiddenSeries;

    /// <summary>
    /// Available stroke thickness choices (in pixels) for the line-width selector dropdown.
    /// </summary>
    public IReadOnlyList<float> LineThicknessOptions { get; } = [1f, 2f, 3f, 5f];

    /// <summary>
    /// Available chart rendering styles (Line, Area, StepLine, Scatter, Bar, etc.).
    /// </summary>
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

    /// <summary>
    /// Zero-based index of the active metric tab (0=Temperature, 1=Humidity, 2=Illumination, 3=Voltage, 4=RSSI).
    /// Updates active collection, active Y-axis, empty-state flags, and calls <see cref="OnSelectedTabIndexChanged"/>.
    /// </summary>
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

    /// <summary>
    /// True when the BLE Telemetry workspace is currently visible; pauses/hides the native DirectX/Skia chart host
    /// when the user switches to EnOcean Live or Help.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNativeChartHost))]
    private bool _isWorkspaceActive = true;

    /// <summary>
    /// Active time-range preset (defaults to Today). Notifies all <c>Is...RangeSelected</c> pill buttons.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Is12HoursRangeSelected))]
    [NotifyPropertyChangedFor(nameof(Is24HoursRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsTodayRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsWeekRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsAllRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsCustomRangeSelected))]
    private DataRange _selectedRange = DataRange.Today;

    /// <summary>
    /// Start date chosen in the Custom range DatePicker (defaults to yesterday).
    /// </summary>
    [ObservableProperty]
    private DateTime? _customFromDate = DateTime.Today.AddDays(-1);

    /// <summary>
    /// Start time-of-day string (HH:mm:ss) for the Custom range.
    /// </summary>
    [ObservableProperty]
    private string _customFromTimeText = "00:00:00";

    /// <summary>
    /// End date chosen in the Custom range DatePicker (defaults to today).
    /// </summary>
    [ObservableProperty]
    private DateTime? _customToDate = DateTime.Today;

    /// <summary>
    /// End time-of-day string (HH:mm:ss) for the Custom range.
    /// </summary>
    [ObservableProperty]
    private string _customToTimeText = "23:59:59";

    /// <summary>
    /// Validation error message shown if custom date/time inputs are invalid or inverted.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomRangeError))]
    private string _customRangeError = string.Empty;

    /// <summary>
    /// Human-readable description of the loaded time window (e.g. "Today (2026-12-01)").
    /// </summary>
    [ObservableProperty]
    private string _activeRangeSummary = "Today";

    /// <summary>
    /// Selected visual chart style (defaults to <see cref="ChartSeriesType.Line"/>).
    /// </summary>
    [ObservableProperty]
    private ChartSeriesType _selectedChartType = ChartSeriesType.Line;

    /// <summary>
    /// Toggles background gridlines on the chart.
    /// </summary>
    [ObservableProperty]
    private bool _showGrid = true;

    /// <summary>
    /// Toggles the interactive multi-series crosshair cursor tracker.
    /// </summary>
    [ObservableProperty]
    private bool _showCrosshair = true;

    /// <summary>
    /// Toggles the overview minimap strip.
    /// </summary>
    [ObservableProperty]
    private bool _showMinimap;

    /// <summary>
    /// Toggles the GPU/FPS performance overlay HUD.
    /// </summary>
    [ObservableProperty]
    private bool _showPerformanceOverlay;

    /// <summary>
    /// When true, zooming along time automatically rescales the Y-axis to fit visible points.
    /// </summary>
    [ObservableProperty]
    private bool _autoFitYOnZoom;

    /// <summary>
    /// When true, left-dragging measures delta X/Y instead of panning the viewport.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveInteractionMode))]
    private bool _isMeasureMode;

    /// <summary>
    /// Reflects whether the bottom BLE Telegram Inspector drawer is currently open.
    /// </summary>
    [ObservableProperty]
    private bool _isInspectorVisible = true;

    /// <summary>
    /// Selected line stroke width in pixels (defaults to 2f).
    /// </summary>
    [ObservableProperty]
    private float _lineThickness = 2f;

    /// <summary>
    /// Current horizontal zoom factor text pushed back from the chart control (e.g. "1.0×").
    /// </summary>
    [ObservableProperty]
    private string _activeZoomDisplay = "1.0×";

    /// <summary>
    /// Monotonically increasing counter incremented whenever <see cref="_hiddenSeries"/> changes
    /// so the chart host knows to re-filter visible device traces.
    /// </summary>
    [ObservableProperty]
    private int _seriesFilterVersion;

    /// <summary>
    /// Translates the <see cref="IsMeasureMode"/> toggle into the chart control's <see cref="ChartInteractionMode"/> enum.
    /// </summary>
    public ChartInteractionMode ActiveInteractionMode =>
        IsMeasureMode ? ChartInteractionMode.Measure : ChartInteractionMode.Navigate;

    /// <summary>
    /// True when the Temperature tab (index 0) is active.
    /// </summary>
    public bool IsTemperatureTabSelected => SelectedTabIndex == 0;

    /// <summary>
    /// True when the Humidity tab (index 1) is active.
    /// </summary>
    public bool IsHumidityTabSelected => SelectedTabIndex == 1;

    /// <summary>
    /// True when the Illumination tab (index 2) is active.
    /// </summary>
    public bool IsIlluminationTabSelected => SelectedTabIndex == 2;

    /// <summary>
    /// True when the Voltage tab (index 3) is active.
    /// </summary>
    public bool IsVoltageTabSelected => SelectedTabIndex == 3;

    /// <summary>
    /// True when the RSSI tab (index 4) is active.
    /// </summary>
    public bool IsRssiTabSelected => SelectedTabIndex == 4;

    /// <summary>
    /// Returns the <see cref="BatchObservableCollection{T}"/> belonging to the currently selected metric tab
    /// using a C# <c>switch</c> expression.
    /// </summary>
    public BatchObservableCollection<ChartItem> ActiveChartItems => SelectedTabIndex switch
    {
        1 => ChartItemsHumidity,
        2 => ChartItemsIllumination,
        3 => ChartItemsVoltage,
        4 => ChartItemsRssi,
        _ => ChartItemsTemperature
    };

    /// <summary>
    /// Returns the Y-axis formatter/preprocessor matching the currently selected metric tab.
    /// </summary>
    public IAxisPreprocessor ActiveYAxis => SelectedTabIndex switch
    {
        1 => YAxisHumidity,
        2 => YAxisIllumination,
        3 => YAxisVoltage,
        4 => YAxisRssi,
        _ => YAxisTemperature
    };

    /// <summary>
    /// True when at least one Illumination point is loaded (used to show/highlight the Illumination tab).
    /// </summary>
    public bool HasIlluminationData => ChartItemsIllumination.Count > 0;

    /// <summary>
    /// True when at least one Voltage point is loaded.
    /// </summary>
    public bool HasVoltageData => ChartItemsVoltage.Count > 0;

    /// <summary>
    /// True when at least one RSSI point is loaded.
    /// </summary>
    public bool HasRssiData => ChartItemsRssi.Count > 0;

    /// <summary>
    /// True if the active channel tab has one or more points to plot.
    /// </summary>
    public bool HasActiveChannelData => ActiveChartItems.Count > 0;

    /// <summary>
    /// True only when the BLE workspace is active AND the current channel has data,
    /// controlling visibility of the native chart surface (an empty surface shows the overlay instead).
    /// </summary>
    public bool ShowNativeChartHost => IsWorkspaceActive && HasActiveChannelData;

    /// <summary>
    /// True when the active channel has zero points, showing the friendly empty-state card.
    /// </summary>
    public bool ShowEmptyState => !HasActiveChannelData;

    /// <summary>
    /// True when the "12h" preset is active.
    /// </summary>
    public bool Is12HoursRangeSelected => SelectedRange == DataRange.Last12Hours;

    /// <summary>
    /// True when the "24h" preset is active.
    /// </summary>
    public bool Is24HoursRangeSelected => SelectedRange == DataRange.Last24Hours;

    /// <summary>
    /// True when the "Today" preset is active.
    /// </summary>
    public bool IsTodayRangeSelected => SelectedRange == DataRange.Today;

    /// <summary>
    /// True when the "Week" preset is active.
    /// </summary>
    public bool IsWeekRangeSelected => SelectedRange == DataRange.ThisWeek;

    /// <summary>
    /// True when the "All" preset is active.
    /// </summary>
    public bool IsAllRangeSelected => SelectedRange == DataRange.All;

    /// <summary>
    /// True when the "Custom" date/time picker mode is active.
    /// </summary>
    public bool IsCustomRangeSelected => SelectedRange == DataRange.Custom;

    /// <summary>
    /// True when <see cref="CustomRangeError"/> contains a validation error message.
    /// </summary>
    public bool HasCustomRangeError => !string.IsNullOrEmpty(CustomRangeError);

    /// <summary>
    /// Formatted point count for the active chart tab (e.g. "12,500 pts").
    /// </summary>
    public string ActivePointCountDisplay => $"{ActiveChartItems.Count:N0} pts";

    /// <summary>
    /// Initializes a new <see cref="ChartWorkspaceViewModel"/> with axis preprocessors and action callbacks.
    /// </summary>
    /// <param name="xAxisTime">Time X-axis preprocessor.</param>
    /// <param name="yAxisTemperature">Temperature Y-axis preprocessor.</param>
    /// <param name="yAxisHumidity">Humidity Y-axis preprocessor.</param>
    /// <param name="selectRangeAsync">Async callback to load a preset <see cref="DataRange"/>.</param>
    /// <param name="applyCustomRangeAsync">Async callback to load a custom DateTime range.</param>
    /// <param name="toggleInspector">Callback to expand/collapse the bottom telegram inspector.</param>
    /// <param name="loadSampleData">Optional callback to load sample 24h telemetry.</param>
    /// <param name="openGuide">Optional callback to open the Quick Start Guide.</param>
    /// <param name="yAxisIllumination">Optional Illumination Y-axis (defaults to <see cref="IlluminationAxis"/>).</param>
    /// <param name="yAxisVoltage">Optional Voltage Y-axis (defaults to <see cref="VoltageAxis"/>).</param>
    /// <param name="yAxisRssi">Optional RSSI Y-axis (defaults to <see cref="RssiAxis"/>).</param>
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
        // Store required axes (creating default axes for optional channels if null via '??') and callbacks.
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

    /// <summary>
    /// Source-generated partial hook called whenever <see cref="SelectedTabIndex"/> changes.
    /// Resets zoom/pan so the newly selected metric tab frames its full range cleanly.
    /// </summary>
    /// <param name="value">Newly selected tab index.</param>
    partial void OnSelectedTabIndexChanged(int value)
    {
        // Ask the chart control to reset its viewport to 1.0x zoom for the new channel.
        ChartRouter.RequestResetView();
    }

    /// <summary>
    /// Notifies WPF bindings that data point counts and empty-state/tab-availability flags have changed
    /// after replacing or appending points in the chart collections.
    /// </summary>
    public void NotifyDataCountsChanged()
    {
        // Raise PropertyChanged for every computed property that reads .Count on the chart collections.
        OnPropertyChanged(nameof(ActivePointCountDisplay));
        OnPropertyChanged(nameof(HasIlluminationData));
        OnPropertyChanged(nameof(HasVoltageData));
        OnPropertyChanged(nameof(HasRssiData));
        OnPropertyChanged(nameof(HasActiveChannelData));
        OnPropertyChanged(nameof(ShowNativeChartHost));
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    /// <summary>
    /// Shows or hides a single BLE sensor's trace on the chart and bumps <see cref="SeriesFilterVersion"/> if changed.
    /// </summary>
    /// <param name="deviceAddress">BLE sensor address key.</param>
    /// <param name="isVisible">True to show the trace, false to hide it.</param>
    public void SetSeriesVisibility(string deviceAddress, bool isVisible)
    {
        // Add to _hiddenSeries when hidden, or remove from _hiddenSeries when visible.
        bool changed = isVisible
            ? _hiddenSeries.Remove(deviceAddress)
            : _hiddenSeries.Add(deviceAddress);

        // Only bump the filter version if the set actually changed, avoiding needless chart redraws.
        if (changed)
            SeriesFilterVersion++;
    }

    /// <summary>
    /// Clears all hidden sensor filters so every sensor trace becomes visible again.
    /// </summary>
    public void ClearHiddenSeries()
    {
        // Skip if nothing is currently hidden.
        if (_hiddenSeries.Count == 0)
            return;

        // Clear the hidden set and notify the chart control via SeriesFilterVersion.
        _hiddenSeries.Clear();
        SeriesFilterVersion++;
    }

    /// <summary>
    /// Command selecting the Temperature chart tab (index 0).
    /// </summary>
    [RelayCommand]
    private void SelectTemperatureTab() => SelectedTabIndex = 0;

    /// <summary>
    /// Command selecting the Humidity chart tab (index 1).
    /// </summary>
    [RelayCommand]
    private void SelectHumidityTab() => SelectedTabIndex = 1;

    /// <summary>
    /// Command selecting the Illumination chart tab (index 2).
    /// </summary>
    [RelayCommand]
    private void SelectIlluminationTab() => SelectedTabIndex = 2;

    /// <summary>
    /// Command selecting the Voltage chart tab (index 3).
    /// </summary>
    [RelayCommand]
    private void SelectVoltageTab() => SelectedTabIndex = 3;

    /// <summary>
    /// Command selecting the RSSI chart tab (index 4).
    /// </summary>
    [RelayCommand]
    private void SelectRssiTab() => SelectedTabIndex = 4;

    /// <summary>
    /// Command panning the chart viewport to the left (earlier in time).
    /// </summary>
    [RelayCommand]
    private void PanLeft() => ChartRouter.RequestPanLeft();

    /// <summary>
    /// Command panning the chart viewport to the right (later in time).
    /// </summary>
    [RelayCommand]
    private void PanRight() => ChartRouter.RequestPanRight();

    /// <summary>
    /// Command zooming into the center of the chart viewport.
    /// </summary>
    [RelayCommand]
    private void ZoomIn() => ChartRouter.RequestZoomIn();

    /// <summary>
    /// Command zooming out from the center of the chart viewport.
    /// </summary>
    [RelayCommand]
    private void ZoomOut() => ChartRouter.RequestZoomOut();

    /// <summary>
    /// Command resetting zoom and pan back to the full 1.0× view.
    /// </summary>
    [RelayCommand]
    private void ResetView() => ChartRouter.RequestResetView();

    /// <summary>
    /// Command scaling the Y-axis tightly around the points currently visible in the X range.
    /// </summary>
    [RelayCommand]
    private void FitYToVisible() => ChartRouter.RequestFitYToVisible();

    /// <summary>
    /// Command stepping back one entry in the chart's zoom history stack.
    /// </summary>
    [RelayCommand]
    private void UndoZoom() => ChartRouter.RequestUndoZoom();

    /// <summary>
    /// Async command selecting the Last 12 Hours preset.
    /// <c>AllowConcurrentExecutions = true</c> lets a new range click supersede an ongoing load (MainViewModel cancels the older load).
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the data load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select12HoursAsync()
    {
        // Clear any previous custom-range validation banner before loading the preset.
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.Last12Hours);
    }

    /// <summary>
    /// Async command selecting the Last 24 Hours preset.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the data load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select24HoursAsync()
    {
        // Clear custom-range errors and trigger the 24-hour load.
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.Last24Hours);
    }

    /// <summary>
    /// Async command selecting the Today preset.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the data load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectTodayAsync()
    {
        // Clear custom-range errors and trigger Today's load.
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.Today);
    }

    /// <summary>
    /// Async command selecting the This Week preset.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the data load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectWeekAsync()
    {
        // Clear custom-range errors and trigger This Week's load.
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.ThisWeek);
    }

    /// <summary>
    /// Async command selecting the All Data preset.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the data load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectAllAsync()
    {
        // Clear custom-range errors and load the full SQLite history.
        CustomRangeError = string.Empty;
        return _selectRangeAsync(DataRange.All);
    }

    /// <summary>
    /// Command switching the range ribbon to Custom mode so the user can pick start/end dates and times.
    /// </summary>
    [RelayCommand]
    private void SelectCustom()
    {
        // Reveal the custom date/time controls without loading until the user clicks Apply or a quick preset.
        CustomRangeError = string.Empty;
        SelectedRange = DataRange.Custom;
    }

    /// <summary>
    /// Async command bound to the "Show All Data" button inside the chart empty-state card.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the All Data load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShowAllDataFromEmptyAsync() => SelectAllAsync();

    /// <summary>
    /// Command bound to the "Try Sample Data" button inside the empty-state card.
    /// </summary>
    [RelayCommand]
    private void LoadSampleData() => _loadSampleData?.Invoke();

    /// <summary>
    /// Command bound to the "Quick Start Guide" button inside the empty-state card.
    /// </summary>
    [RelayCommand]
    private void OpenGuide() => _openGuide?.Invoke();

    /// <summary>
    /// Async command setting the custom window to the last 1 hour and applying it immediately.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the custom-range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetCustomLast1HourAsync() => ApplyQuickWindowAsync(DateTime.Now.AddHours(-1), DateTime.Now);

    /// <summary>
    /// Async command setting the custom window to the last 6 hours and applying it immediately.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the custom-range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetCustomLast6HoursAsync() => ApplyQuickWindowAsync(DateTime.Now.AddHours(-6), DateTime.Now);

    /// <summary>
    /// Async command setting the custom window to all of yesterday (00:00:00 to 23:59:59) and applying it immediately.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the custom-range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetCustomYesterdayAsync()
    {
        // Compute yesterday's midnight and 23:59:59 boundary.
        DateTime yesterday = DateTime.Today.AddDays(-1);
        return ApplyQuickWindowAsync(yesterday, yesterday.AddDays(1).AddSeconds(-1));
    }

    /// <summary>
    /// Populates the custom date/time input fields from <paramref name="from"/> and <paramref name="to"/>
    /// and immediately invokes <see cref="_applyCustomRangeAsync"/>.
    /// </summary>
    /// <param name="from">Start timestamp.</param>
    /// <param name="to">End timestamp.</param>
    /// <returns>A <see cref="Task"/> representing the custom-range load.</returns>
    private Task ApplyQuickWindowAsync(DateTime from, DateTime to)
    {
        // Sync the UI DatePickers and time TextBoxes with the quick-window bounds.
        CustomFromDate = from.Date;
        CustomFromTimeText = from.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        CustomToDate = to.Date;
        CustomToTimeText = to.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        CustomRangeError = string.Empty;
        return _applyCustomRangeAsync(from, to);
    }

    /// <summary>
    /// Validates the user's custom From/To dates and time-of-day strings, shows an error if invalid,
    /// and loads the requested custom window when valid.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous load operation.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ApplyCustomRangeAsync()
    {
        // Guard 1: ensure a From date was selected in the DatePicker.
        if (!CustomFromDate.HasValue)
        {
            CustomRangeError = "Select a valid From date";
            return;
        }

        // Guard 2: ensure a To date was selected in the DatePicker.
        if (!CustomToDate.HasValue)
        {
            CustomRangeError = "Select a valid To date";
            return;
        }

        // Guard 3: parse the From time-of-day string (e.g. "08:30:00").
        if (!TryParseTimeOfDay(CustomFromTimeText, out TimeSpan fromTime))
        {
            CustomRangeError = "Invalid From time (HH:mm:ss)";
            return;
        }

        // Guard 4: parse the To time-of-day string.
        if (!TryParseTimeOfDay(CustomToTimeText, out TimeSpan toTime))
        {
            CustomRangeError = "Invalid To time (HH:mm:ss)";
            return;
        }

        // Combine date + time-of-day and ensure From is not later than To.
        DateTime fromDateTime = CustomFromDate.Value.Date + fromTime;
        DateTime toDateTime = CustomToDate.Value.Date + toTime;
        if (fromDateTime > toDateTime)
        {
            CustomRangeError = "'From' DateTime must be <= 'To' DateTime";
            return;
        }

        // Validation succeeded: clear error message and await the data load.
        CustomRangeError = string.Empty;
        await _applyCustomRangeAsync(fromDateTime, toDateTime).ConfigureAwait(false);
    }

    /// <summary>
    /// Attempts to parse a 24-hour time string in <c>HH:mm:ss</c>, <c>H:mm:ss</c>, <c>HH:mm</c>, or <c>H:mm</c> format.
    /// </summary>
    /// <param name="raw">User-entered time string.</param>
    /// <param name="time">Parsed <see cref="TimeSpan"/> offset from midnight when successful.</param>
    /// <returns><c>true</c> if parsing succeeded; otherwise <c>false</c>.</returns>
    private static bool TryParseTimeOfDay(string? raw, out TimeSpan time)
    {
        // Reject null or whitespace-only inputs immediately.
        if (string.IsNullOrWhiteSpace(raw))
        {
            time = TimeSpan.Zero;
            return false;
        }

        // Trim whitespace and try exact 24-hour time formats using TimeOnly.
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

        // Parsing failed: output TimeSpan.Zero and return false.
        time = TimeSpan.Zero;
        return false;
    }

    /// <summary>
    /// Command bound to the "Inspector" toolbar toggle button; expands or collapses the bottom BLE telegram drawer.
    /// </summary>
    [RelayCommand]
    private void ToggleInspector() => _toggleInspector();
}
