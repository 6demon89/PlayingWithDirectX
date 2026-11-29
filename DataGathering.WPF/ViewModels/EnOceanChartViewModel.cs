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

public sealed partial class EnOceanChartMetricTabViewModel : ObservableObject
{
    public string MetricKey { get; }
    public string DisplayName { get; }
    public string Unit { get; }
    public IAxisPreprocessor Axis { get; }
    public bool IsDiscrete { get; }

    [ObservableProperty] private int _pointCount;
    [ObservableProperty] private int _senderCount;
    [ObservableProperty] private bool _isSelected;

    public string BadgeText => DisplayName;
    public string TooltipText => string.IsNullOrEmpty(Unit)
        ? $"{DisplayName} · {PointCount:N0} pts across {SenderCount} sender(s)"
        : $"{DisplayName} ({Unit}) · {PointCount:N0} pts across {SenderCount} sender(s)";

    public EnOceanChartMetricTabViewModel(
        string metricKey,
        string displayName,
        string unit,
        IAxisPreprocessor axis,
        bool isDiscrete,
        int pointCount,
        int senderCount)
    {
        MetricKey = metricKey;
        DisplayName = displayName;
        Unit = unit;
        Axis = axis;
        IsDiscrete = isDiscrete;
        _pointCount = pointCount;
        _senderCount = senderCount;
    }
}

public sealed class EnOceanChartLegendItemViewModel
{
    public required string SenderId { get; init; }
    public required string DisplayName { get; init; }
    public required string SubtitleId { get; init; }
    public required SolidColorBrush SeriesBrush { get; init; }
    public required string LatestDisplay { get; init; }
    public required string MinMaxDisplay { get; init; }
    public required string PointCountDisplay { get; init; }
}

public sealed partial class EnOceanChartViewModel : ObservableObject
{
    private readonly Func<EnOceanChartRange, Task> _loadRangeAsync;
    private readonly Func<DateTime, DateTime, Task> _applyCustomRangeAsync;
    private readonly Action _selectAllSenders;
    private readonly Action _openSendersSection;
    private readonly Action _loadSampleData;

    private IReadOnlyList<EnOceanTelemetrySample> _lastSamples = Array.Empty<EnOceanTelemetrySample>();
    private IReadOnlyList<EnOceanSenderViewModel> _lastSelectedSenders = Array.Empty<EnOceanSenderViewModel>();
    private readonly Dictionary<string, (ChartSeries Series, int ColorIndex, string SenderId)> _seriesBySenderId =
        new(StringComparer.OrdinalIgnoreCase);

    public IAxisPreprocessor XAxisTime { get; } = new TimeAxis();

    public ObservableCollection<EnOceanChartMetricTabViewModel> AvailableMetrics { get; } = new();
    public ObservableCollection<ChartSeries> ActiveSeries { get; } = new();
    public ObservableCollection<EnOceanChartLegendItemViewModel> ActiveLegendItems { get; } = new();

    public ChartCommandRouter ChartRouter { get; } = new();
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

