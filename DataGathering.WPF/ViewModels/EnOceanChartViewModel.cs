// ============================================================================
// File: EnOceanChartViewModel.cs
// Role in WPF MVVM Architecture:
//   Defines EnOceanChartViewModel, the ViewModel powering the Charts tab inside
//   the EnOcean Live workspace. It builds per-sender ChartSeries from historical
//   and live telemetry samples, appends incoming live points incrementally,
//   manages time-range presets and custom DateTime validation, and routes
//   zoom/pan commands to the GPU chart control.
// C# keywords used:
//   - "public sealed partial class": visible to WPF bindings, non-inheritable,
//     and split with CommunityToolkit.Mvvm source-generated code.
//   - "ObservableObject": base class providing INotifyPropertyChanged support.
//   - "[ObservableProperty]": generates a public notifying property from a
//     private backing field.
//   - "[RelayCommand]": generates an ICommand property for XAML button bindings.
// ============================================================================

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts;
using DataGathering.Charts.Axes;
using DataGathering.Charts.Models;
using DataGathering.Charts.Themes;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// ViewModel coordinating EnOcean telemetry charting: dynamically discovers available metric tabs,
/// builds <see cref="ChartSeries"/> per selected sender, appends live samples in real time,
/// maintains legend statistics, and handles time-window and zoom/pan commands.
/// </summary>
public sealed partial class EnOceanChartViewModel : ObservableObject
{
    /// <summary>
    /// Async callback to load historical/live samples for a preset <see cref="EnOceanChartRange"/>.
    /// </summary>
    private readonly Func<EnOceanChartRange, Task> _loadRangeAsync;

    /// <summary>
    /// Async callback to load samples for a custom DateTime window.
    /// </summary>
    private readonly Func<DateTime, DateTime, Task> _applyCustomRangeAsync;

    /// <summary>
    /// Callback invoked by the empty-state "Select All Senders" action.
    /// </summary>
    private readonly Action _selectAllSenders;

    /// <summary>
    /// Callback invoked by the empty-state "Open Senders" button to switch to the Sender Directory.
    /// </summary>
    private readonly Action _openSendersSection;

    /// <summary>
    /// Callback invoked by the empty-state "Try Sample Data" button.
    /// </summary>
    private readonly Action _loadSampleData;

    /// <summary>
    /// Cached snapshot of the most recent telemetry samples passed to <see cref="RebuildFromSamples"/>,
    /// kept so switching metric tabs does not require re-querying SQLite.
    /// </summary>
    private IReadOnlyList<EnOceanTelemetrySample> _lastSamples = Array.Empty<EnOceanTelemetrySample>();

    /// <summary>
    /// Cached snapshot of the selected senders matching <see cref="_lastSamples"/>.
    /// </summary>
    private IReadOnlyList<EnOceanSenderViewModel> _lastSelectedSenders = Array.Empty<EnOceanSenderViewModel>();

    /// <summary>
    /// Lookup mapping Sender ID (case-insensitive) to its active <see cref="ChartSeries"/>, palette color index, and ID,
    /// enabling O(1) live point appending without rebuilding the whole chart.
    /// </summary>
    private readonly Dictionary<string, (ChartSeries Series, int ColorIndex, string SenderId)> _seriesBySenderId =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Shared time X-axis preprocessor formatting Unix seconds into human-readable timestamps.
    /// </summary>
    public IAxisPreprocessor XAxisTime { get; } = new TimeAxis();

    /// <summary>
    /// Observable collection of metric tabs discovered in the current samples.
    /// </summary>
    public ObservableCollection<EnOceanChartMetricTabViewModel> AvailableMetrics { get; } = new();

    /// <summary>
    /// Observable collection of <see cref="ChartSeries"/> currently rendered on the GPU chart for the selected metric.
    /// </summary>
    public ObservableCollection<ChartSeries> ActiveSeries { get; } = new();

    /// <summary>
    /// Observable collection of legend rows summarizing each active sender's latest, min..max, and point count.
    /// </summary>
    public ObservableCollection<EnOceanChartLegendItemViewModel> ActiveLegendItems { get; } = new();

    /// <summary>
    /// Command router bridging ViewModel toolbar buttons to the native chart control.
    /// </summary>
    public ChartCommandRouter ChartRouter { get; } = new();

    /// <summary>
    /// Available stroke thickness choices (in pixels) for the line-width selector.
    /// </summary>
    public IReadOnlyList<float> LineThicknessOptions { get; } = [1f, 2f, 3f, 5f];

    /// <summary>
    /// Supported chart rendering styles (Line, Area, StepLine, Scatter, Bar, etc.).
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
    /// Y-axis preprocessor for the currently active metric tab.
    /// </summary>
    [ObservableProperty] private IAxisPreprocessor _activeYAxis = new NumericAxis();

    /// <summary>
    /// Currently selected metric tab (<c>?</c> means nullable when no metrics exist).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivePointCountDisplay))]
    private EnOceanChartMetricTabViewModel? _selectedMetric;

    /// <summary>
    /// Active time-range preset (defaults to <see cref="EnOceanChartRange.All"/>).
    /// Updates all <c>Is...RangeSelected</c> pill flags when changed.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Is12HoursRangeSelected))]
    [NotifyPropertyChangedFor(nameof(Is24HoursRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsTodayRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsWeekRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsAllRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsLiveOnlyRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsCustomRangeSelected))]
    private EnOceanChartRange _selectedRange = EnOceanChartRange.All;

    /// <summary>
    /// Custom range start date from the DatePicker.
    /// </summary>
    [ObservableProperty] private DateTime? _customFromDate = DateTime.Today.AddDays(-1);

    /// <summary>
    /// Custom range start time-of-day string (HH:mm:ss).
    /// </summary>
    [ObservableProperty] private string _customFromTimeText = "00:00:00";

    /// <summary>
    /// Custom range end date from the DatePicker.
    /// </summary>
    [ObservableProperty] private DateTime? _customToDate = DateTime.Today;

    /// <summary>
    /// Custom range end time-of-day string (HH:mm:ss).
    /// </summary>
    [ObservableProperty] private string _customToTimeText = "23:59:59";

    /// <summary>
    /// Validation error text shown if custom range inputs are missing, malformed, or inverted.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomRangeError))]
    private string _customRangeError = string.Empty;

    /// <summary>
    /// Human-readable label summarizing the active time window.
    /// </summary>
    [ObservableProperty] private string _activeRangeSummary = "All Stored + Live";

    /// <summary>
    /// Summary showing how many senders, stored packets, and live packets make up the current chart.
    /// </summary>
    [ObservableProperty] private string _dataSourceSummary = "No data loaded yet";

    /// <summary>
    /// Selected visual series type (defaults to Line; discrete metrics override this per series with StepLine).
    /// </summary>
    [ObservableProperty] private ChartSeriesType _selectedChartType = ChartSeriesType.Line;

    /// <summary>
    /// Toggles chart background gridlines.
    /// </summary>
    [ObservableProperty] private bool _showGrid = true;

    /// <summary>
    /// Toggles the multi-series crosshair cursor tracker.
    /// </summary>
    [ObservableProperty] private bool _showCrosshair = true;

    /// <summary>
    /// Toggles the overview minimap strip.
    /// </summary>
    [ObservableProperty] private bool _showMinimap;

    /// <summary>
    /// Toggles the GPU FPS performance overlay.
    /// </summary>
    [ObservableProperty] private bool _showPerformanceOverlay;

    /// <summary>
    /// When true, zooming along X automatically fits the Y-axis to visible data points.
    /// </summary>
    [ObservableProperty] private bool _autoFitYOnZoom = true;

    /// <summary>
    /// When true, left-dragging uses the Delta Ruler measure tool instead of panning.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveInteractionMode))]
    private bool _isMeasureMode;

    /// <summary>
    /// Line stroke thickness in pixels.
    /// </summary>
    [ObservableProperty] private float _lineThickness = 2f;

    /// <summary>
    /// Current horizontal zoom factor label (e.g. "1.0×").
    /// </summary>
    [ObservableProperty] private string _activeZoomDisplay = "1.0×";

    /// <summary>
    /// True while historical EnOcean samples are being loaded from SQLite.
    /// </summary>
    [ObservableProperty] private bool _isLoadingHistory;

    /// <summary>
    /// True when the EnOcean Live workspace tab is active in the main window.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNativeChartHost))]
    private bool _isWorkspaceActive;

    /// <summary>
    /// True when the "Charts" sub-section inside the EnOcean workspace is active.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNativeChartHost))]
    private bool _isChartsSectionSelected;

    /// <summary>
    /// True when at least one EnOcean sender is checked/selected in the sidebar.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoSendersEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowNoDataEmptyState))]
    private bool _hasSelectedSenders;

    /// <summary>
    /// True when the currently selected metric has at least one series with data.
    /// </summary>
    public bool HasActiveChannelData => ActiveSeries.Count > 0;