    [ObservableProperty] private IAxisPreprocessor _activeYAxis = new NumericAxis();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActivePointCountDisplay))]
    private EnOceanChartMetricTabViewModel? _selectedMetric;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Is12HoursRangeSelected))]
    [NotifyPropertyChangedFor(nameof(Is24HoursRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsTodayRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsWeekRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsAllRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsLiveOnlyRangeSelected))]
    [NotifyPropertyChangedFor(nameof(IsCustomRangeSelected))]
    private EnOceanChartRange _selectedRange = EnOceanChartRange.All;

    [ObservableProperty] private DateTime? _customFromDate = DateTime.Today.AddDays(-1);
    [ObservableProperty] private string _customFromTimeText = "00:00:00";
    [ObservableProperty] private DateTime? _customToDate = DateTime.Today;
    [ObservableProperty] private string _customToTimeText = "23:59:59";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomRangeError))]
    private string _customRangeError = string.Empty;

    [ObservableProperty] private string _activeRangeSummary = "All Stored + Live";
    [ObservableProperty] private string _dataSourceSummary = "No data loaded yet";

    [ObservableProperty] private ChartSeriesType _selectedChartType = ChartSeriesType.Line;
    [ObservableProperty] private bool _showGrid = true;
    [ObservableProperty] private bool _showCrosshair = true;
    [ObservableProperty] private bool _showMinimap;
    [ObservableProperty] private bool _showPerformanceOverlay;
    [ObservableProperty] private bool _autoFitYOnZoom = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveInteractionMode))]
    private bool _isMeasureMode;

    [ObservableProperty] private float _lineThickness = 2f;
    [ObservableProperty] private string _activeZoomDisplay = "1.0×";
    [ObservableProperty] private bool _isLoadingHistory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNativeChartHost))]
    private bool _isWorkspaceActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNativeChartHost))]
    private bool _isChartsSectionSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoSendersEmptyState))]
    [NotifyPropertyChangedFor(nameof(ShowNoDataEmptyState))]
    private bool _hasSelectedSenders;

    public bool HasActiveChannelData => ActiveSeries.Count > 0;
    public bool ShowNativeChartHost => IsWorkspaceActive && IsChartsSectionSelected && HasActiveChannelData;
    public bool ShowNoSendersEmptyState => !HasSelectedSenders;
    public bool ShowNoDataEmptyState => HasSelectedSenders && !HasActiveChannelData;

    public ChartInteractionMode ActiveInteractionMode =>
        IsMeasureMode ? ChartInteractionMode.Measure : ChartInteractionMode.Navigate;

    public bool Is12HoursRangeSelected => SelectedRange == EnOceanChartRange.Last12Hours;
    public bool Is24HoursRangeSelected => SelectedRange == EnOceanChartRange.Last24Hours;
    public bool IsTodayRangeSelected => SelectedRange == EnOceanChartRange.Today;
    public bool IsWeekRangeSelected => SelectedRange == EnOceanChartRange.ThisWeek;
    public bool IsAllRangeSelected => SelectedRange == EnOceanChartRange.All;
    public bool IsLiveOnlyRangeSelected => SelectedRange == EnOceanChartRange.LiveOnly;
    public bool IsCustomRangeSelected => SelectedRange == EnOceanChartRange.Custom;
    public bool HasCustomRangeError => !string.IsNullOrEmpty(CustomRangeError);

    public string ActivePointCountDisplay
    {
        get
        {
            int count = 0;
            for (int i = 0; i < ActiveSeries.Count; i++)
                count += ActiveSeries[i].Count;
            return $"{count:N0} pts";
        }
    }

    public EnOceanChartViewModel(
        Func<EnOceanChartRange, Task> loadRangeAsync,
        Func<DateTime, DateTime, Task> applyCustomRangeAsync,
        Action selectAllSenders,
        Action openSendersSection,
        Action loadSampleData)
    {
        _loadRangeAsync = loadRangeAsync ?? throw new ArgumentNullException(nameof(loadRangeAsync));
        _applyCustomRangeAsync = applyCustomRangeAsync ?? throw new ArgumentNullException(nameof(applyCustomRangeAsync));
        _selectAllSenders = selectAllSenders ?? throw new ArgumentNullException(nameof(selectAllSenders));
        _openSendersSection = openSendersSection ?? throw new ArgumentNullException(nameof(openSendersSection));
        _loadSampleData = loadSampleData ?? throw new ArgumentNullException(nameof(loadSampleData));
    }

    public void RebuildFromSamples(
        IReadOnlyList<EnOceanTelemetrySample> samples,
        IReadOnlyList<EnOceanSenderViewModel> selectedSenders,
        string rangeSummary)
    {
        _lastSamples = samples ?? Array.Empty<EnOceanTelemetrySample>();
        _lastSelectedSenders = selectedSenders ?? Array.Empty<EnOceanSenderViewModel>();
        ActiveRangeSummary = rangeSummary;
        HasSelectedSenders = _lastSelectedSenders.Count > 0;

        string? preferredMetricKey = SelectedMetric?.MetricKey;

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

        var selectedLookup = new Dictionary<string, EnOceanSenderViewModel>(_lastSelectedSenders.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _lastSelectedSenders.Count; i++)
            selectedLookup[_lastSelectedSenders[i].SenderId] = _lastSelectedSenders[i];

        var metricStats = new Dictionary<string, (string DisplayName, string Unit, bool IsDiscrete, int Count, HashSet<string> Senders)>(
            StringComparer.OrdinalIgnoreCase);

        int storedCount = 0;
        int liveCount = 0;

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

        EnOceanChartMetricTabViewModel? chosen = null;
        if (!string.IsNullOrEmpty(preferredMetricKey))
        {
            chosen = AvailableMetrics.FirstOrDefault(m =>
                string.Equals(m.MetricKey, preferredMetricKey, StringComparison.OrdinalIgnoreCase));
        }
        chosen ??= AvailableMetrics.FirstOrDefault();

        ActivateMetric(chosen);

        DataSourceSummary = $"{_lastSelectedSenders.Count} sender(s) · {storedCount:N0} stored + {liveCount:N0} live pkts";
    }

    public bool AppendLiveSample(
        EnOceanTelemetrySample sample,
        EnOceanSenderViewModel sender,
        bool deferLegendUpdate = false)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(sender);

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

        if (hasNewMetric || SelectedMetric is null)
            return false;

        EnOceanMetricPoint? activePoint = null;
        for (int i = 0; i < sample.Metrics.Count; i++)
        {
            if (string.Equals(sample.Metrics[i].MetricKey, SelectedMetric.MetricKey, StringComparison.OrdinalIgnoreCase))
            {
                activePoint = sample.Metrics[i];
                break;
            }
        }

        if (activePoint is null)
            return true;

        if (_seriesBySenderId.TryGetValue(sender.SenderId, out var existing))
        {
            existing.Series.Append(sample.UnixSeconds, (float)activePoint.Value);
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

    public void RefreshLegend()
    {
        UpdateLegendFromSeries();
        OnPropertyChanged(nameof(ActivePointCountDisplay));
    }

    public void RefreshThemeColors(IReadOnlyDictionary<string, EnOceanSenderViewModel> senderLookup)
    {
        foreach (var (senderId, entry) in _seriesBySenderId)
        {
            int colorIndex = senderLookup.TryGetValue(senderId, out var s) ? s.ColorIndex : entry.ColorIndex;
            entry.Series.Color = RenderResource.Instance.GetSeriesVectorColor(colorIndex);
        }
        UpdateLegendFromSeries();
    }

    [RelayCommand]
    private void SelectMetric(EnOceanChartMetricTabViewModel? metric)
    {
        if (metric is null || ReferenceEquals(metric, SelectedMetric))
            return;

        ActivateMetric(metric);
        ChartRouter.RequestResetView();
    }

    private void ActivateMetric(EnOceanChartMetricTabViewModel? metric)
    {
        for (int i = 0; i < AvailableMetrics.Count; i++)
            AvailableMetrics[i].IsSelected = ReferenceEquals(AvailableMetrics[i], metric);

        SelectedMetric = metric;
        ActiveSeries.Clear();
        ActiveLegendItems.Clear();
        _seriesBySenderId.Clear();

        if (metric is null || _lastSelectedSenders.Count == 0 || _lastSamples.Count == 0)
        {
            ActiveYAxis = new NumericAxis();
            NotifySeriesAvailabilityChanged();
            return;
        }

        ActiveYAxis = metric.Axis;

        var selectedLookup = new Dictionary<string, EnOceanSenderViewModel>(_lastSelectedSenders.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _lastSelectedSenders.Count; i++)
            selectedLookup[_lastSelectedSenders[i].SenderId] = _lastSelectedSenders[i];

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

        var usedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _lastSelectedSenders.Count; i++)
        {
            EnOceanSenderViewModel sender = _lastSelectedSenders[i];
            if (!perSenderPoints.TryGetValue(sender.SenderId, out var pts) || pts.Count == 0)
                continue;

            if (pts.Count > 1)
                pts.Sort((a, b) => a.X.CompareTo(b.X));

            string baseLabel = sender.ChartSeriesLabel;
            string seriesKey = usedLabels.Add(baseLabel) ? baseLabel : $"{baseLabel} ({sender.SenderId})";

            var xs = new double[pts.Count];
            var ys = new float[pts.Count];
            for (int k = 0; k < pts.Count; k++)
            {
                xs[k] = pts[k].X;
                ys[k] = pts[k].Y;
            }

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

        UpdateLegendFromSeries();
        NotifySeriesAvailabilityChanged();
    }

    private void UpdateLegendFromSeries()
    {
        ActiveLegendItems.Clear();
        if (SelectedMetric is null)
            return;

        string unit = string.IsNullOrEmpty(SelectedMetric.Unit) ? string.Empty : $" {SelectedMetric.Unit}";
        for (int i = 0; i < _lastSelectedSenders.Count; i++)
        {
            EnOceanSenderViewModel sender = _lastSelectedSenders[i];
            if (!_seriesBySenderId.TryGetValue(sender.SenderId, out var entry) || entry.Series.Count == 0)
                continue;

            ReadOnlySpan<float> ys = entry.Series.YSpan;
            float min = float.MaxValue;
            float max = float.MinValue;
            for (int k = 0; k < ys.Length; k++)
            {
                float v = ys[k];
                if (v < min) min = v;
                if (v > max) max = v;
            }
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

    private void NotifySeriesAvailabilityChanged()
    {
        OnPropertyChanged(nameof(ActivePointCountDisplay));
        OnPropertyChanged(nameof(HasActiveChannelData));
        OnPropertyChanged(nameof(ShowNativeChartHost));
        OnPropertyChanged(nameof(ShowNoSendersEmptyState));
        OnPropertyChanged(nameof(ShowNoDataEmptyState));
    }

    [RelayCommand] private void PanLeft() => ChartRouter.RequestPanLeft();
    [RelayCommand] private void PanRight() => ChartRouter.RequestPanRight();
    [RelayCommand] private void ZoomIn() => ChartRouter.RequestZoomIn();
    [RelayCommand] private void ZoomOut() => ChartRouter.RequestZoomOut();
    [RelayCommand] private void ResetView() => ChartRouter.RequestResetView();
    [RelayCommand] private void FitYToVisible() => ChartRouter.RequestFitYToVisible();
    [RelayCommand] private void UndoZoom() => ChartRouter.RequestUndoZoom();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select12HoursAsync()
    {
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.Last12Hours);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Select24HoursAsync()
    {
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.Last24Hours);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectTodayAsync()
    {
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.Today);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectWeekAsync()
    {
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.ThisWeek);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectAllAsync()
    {
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.All);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectLiveOnlyAsync()
    {
        CustomRangeError = string.Empty;
        return _loadRangeAsync(EnOceanChartRange.LiveOnly);
    }

    [RelayCommand]
    private void SelectCustom()
    {
        CustomRangeError = string.Empty;
        SelectedRange = EnOceanChartRange.Custom;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RefreshHistoryAsync() => _loadRangeAsync(SelectedRange);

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

    [RelayCommand]
    private void SelectAllSenders() => _selectAllSenders();

    [RelayCommand]
    private void OpenSendersSection() => _openSendersSection();

    [RelayCommand]
    private void LoadSampleData() => _loadSampleData();

    private static bool TryParseTimeOfDay(string? raw, out TimeSpan time)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            time = TimeSpan.Zero;
            return false;
        }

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