    /// <summary>
    /// True only when the EnOcean workspace is visible, the Charts sub-tab is active, AND data exists.
    /// Prevents hosting an empty native airspace surface over empty-state cards.
    /// </summary>
    public bool ShowNativeChartHost => IsWorkspaceActive && IsChartsSectionSelected && HasActiveChannelData;

    /// <summary>
    /// True when zero senders are selected, showing the "No senders selected" guidance card.
    /// </summary>
    public bool ShowNoSendersEmptyState => !HasSelectedSenders;

    /// <summary>
    /// True when senders are selected but none have plottable metrics in the active range.
    /// </summary>
    public bool ShowNoDataEmptyState => HasSelectedSenders && !HasActiveChannelData;

    /// <summary>
    /// Maps <see cref="IsMeasureMode"/> to the chart control's <see cref="ChartInteractionMode"/> enum.
    /// </summary>
    public ChartInteractionMode ActiveInteractionMode =>
        IsMeasureMode ? ChartInteractionMode.Measure : ChartInteractionMode.Navigate;

    /// <summary>
    /// True when the 12h range preset is selected.
    /// </summary>
    public bool Is12HoursRangeSelected => SelectedRange == EnOceanChartRange.Last12Hours;

    /// <summary>
    /// True when the 24h range preset is selected.
    /// </summary>
    public bool Is24HoursRangeSelected => SelectedRange == EnOceanChartRange.Last24Hours;

    /// <summary>
    /// True when the Today range preset is selected.
    /// </summary>
    public bool IsTodayRangeSelected => SelectedRange == EnOceanChartRange.Today;

    /// <summary>
    /// True when the This Week range preset is selected.
    /// </summary>
    public bool IsWeekRangeSelected => SelectedRange == EnOceanChartRange.ThisWeek;

    /// <summary>
    /// True when the All Stored + Live range preset is selected.
    /// </summary>
    public bool IsAllRangeSelected => SelectedRange == EnOceanChartRange.All;

    /// <summary>
    /// True when the Live Only (in-memory) range preset is selected.
    /// </summary>
    public bool IsLiveOnlyRangeSelected => SelectedRange == EnOceanChartRange.LiveOnly;

    /// <summary>
    /// True when the Custom date/time range mode is selected.
    /// </summary>
    public bool IsCustomRangeSelected => SelectedRange == EnOceanChartRange.Custom;

    /// <summary>
    /// True when <see cref="CustomRangeError"/> contains a non-empty validation message.
    /// </summary>
    public bool HasCustomRangeError => !string.IsNullOrEmpty(CustomRangeError);

    /// <summary>
    /// Sums the point counts across all active sender series and formats the total (e.g. "1,840 pts").
    /// </summary>
    public string ActivePointCountDisplay
    {
        get
        {
            // Sum each ChartSeries's point count for the active metric tab.
            int count = 0;
            for (int i = 0; i < ActiveSeries.Count; i++)
                count += ActiveSeries[i].Count;
            return $"{count:N0} pts";
        }
    }

    /// <summary>
    /// Initializes a new <see cref="EnOceanChartViewModel"/> with callbacks into <see cref="EnOceanWorkbenchViewModel"/>.
    /// </summary>
    /// <param name="loadRangeAsync">Async callback to reload samples for a preset range.</param>
    /// <param name="applyCustomRangeAsync">Async callback to reload samples for a custom DateTime range.</param>
    /// <param name="selectAllSenders">Callback to re-check all senders in the sidebar.</param>
    /// <param name="openSendersSection">Callback to navigate to the Sender Directory tab.</param>
    /// <param name="loadSampleData">Callback to load sample EnOcean demo data.</param>
    public EnOceanChartViewModel(
        Func<EnOceanChartRange, Task> loadRangeAsync,
        Func<DateTime, DateTime, Task> applyCustomRangeAsync,
        Action selectAllSenders,
        Action openSendersSection,
        Action loadSampleData)
    {
        // Validate all required delegates at construction time using null-coalescing throws.
        _loadRangeAsync = loadRangeAsync ?? throw new ArgumentNullException(nameof(loadRangeAsync));
        _applyCustomRangeAsync = applyCustomRangeAsync ?? throw new ArgumentNullException(nameof(applyCustomRangeAsync));
        _selectAllSenders = selectAllSenders ?? throw new ArgumentNullException(nameof(selectAllSenders));
        _openSendersSection = openSendersSection ?? throw new ArgumentNullException(nameof(openSendersSection));
        _loadSampleData = loadSampleData ?? throw new ArgumentNullException(nameof(loadSampleData));
    }

    /// <summary>
    /// Rebuilds the available metric tabs, active <see cref="ChartSeries"/>, and legend from a full
    /// batch of historical + live EnOcean telemetry samples and the currently selected senders.
    /// </summary>
    /// <param name="samples">Decoded EnOcean telemetry samples within the active range.</param>
    /// <param name="selectedSenders">Senders currently checked in the sidebar.</param>
    /// <param name="rangeSummary">Human-readable label describing the active time window.</param>
    public void RebuildFromSamples(
        IReadOnlyList<EnOceanTelemetrySample> samples,
        IReadOnlyList<EnOceanSenderViewModel> selectedSenders,
        string rangeSummary)
    {
        // Cache snapshots so switching metrics later can re-slice without re-querying SQLite.
        _lastSamples = samples ?? Array.Empty<EnOceanTelemetrySample>();
        _lastSelectedSenders = selectedSenders ?? Array.Empty<EnOceanSenderViewModel>();
        ActiveRangeSummary = rangeSummary;
        HasSelectedSenders = _lastSelectedSenders.Count > 0;

        // Remember which metric tab was selected before rebuilding so we can re-select it if still available.
        string? preferredMetricKey = SelectedMetric?.MetricKey;

        // Fast-path empty state: clear tabs, series, and legend when no senders or no samples exist.
        if (_lastSelectedSenders.Count == 0 || _lastSamples.Count == 0)
        {
            AvailableMetrics.Clear();
            SelectedMetric = null;
            ActiveSeries.Clear();
            ActiveLegendItems.Clear();
            _seriesBySenderId.Clear();
            DataSourceSummary = _lastSelectedSenders.Count == 0
                ? "Select one or more senders to build charts"
                : $"0 samples in range ({rangeSummary})";
            NotifySeriesAvailabilityChanged();
            return;
        }

        // Build a fast O(1) lookup set/dictionary of selected sender IDs.
        var selectedLookup = new Dictionary<string, EnOceanSenderViewModel>(_lastSelectedSenders.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _lastSelectedSenders.Count; i++)
            selectedLookup[_lastSelectedSenders[i].SenderId] = _lastSelectedSenders[i];

        // Aggregate point counts and distinct sender sets per metric key.
        var metricStats = new Dictionary<string, (string DisplayName, string Unit, bool IsDiscrete, int Count, HashSet<string> Senders)>(
            StringComparer.OrdinalIgnoreCase);

        int storedCount = 0;
        int liveCount = 0;

        // Scan every sample belonging to a selected sender to count stored vs live packets and discover metrics.
        for (int i = 0; i < _lastSamples.Count; i++)
        {
            EnOceanTelemetrySample sample = _lastSamples[i];
            if (!selectedLookup.ContainsKey(sample.SenderId))
                continue;

            if (sample.IsStoredHistory)
                storedCount++;
            else
                liveCount++;

            for (int m = 0; m < sample.Metrics.Count; m++)
            {
                EnOceanMetricPoint pt = sample.Metrics[m];
                if (!metricStats.TryGetValue(pt.MetricKey, out var entry))
                {
                    entry = (pt.DisplayName, pt.Unit, pt.IsDiscrete, 0, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                }

                entry.Count++;
                entry.Senders.Add(sample.SenderId);
                metricStats[pt.MetricKey] = entry;
            }
        }

        // Populate AvailableMetrics in canonical display order (Temperature, Humidity, Illumination, etc.).
        AvailableMetrics.Clear();
        foreach (var kvp in metricStats
                     .OrderBy(k => EnOceanMetricExtractor.GetSortOrder(k.Key))
                     .ThenBy(k => k.Value.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            IAxisPreprocessor axis = EnOceanMetricExtractor.CreateAxisForMetric(
                kvp.Key, kvp.Value.DisplayName, kvp.Value.Unit, kvp.Value.IsDiscrete);

            AvailableMetrics.Add(new EnOceanChartMetricTabViewModel(
                kvp.Key,
                kvp.Value.DisplayName,
                kvp.Value.Unit,
                axis,
                kvp.Value.IsDiscrete,
                kvp.Value.Count,
                kvp.Value.Senders.Count));
        }

        // Restore the user's previously chosen metric tab if still present; otherwise fall back to the first tab.
        EnOceanChartMetricTabViewModel? chosen = null;
        if (!string.IsNullOrEmpty(preferredMetricKey))
        {
            chosen = AvailableMetrics.FirstOrDefault(m =>
                string.Equals(m.MetricKey, preferredMetricKey, StringComparison.OrdinalIgnoreCase));
        }
        chosen ??= AvailableMetrics.FirstOrDefault();

        // Build ChartSeries and legend rows for the chosen metric tab.
        ActivateMetric(chosen);

        DataSourceSummary = $"{_lastSelectedSenders.Count} sender(s) · {storedCount:N0} stored + {liveCount:N0} live pkts";
    }

    /// <summary>
    /// Fast incremental path for appending a single newly arrived live sample to the active chart series
    /// without rebuilding everything. Returns <c>false</c> if a full rebuild is needed (e.g. a brand-new metric
    /// or first-time sender appeared).
    /// </summary>
    /// <param name="sample">Newly decoded live EnOcean sample.</param>
    /// <param name="sender">Sender ViewModel for the packet's originator.</param>
    /// <param name="deferLegendUpdate">When true, caller will call <see cref="RefreshLegend"/> once after a batch.</param>
    /// <returns><c>true</c> if handled incrementally (or safely ignored); <c>false</c> if caller should rebuild.</returns>
    public bool AppendLiveSample(
        EnOceanTelemetrySample sample,
        EnOceanSenderViewModel sender,
        bool deferLegendUpdate = false)
    {
        // Validate required inputs.
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(sender);

        // Ignore unchecked senders or packets without numeric/discrete chart points.
        if (!sender.IsSelected || sample.Metrics.Count == 0)
            return false;

        // If a new metric appeared that isn't in AvailableMetrics yet, signal caller or rebuild from _lastSamples
        bool hasNewMetric = false;
        for (int i = 0; i < sample.Metrics.Count; i++)
        {
            string key = sample.Metrics[i].MetricKey;
            if (!AvailableMetrics.Any(m => string.Equals(m.MetricKey, key, StringComparison.OrdinalIgnoreCase)))
            {
                hasNewMetric = true;
                break;
            }
        }

        // Request a full rebuild if a new metric tab needs to be created or nothing is selected yet.
        if (hasNewMetric || SelectedMetric is null)
            return false;

        // Look for a point matching the currently plotted metric tab.
        EnOceanMetricPoint? activePoint = null;
        for (int i = 0; i < sample.Metrics.Count; i++)
        {
            if (string.Equals(sample.Metrics[i].MetricKey, SelectedMetric.MetricKey, StringComparison.OrdinalIgnoreCase))
            {
                activePoint = sample.Metrics[i];
                break;
            }
        }

        // If this packet only carried other metrics, nothing needs to be appended to the active tab.
        if (activePoint is null)
            return true;

        // Append directly to the sender's existing ChartSeries if it already exists on the active tab.
        if (_seriesBySenderId.TryGetValue(sender.SenderId, out var existing))
        {
            existing.Series.Append(sample.UnixSeconds, (float)activePoint.Value);
            // Only draw point markers when point count is small enough to stay visually clean.
            existing.Series.ShowMarkers = existing.Series.Count <= 250;
            if (!deferLegendUpdate)
            {
                UpdateLegendFromSeries();
                OnPropertyChanged(nameof(ActivePointCountDisplay));
            }
            return true;
        }

        // Sender didn't have a series in the active metric yet — rebuild cleanly
        return false;
    }

    /// <summary>
    /// Recomputes legend statistics and total point count after batched live appends.
    /// </summary>
    public void RefreshLegend()
    {
        // Update legend rows and notify the active point counter badge.
        UpdateLegendFromSeries();
        OnPropertyChanged(nameof(ActivePointCountDisplay));
    }

    /// <summary>
    /// Updates every active <see cref="ChartSeries"/> color and legend brush after a Light/Dark theme change.
    /// </summary>
    /// <param name="senderLookup">Dictionary mapping Sender ID to its <see cref="EnOceanSenderViewModel"/>.</param>
    public void RefreshThemeColors(IReadOnlyDictionary<string, EnOceanSenderViewModel> senderLookup)
    {
        // Re-apply theme-aware GPU vector colors to each plotted series, then refresh the legend brushes.
        foreach (var (senderId, entry) in _seriesBySenderId)
        {
            int colorIndex = senderLookup.TryGetValue(senderId, out var s) ? s.ColorIndex : entry.ColorIndex;
            entry.Series.Color = RenderResource.Instance.GetSeriesVectorColor(colorIndex);
        }
        UpdateLegendFromSeries();
    }

    /// <summary>
    /// Command bound to metric tab buttons; switches the chart to the clicked metric and resets zoom/pan.
    /// </summary>
    /// <param name="metric">The metric tab that was clicked.</param>
    [RelayCommand]
    private void SelectMetric(EnOceanChartMetricTabViewModel? metric)
    {
        // Ignore null or redundant clicks on the already-selected tab.
        if (metric is null || ReferenceEquals(metric, SelectedMetric))
            return;

        // Rebuild ActiveSeries for the new metric and reset the chart viewport to fit it.
        ActivateMetric(metric);
        ChartRouter.RequestResetView();
    }

    /// <summary>
    /// Slices <see cref="_lastSamples"/> for <paramref name="metric"/>, builds sorted <see cref="ChartSeries"/>
    /// per sender, updates <see cref="ActiveYAxis"/>, and refreshes the legend.
    /// </summary>
    /// <param name="metric">Metric tab to activate, or <c>null</c> to clear the chart.</param>
    private void ActivateMetric(EnOceanChartMetricTabViewModel? metric)
    {
        // Update IsSelected highlight state across all metric tabs.
        for (int i = 0; i < AvailableMetrics.Count; i++)
            AvailableMetrics[i].IsSelected = ReferenceEquals(AvailableMetrics[i], metric);

        SelectedMetric = metric;
        ActiveSeries.Clear();
        ActiveLegendItems.Clear();
        _seriesBySenderId.Clear();

        // If nothing is selected or there are no samples/senders, reset Y-axis and notify empty-state bindings.
        if (metric is null || _lastSelectedSenders.Count == 0 || _lastSamples.Count == 0)
        {
            ActiveYAxis = new NumericAxis();
            NotifySeriesAvailabilityChanged();
            return;
        }

        // Switch the Y-axis preprocessor to match the selected metric's scale and unit formatting.
        ActiveYAxis = metric.Axis;

        // Build a fast lookup of selected sender IDs.
        var selectedLookup = new Dictionary<string, EnOceanSenderViewModel>(_lastSelectedSenders.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _lastSelectedSenders.Count; i++)
            selectedLookup[_lastSelectedSenders[i].SenderId] = _lastSelectedSenders[i];

        // Collect (UnixSeconds, Value) pairs grouped by SenderId for the chosen metric.
        var perSenderPoints = new Dictionary<string, List<(double X, float Y)>>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < _lastSamples.Count; i++)
        {
            EnOceanTelemetrySample sample = _lastSamples[i];
            if (!selectedLookup.ContainsKey(sample.SenderId))
                continue;

            for (int m = 0; m < sample.Metrics.Count; m++)
            {
                EnOceanMetricPoint pt = sample.Metrics[m];
                if (!string.Equals(pt.MetricKey, metric.MetricKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!perSenderPoints.TryGetValue(sample.SenderId, out var list))
                {
                    list = new List<(double X, float Y)>();
                    perSenderPoints[sample.SenderId] = list;
                }
                list.Add((sample.UnixSeconds, (float)pt.Value));
                break;
            }
        }

        // Convert each sender's point list into a sorted ChartSeries with a unique legend/series key.
        var usedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _lastSelectedSenders.Count; i++)
        {
            EnOceanSenderViewModel sender = _lastSelectedSenders[i];
            if (!perSenderPoints.TryGetValue(sender.SenderId, out var pts) || pts.Count == 0)
                continue;

            // Sort chronologically by X (Unix timestamp) so lines never zig-zag backward in time.
            if (pts.Count > 1)
                pts.Sort((a, b) => a.X.CompareTo(b.X));

            // Disambiguate duplicate sender aliases by appending the Sender ID if needed.
            string baseLabel = sender.ChartSeriesLabel;
            string seriesKey = usedLabels.Add(baseLabel) ? baseLabel : $"{baseLabel} ({sender.SenderId})";

            // Copy tuples into parallel primitive arrays expected by ChartSeries.ReplaceAll.
            var xs = new double[pts.Count];
            var ys = new float[pts.Count];
            for (int k = 0; k < pts.Count; k++)
            {
                xs[k] = pts[k].X;
                ys[k] = pts[k].Y;
            }

            // Create the ChartSeries with theme color, marker threshold, and StepLine override for discrete states.
            var chartSeries = new ChartSeries(seriesKey, seriesKey, Math.Max(32, pts.Count))
            {
                Color = RenderResource.Instance.GetSeriesVectorColor(sender.ColorIndex),
                ShowMarkers = pts.Count <= 250,
                ChartType = metric.IsDiscrete ? ChartSeriesType.StepLine : null
            };
            chartSeries.ReplaceAll(xs, ys);

            ActiveSeries.Add(chartSeries);
            _seriesBySenderId[sender.SenderId] = (chartSeries, sender.ColorIndex, sender.SenderId);
        }

        // Populate legend rows and notify UI visibility/count bindings.
        UpdateLegendFromSeries();
        NotifySeriesAvailabilityChanged();
    }

    /// <summary>
    /// Scans each active <see cref="ChartSeries"/> to compute min, max, latest, and point count
    /// for <see cref="ActiveLegendItems"/>.
    /// </summary>
    private void UpdateLegendFromSeries()
    {
        // Rebuild the legend list from scratch to match the current ActiveSeries.
        ActiveLegendItems.Clear();
        if (SelectedMetric is null)
            return;

        string unit = string.IsNullOrEmpty(SelectedMetric.Unit) ? string.Empty : $" {SelectedMetric.Unit}";
        for (int i = 0; i < _lastSelectedSenders.Count; i++)
        {
            EnOceanSenderViewModel sender = _lastSelectedSenders[i];
            if (!_seriesBySenderId.TryGetValue(sender.SenderId, out var entry) || entry.Series.Count == 0)
                continue;

            // ReadOnlySpan<float> provides zero-copy direct access to the series's Y values.
            ReadOnlySpan<float> ys = entry.Series.YSpan;
            float min = float.MaxValue;
            float max = float.MinValue;
            for (int k = 0; k < ys.Length; k++)
            {
                float v = ys[k];
                if (v < min) min = v;
                if (v > max) max = v;
            }
            // C# index-from-end operator (^1) gets the final (most recent) Y value.
            float latest = ys[^1];

            string fmt = SelectedMetric.IsDiscrete ? "0" : "0.##";
            string latestText = string.Create(CultureInfo.InvariantCulture, $"{latest.ToString(fmt, CultureInfo.InvariantCulture)}{unit}");
            string minMaxText = string.Create(CultureInfo.InvariantCulture, $"{min.ToString(fmt, CultureInfo.InvariantCulture)}..{max.ToString(fmt, CultureInfo.InvariantCulture)}{unit}");

            ActiveLegendItems.Add(new EnOceanChartLegendItemViewModel
            {
                SenderId = sender.SenderId,
                DisplayName = sender.DisplayName,
                SubtitleId = sender.HasAlias ? sender.SenderId : string.Empty,
                SeriesBrush = sender.SeriesBrush,
                LatestDisplay = latestText,
                MinMaxDisplay = minMaxText,
                PointCountDisplay = $"{entry.Series.Count:N0} pts"
            });
        }
    }

    /// <summary>
    /// Raises <see cref="ObservableObject.OnPropertyChanged(string?)"/> for all computed visibility and count properties.
    /// </summary>
    private void NotifySeriesAvailabilityChanged()
    {
        // Notify WPF bindings that series count and empty-state/host visibility flags need re-evaluation.
        OnPropertyChanged(nameof(ActivePointCountDisplay));
        OnPropertyChanged(nameof(HasActiveChannelData));
        OnPropertyChanged(nameof(ShowNativeChartHost));
        OnPropertyChanged(nameof(ShowNoSendersEmptyState));
        OnPropertyChanged(nameof(ShowNoDataEmptyState));
    }

    /// <summary>Command panning the EnOcean chart left.</summary>
    [RelayCommand] private void PanLeft() => ChartRouter.RequestPanLeft();
    /// <summary>Command panning the EnOcean chart right.</summary>
    [RelayCommand] private void PanRight() => ChartRouter.RequestPanRight();
    /// <summary>Command zooming into the EnOcean chart.</summary>
    [RelayCommand] private void ZoomIn() => ChartRouter.RequestZoomIn();
    /// <summary>Command zooming out of the EnOcean chart.</summary>
    [RelayCommand] private void ZoomOut() => ChartRouter.RequestZoomOut();
    /// <summary>Command resetting zoom/pan to 1.0×.</summary>
    [RelayCommand] private void ResetView() => ChartRouter.RequestResetView();
    /// <summary>Command fitting the Y-axis to currently visible data points.</summary>
    [RelayCommand] private void FitYToVisible() => ChartRouter.RequestFitYToVisible();
    /// <summary>Command undoing the last zoom step.</summary>
    [RelayCommand] private void UndoZoom() => ChartRouter.RequestUndoZoom();

    /// <summary>
    /// Async command loading the last 12 hours of EnOcean telemetry.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select12HoursAsync()
    {
        // Clear any custom validation error and request the 12-hour preset.
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.Last12Hours);
    }

    /// <summary>
    /// Async command loading the last 24 hours of EnOcean telemetry.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select24HoursAsync()
    {
        // Clear any custom validation error and request the 24-hour preset.
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.Last24Hours);
    }

    /// <summary>
    /// Async command loading Today's EnOcean telemetry.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectTodayAsync()
    {
        // Clear any custom validation error and request Today's preset.
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.Today);
    }

    /// <summary>
    /// Async command loading This Week's EnOcean telemetry.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectWeekAsync()
    {
        // Clear any custom validation error and request This Week's preset.
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.ThisWeek);
    }

    /// <summary>
    /// Async command loading all stored SQLite history plus live EnOcean samples.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectAllAsync()
    {
        // Clear any custom validation error and request the All preset.
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.All);
    }

    /// <summary>
    /// Async command switching the chart to show only in-memory live packets from the current session.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the range switch.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectLiveOnlyAsync()
    {
        // Clear any custom validation error and request Live Only mode.
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.LiveOnly);
    }

    /// <summary>
    /// Command activating Custom date/time picker mode without immediately querying.
    /// </summary>
    [RelayCommand]
    private void SelectCustom()
    {
        // Reveal the custom DatePickers and time fields.
        CustomRangeError = string.Empty;
        SelectedRange = EnOceanChartRange.Custom;
    }

    /// <summary>
    /// Async command reloading the currently selected time range from storage.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the reload.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RefreshHistoryAsync() => _loadRangeAsync(SelectedRange);

    /// <summary>
    /// Async command setting the custom window to the last 1 hour and loading it immediately.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the custom-range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetCustomLast1HourAsync() => ApplyQuickWindowAsync(DateTime.Now.AddHours(-1), DateTime.Now);

    /// <summary>
    /// Async command setting the custom window to the last 6 hours and loading it immediately.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the custom-range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetCustomLast6HoursAsync() => ApplyQuickWindowAsync(DateTime.Now.AddHours(-6), DateTime.Now);

    /// <summary>
    /// Async command setting the custom window to all of yesterday and loading it immediately.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the custom-range load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetCustomYesterdayAsync()
    {
        // Compute yesterday's 00:00:00..23:59:59 boundaries.
        DateTime yesterday = DateTime.Today.AddDays(-1);
        return ApplyQuickWindowAsync(yesterday, yesterday.AddDays(1).AddSeconds(-1));
    }

    /// <summary>
    /// Updates the custom Date/Time UI properties to match <paramref name="from"/>..<paramref name="to"/>
    /// and executes <see cref="_applyCustomRangeAsync"/>.
    /// </summary>
    /// <param name="from">Start timestamp.</param>
    /// <param name="to">End timestamp.</param>
    /// <returns>A <see cref="Task"/> representing the load.</returns>
    private Task ApplyQuickWindowAsync(DateTime from, DateTime to)
    {
        // Synchronize the UI fields before triggering the custom range query.
        CustomFromDate = from.Date;
        CustomFromTimeText = from.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        CustomToDate = to.Date;
        CustomToTimeText = to.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        CustomRangeError = string.Empty;
        return _applyCustomRangeAsync(from, to);
    }

    /// <summary>
    /// Validates the user's custom From/To date and time inputs and triggers <see cref="_applyCustomRangeAsync"/>.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ApplyCustomRangeAsync()
    {
        // Validate From date, To date, From time, To time, and chronological ordering.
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

        // Validation passed: clear error banner and load the custom range.
        CustomRangeError = string.Empty;
        await _applyCustomRangeAsync(fromDateTime, toDateTime).ConfigureAwait(false);
    }

    /// <summary>Command bound to the empty-state "Select All Senders" button.</summary>
    [RelayCommand]
    private void SelectAllSenders() => _selectAllSenders();

    /// <summary>Command bound to the empty-state "Open Sender Directory" button.</summary>
    [RelayCommand]
    private void OpenSendersSection() => _openSendersSection();

    /// <summary>Command bound to the empty-state "Try Sample Data" button.</summary>
    [RelayCommand]
    private void LoadSampleData() => _loadSampleData();

    /// <summary>
    /// Parses a 24-hour time-of-day string (such as "14:30:00" or "9:05") into a <see cref="TimeSpan"/>.
    /// </summary>
    /// <param name="raw">Raw input text.</param>
    /// <param name="time">Parsed offset from midnight on success, or <see cref="TimeSpan.Zero"/> on failure.</param>
    /// <returns><c>true</c> if valid; otherwise <c>false</c>.</returns>
    private static bool TryParseTimeOfDay(string? raw, out TimeSpan time)
    {
        // Reject blank strings.
        if (string.IsNullOrWhiteSpace(raw))
        {
            time = TimeSpan.Zero;
            return false;
        }

        // Try exact 24-hour patterns using TimeOnly.
        if (TimeOnly.TryParseExact(
            raw.Trim(),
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
}

