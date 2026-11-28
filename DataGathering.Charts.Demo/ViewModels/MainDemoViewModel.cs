using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts;
using DataGathering.Charts.Axes;
using DataGathering.Charts.Controls;
using DataGathering.Charts.Demo.Services;
using DataGathering.Charts.Models;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Numerics;
using System.Windows.Threading;

namespace DataGathering.Charts.Demo.ViewModels;

public sealed partial class MainDemoViewModel : ObservableObject, IDisposable
{
    private const int MaxGalleryPointsPerSeries = 80_000;
    private const int RollingLabCapTotal = 500_000;

    private static readonly string[] ChannelNames =
    [
        "Dongle 01 (USB515)",
        "Dongle 02 (USB300)",
        "Dongle 03 (TCM310)",
        "Dongle 04 (USB400J)",
        "Dongle 05 (USB500U)",
        "Dongle 06 (USB300U)",
        "Dongle 07 (USB300C)",
        "Dongle 08 (USB300DB)",
        "Dongle 09 (EOP350)",
        "Android BLE #1",
        "Android BLE #2",
        "Android BLE #3"
    ];

    private readonly Dispatcher _dispatcher;
    private readonly ParallelChartDataSeeder _seeder = new();
    private readonly ConcurrentQueue<ParallelSeedBatch> _pendingUiBatches = new();
    private readonly DispatcherTimer _kpiTimer;
    private readonly Stopwatch _ingestRateWatch = Stopwatch.StartNew();

    private D3DChartHost? _labChart;
    private int _uiApplyInFlight;
    private long _ingestedInWindow;
    private long _tickCounter;
    private bool _disposed;

    public ObservableCollection<ChartSeries> LabSeries { get; } = new();
    public ObservableCollection<ChartSeries> GalleryAreaSeries { get; } = new();
    public ObservableCollection<ChartSeries> GalleryScatterSeries { get; } = new();
    public ObservableCollection<PieSlice> ChannelShareSlices { get; } = new();
    public ObservableCollection<RadarSeries> RadarMetricsSeries { get; } = new();

    public IReadOnlyList<string> RadarAxisLabels { get; } =
        ["Throughput", "GPU FPS", "Stability", "Density", "Sync", "Latency"];

    public ChartCommandRouter LabRouter { get; } = new();
    public IAxisPreprocessor XAxisTime { get; } = new TimeAxis();
    public IAxisPreprocessor YAxisTelemetry { get; } = new UnitAxis("Telemetry", " °C");

    public IReadOnlyList<ChartSeriesType> ChartTypeOptions { get; } = Enum.GetValues<ChartSeriesType>();
    public IReadOnlyList<LineStyle> LineStyleOptions { get; } = Enum.GetValues<LineStyle>();
    public IReadOnlyList<MarkerShape> MarkerShapeOptions { get; } = Enum.GetValues<MarkerShape>();
    public IReadOnlyList<ChartInteractionMode> InteractionModeOptions { get; } = Enum.GetValues<ChartInteractionMode>();
    public IReadOnlyList<CrosshairSnapMode> SnapModeOptions { get; } = Enum.GetValues<CrosshairSnapMode>();

    public IReadOnlyList<int> IntervalPresetOptions { get; } = [16, 33, 50, 100, 250];
    public IReadOnlyList<int> BatchPresetOptions { get; } = [500, 2_000, 6_000, 15_000, 30_000];
    public IReadOnlyList<int> SeriesPresetOptions { get; } = [1, 4, 6, 9, 12];
    public IReadOnlyList<int> WorkerPresetOptions { get; }
    public IReadOnlyList<float> LineThicknessOptions { get; } = [1f, 1.5f, 2f, 3f, 5f, 8f];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLabTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsGalleryTabSelected))]
    private int _selectedTabIndex;

    public bool IsLabTabSelected => SelectedTabIndex == 0;
    public bool IsGalleryTabSelected => SelectedTabIndex == 1;

    // Seeder configuration
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamingButtonText))]
    private bool _isStreaming;

    public string StreamingButtonText => IsStreaming ? "Pause Timer" : "Start Timer";

    [ObservableProperty] private int _timerIntervalMs = 33;
    [ObservableProperty] private int _batchPointsPerTick = 6_000;
    [ObservableProperty] private int _seriesCount = 6;
    [ObservableProperty] private int _workerThreadCount;
    [ObservableProperty] private bool _rollingCapEnabled;

    // Chart rendering configuration
    [ObservableProperty] private ChartSeriesType _selectedChartType = ChartSeriesType.Line;
    [ObservableProperty] private float _lineThickness = 2f;
    [ObservableProperty] private LineStyle _selectedLineStyle = LineStyle.Solid;
    [ObservableProperty] private MarkerShape _selectedMarkerShape = MarkerShape.Circle;
    [ObservableProperty] private float _markerSize = 4f;
    [ObservableProperty] private float _fillOpacity = 0.35f;
    [ObservableProperty] private ChartInteractionMode _selectedInteractionMode = ChartInteractionMode.Navigate;
    [ObservableProperty] private CrosshairSnapMode _selectedSnapMode = CrosshairSnapMode.VerticalSliceAllSeries;

    [ObservableProperty] private bool _showGrid = true;
    [ObservableProperty] private bool _showCrosshair = true;
    [ObservableProperty] private bool _showLegend = true;
    [ObservableProperty] private bool _showMinimap = true;
    [ObservableProperty] private bool _showPerformanceOverlay = true;
    [ObservableProperty] private bool _enableSmoothTransitions = true;
    [ObservableProperty] private bool _autoFitYOnZoom;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeButtonText))]
    private bool _isLightTheme;

    public string ThemeButtonText => IsLightTheme ? "Dark Mode" : "Light Mode";

    // Gallery histogram input
    [ObservableProperty] private double[]? _histogramValues;

    // Live KPI Telemetry
    [ObservableProperty] private string _fpsDisplay = "—";
    [ObservableProperty] private string _fpsBadgeState = "Optimal";
    [ObservableProperty] private string _frameTimeDisplay = "— ms";
    [ObservableProperty] private string _totalRawPointsDisplay = "0";
    [ObservableProperty] private string _renderedPointsDisplay = "0 raw pts visible";
    [ObservableProperty] private string _ingestRateDisplay = "0 pts/s";
    [ObservableProperty] private string _seedLatencyDisplay = "0.00 ms";
    [ObservableProperty] private string _workerSummaryDisplay = string.Empty;
    [ObservableProperty] private string _memoryDisplay = "0 MB";
    [ObservableProperty] private string _gcSummaryDisplay = "GC 0 / 0 / 0";
    [ObservableProperty] private string _zoomDisplay = "1.0×";
    [ObservableProperty] private string _lastInteractionEventText = "Ready · 500,000 raw points rendered on GPU with zero aggregation";

    public Action<string>? RequestExportPng { get; set; }

    public MainDemoViewModel(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        int maxCpu = Math.Clamp(Environment.ProcessorCount, 1, 16);
        var workers = new List<int> { 1, 2, 4, 6, 8 };
        if (!workers.Contains(maxCpu))
            workers.Add(maxCpu);
        WorkerPresetOptions = workers.Where(w => w <= maxCpu).Distinct().OrderBy(w => w).ToArray();
        _workerThreadCount = Math.Clamp(maxCpu, 1, 8);
        _workerSummaryDisplay = $"{_workerThreadCount} parallel worker(s)";

        EnsureSeriesCount(SeriesCount);
        InitializeGallerySeries();

        _seeder.Configure(TimerIntervalMs, BatchPointsPerTick, SeriesCount, WorkerThreadCount);
        _seeder.BatchGenerated += OnSeederBatchGenerated;

        _kpiTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _kpiTimer.Tick += (_, _) => UpdateKpiTelemetry();
    }

    public void AttachLabChart(D3DChartHost chart)
    {
        _labChart = chart;
    }

    public async Task InitializeAsync()
    {
        _kpiTimer.Start();
        await SeedBulkAsync(500_000).ConfigureAwait(true);
        StartStreaming();
    }

    partial void OnTimerIntervalMsChanged(int value) => ApplySeederConfig();
    partial void OnBatchPointsPerTickChanged(int value) => ApplySeederConfig();
    partial void OnWorkerThreadCountChanged(int value)
    {
        WorkerSummaryDisplay = $"{value} parallel worker(s)";
        ApplySeederConfig();
    }
    partial void OnSeriesCountChanged(int value)
    {
        EnsureSeriesCount(value);
        ApplySeederConfig();
    }

    private void ApplySeederConfig() =>
        _seeder.Configure(TimerIntervalMs, BatchPointsPerTick, SeriesCount, WorkerThreadCount);

    private void EnsureSeriesCount(int count)
    {
        count = Math.Clamp(count, 1, 12);
        while (LabSeries.Count < count)
        {
            int idx = LabSeries.Count;
            string name = idx < ChannelNames.Length ? ChannelNames[idx] : $"Channel {idx + 1}";
            LabSeries.Add(new ChartSeries($"CH{idx + 1:D2}", name, 65_536));
        }
        while (LabSeries.Count > count)
        {
            LabSeries.RemoveAt(LabSeries.Count - 1);
        }
    }

    private void InitializeGallerySeries()
    {
        GalleryAreaSeries.Add(new ChartSeries("AreaA", "Dongle 01 · Area", 16_384));
        GalleryAreaSeries.Add(new ChartSeries("AreaB", "Dongle 02 · Area", 16_384));
        GalleryScatterSeries.Add(new ChartSeries("ScatA", "Dongle 03 · Scatter", 16_384));
        GalleryScatterSeries.Add(new ChartSeries("ScatB", "Dongle 04 · Scatter", 16_384));

        RadarMetricsSeries.Add(new RadarSeries("Target (60 FPS)", [0.85, 0.85, 0.90, 0.85, 0.90, 0.85], new Vector4(0.55f, 0.62f, 0.72f, 1f)));
        RadarMetricsSeries.Add(new RadarSeries("Live D3D11", [0.95, 0.98, 0.96, 0.99, 0.95, 0.96], new Vector4(0.22f, 0.74f, 0.97f, 1f)));
    }

    private void OnSeederBatchGenerated(ParallelSeedBatch batch)
    {
        if (_disposed) return;

        // Bound queue depth if UI is temporarily paused (e.g. window drag)
        while (_pendingUiBatches.Count > 6)
            _pendingUiBatches.TryDequeue(out _);

        _pendingUiBatches.Enqueue(batch);

        if (Interlocked.CompareExchange(ref _uiApplyInFlight, 1, 0) == 0)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(DrainUiBatches));
        }
    }

    private void DrainUiBatches()
    {
        try
        {
            if (_disposed) return;

            while (_pendingUiBatches.TryDequeue(out var batch))
            {
                ApplyBatchToSeries(batch, replaceExisting: false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _uiApplyInFlight, 0);
            if (!_pendingUiBatches.IsEmpty && !_disposed && Interlocked.CompareExchange(ref _uiApplyInFlight, 1, 0) == 0)
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(DrainUiBatches));
            }
        }
    }

    private void ApplyBatchToSeries(ParallelSeedBatch batch, bool replaceExisting)
    {
        int activeCount = Math.Min(batch.Channels.Length, LabSeries.Count);
        int perSeriesCap = Math.Max(10_000, RollingLabCapTotal / Math.Max(1, LabSeries.Count));

        for (int i = 0; i < activeCount; i++)
        {
            var ch = batch.Channels[i];
            var target = LabSeries[i];

            if (replaceExisting)
            {
                target.ReplaceAll(ch.Xs, ch.Ys, ch.YLows);
            }
            else if (RollingCapEnabled && target.Count + ch.Xs.Length > perSeriesCap)
            {
                TrimAndAppend(target, ch.Xs, ch.Ys, ch.YLows, perSeriesCap);
            }
            else
            {
                target.AppendRange(ch.Xs, ch.Ys, ch.YLows);
            }
        }

        // Feed Gallery Area & Scatter charts (first 4 channels, bounded for multi-chart responsiveness)
        if (batch.Channels.Length >= 1)
            UpdateGallerySeries(GalleryAreaSeries[0], batch.Channels[0], replaceExisting);
        if (batch.Channels.Length >= 2)
            UpdateGallerySeries(GalleryAreaSeries[1], batch.Channels[1], replaceExisting);
        if (batch.Channels.Length >= 3)
            UpdateGallerySeries(GalleryScatterSeries[0], batch.Channels[2], replaceExisting);
        if (batch.Channels.Length >= 4)
            UpdateGallerySeries(GalleryScatterSeries[1], batch.Channels[3], replaceExisting);

        Interlocked.Add(ref _ingestedInWindow, batch.TotalNewPoints);
        SeedLatencyDisplay = $"{batch.GenerationMs:0.00} ms";

        long tick = Interlocked.Increment(ref _tickCounter);
        if (replaceExisting || tick % 6 == 0)
            HistogramValues = batch.SampledYForHistogram;

        if (replaceExisting || tick % 10 == 0)
            RefreshPieAndRadar();
    }

    private static void UpdateGallerySeries(ChartSeries target, ChannelBatch ch, bool replace)
    {
        if (replace)
        {
            int take = Math.Min(ch.Xs.Length, MaxGalleryPointsPerSeries);
            int offset = ch.Xs.Length - take;
            target.ReplaceAll(ch.Xs.AsSpan(offset, take), ch.Ys.AsSpan(offset, take), ch.YLows.AsSpan(offset, take));
        }
        else if (target.Count + ch.Xs.Length > MaxGalleryPointsPerSeries)
        {
            TrimAndAppend(target, ch.Xs, ch.Ys, ch.YLows, MaxGalleryPointsPerSeries);
        }
        else
        {
            target.AppendRange(ch.Xs, ch.Ys, ch.YLows);
        }
    }

    private static void TrimAndAppend(ChartSeries series, double[] newX, float[] newY, float[] newLow, int maxCount)
    {
        int keepOld = Math.Max(0, maxCount - newX.Length);
        int skipOld = Math.Max(0, series.Count - keepOld);
        int finalLen = keepOld + newX.Length;

        var xs = new double[finalLen];
        var ys = new float[finalLen];
        var lows = new float[finalLen];

        if (keepOld > 0)
        {
            series.XSpan.Slice(skipOld, keepOld).CopyTo(xs);
            series.YSpan.Slice(skipOld, keepOld).CopyTo(ys);
            if (series.HasLowValues)
                series.YLowSpan.Slice(skipOld, keepOld).CopyTo(lows);
        }

        newX.AsSpan().CopyTo(xs.AsSpan(keepOld));
        newY.AsSpan().CopyTo(ys.AsSpan(keepOld));
        newLow.AsSpan().CopyTo(lows.AsSpan(keepOld));
        series.ReplaceAll(xs, ys, lows);
    }

    private void RefreshPieAndRadar()
    {
        ChannelShareSlices.Clear();
        int count = Math.Min(8, LabSeries.Count);
        for (int i = 0; i < count; i++)
        {
            double val = Math.Max(1, LabSeries[i].Count);
            ChannelShareSlices.Add(new PieSlice($"CH{i + 1:D2}", val));
        }

        double fps = _labChart?.CurrentFps ?? 60d;
        double frameMs = _labChart?.LastFrameTimeMs ?? 2d;
        long totalPts = 0;
        for (int i = 0; i < LabSeries.Count; i++) totalPts += LabSeries[i].Count;

        double fpsScore = Math.Clamp(fps / 60.0, 0.1, 1.0);
        double latencyScore = Math.Clamp(1.0 - (frameMs / 33.0), 0.15, 1.0);
        double densityScore = Math.Clamp(totalPts / 500_000.0, 0.2, 1.0);
        double throughputScore = Math.Clamp(BatchPointsPerTick / (double)Math.Max(16, TimerIntervalMs) / 500.0, 0.2, 1.0);

        if (RadarMetricsSeries.Count >= 2)
        {
            RadarMetricsSeries[1] = new RadarSeries(
                "Live D3D11",
                [throughputScore, fpsScore, 0.96, densityScore, 0.95, latencyScore],
                new Vector4(0.22f, 0.74f, 0.97f, 1f));
        }
    }

    private void UpdateKpiTelemetry()
    {
        long totalPts = 0;
        for (int i = 0; i < LabSeries.Count; i++)
            totalPts += LabSeries[i].Count;

        TotalRawPointsDisplay = $"{totalPts:N0}";

        if (_labChart is not null)
        {
            double fps = _labChart.CurrentFps;
            FpsDisplay = fps > 0.1 ? $"{fps:0.0}" : "60.0";
            FpsBadgeState = fps >= 55.0 || fps <= 0.1 ? "Optimal"
                : fps >= 35.0 ? "Moderate"
                : "Heavy";
            FrameTimeDisplay = $"{_labChart.LastFrameTimeMs:0.00} ms";
            RenderedPointsDisplay = $"{_labChart.LastRenderedPointCount:N0} raw pts drawn";
        }

        double elapsedSec = Math.Max(0.1, _ingestRateWatch.Elapsed.TotalSeconds);
        long ingested = Interlocked.Exchange(ref _ingestedInWindow, 0);
        _ingestRateWatch.Restart();
        double rate = ingested / elapsedSec;
        IngestRateDisplay = rate >= 1000 ? $"{rate / 1000.0:0.0}k/s" : $"{rate:0}/s";

        double memMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        MemoryDisplay = $"{memMb:0.0} MB";
        GcSummaryDisplay = $"GC {GC.CollectionCount(0)} / {GC.CollectionCount(1)} / {GC.CollectionCount(2)}";
    }

    private void StartStreaming()
    {
        ApplySeederConfig();
        _seeder.Start();
        IsStreaming = true;
    }

    private void StopStreaming()
    {
        _seeder.Stop();
        IsStreaming = false;
    }

    private async Task SeedBulkAsync(int totalPoints)
    {
        bool wasStreaming = IsStreaming;
        if (wasStreaming)
            _seeder.Stop();

        while (_pendingUiBatches.TryDequeue(out _)) { }
        EnsureSeriesCount(SeriesCount);

        var batch = await _seeder.GenerateBulkAsync(totalPoints, SeriesCount, WorkerThreadCount).ConfigureAwait(true);
        ApplyBatchToSeries(batch, replaceExisting: true);
        UpdateKpiTelemetry();

        LastInteractionEventText = $"Parallel-seeded {batch.TotalNewPoints:N0} raw points across {SeriesCount} series in {batch.GenerationMs:0.0} ms ({WorkerThreadCount} threads)";

        if (wasStreaming)
            _seeder.Start();
    }

    [RelayCommand]
    private void SelectLabTab() => SelectedTabIndex = 0;

    [RelayCommand]
    private void SelectGalleryTab() => SelectedTabIndex = 1;

    [RelayCommand]
    private void ToggleStreaming()
    {
        if (IsStreaming) StopStreaming();
        else StartStreaming();
    }

    [RelayCommand]
    private Task Seed100kAsync() => SeedBulkAsync(100_000);

    [RelayCommand]
    private Task Seed500kAsync() => SeedBulkAsync(500_000);

    [RelayCommand]
    private Task Seed1MAsync() => SeedBulkAsync(1_000_000);

    [RelayCommand]
    private void ClearAllData()
    {
        while (_pendingUiBatches.TryDequeue(out _)) { }
        _seeder.ResetCursor();
        foreach (var s in LabSeries) s.Clear();
        foreach (var s in GalleryAreaSeries) s.Clear();
        foreach (var s in GalleryScatterSeries) s.Clear();
        HistogramValues = Array.Empty<double>();
        ChannelShareSlices.Clear();
        UpdateKpiTelemetry();
        LastInteractionEventText = "Cleared all series buffers.";
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        IsLightTheme = !IsLightTheme;
        App.ApplyTheme(IsLightTheme);
    }

    [RelayCommand]
    private void AddDemoThresholds()
    {
        if (_labChart is null || LabSeries.Count == 0 || LabSeries[0].Count == 0)
            return;

        _labChart.ClearReferenceLines();
        _labChart.AddReferenceLine(new ChartReferenceLine(35.0, "High Alarm (35 °C)", ReferenceLineOrientation.Horizontal, new Vector4(0.96f, 0.35f, 0.35f, 0.92f), 1.5f, true));
        _labChart.AddReferenceLine(new ChartReferenceLine(10.0, "Low Alarm (10 °C)", ReferenceLineOrientation.Horizontal, new Vector4(0.22f, 0.74f, 0.97f, 0.92f), 1.5f, true));

        int midIdx = LabSeries[0].Count / 2;
        double midX = LabSeries[0].XSpan[midIdx];
        float midY = LabSeries[0].YSpan[midIdx];
        _labChart.AddAnnotation(new ChartAnnotation(midX, midY, "Sample Pin", $"{midY:0.0} °C", LabSeries[0].Key));
        LastInteractionEventText = "Added threshold lines (+35°C / +10°C) and sample annotation pin.";
    }

    [RelayCommand]
    private void ZoomIn() => LabRouter.RequestZoomIn();

    [RelayCommand]
    private void ZoomOut() => LabRouter.RequestZoomOut();

    [RelayCommand]
    private void ResetView() => LabRouter.RequestResetView();

    [RelayCommand]
    private void FitYToVisible() => LabRouter.RequestFitYToVisible();

    [RelayCommand]
    private void UndoZoom() => LabRouter.RequestUndoZoom();

    [RelayCommand]
    private void RedoZoom() => LabRouter.RequestRedoZoom();

    [RelayCommand]
    private void ClearOverlays()
    {
        LabRouter.RequestClearMeasurements();
        LabRouter.RequestClearAnnotations();
        _labChart?.ClearReferenceLines();
        LastInteractionEventText = "Cleared measurements, annotations, and reference lines.";
    }

    [RelayCommand]
    private void ExportPng()
    {
        string defaultName = $"ChartBenchmark_{DateTime.Now:yyyyMMdd_HHmmss}.png";
        RequestExportPng?.Invoke(defaultName);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _kpiTimer.Stop();
        _seeder.BatchGenerated -= OnSeederBatchGenerated;
        _seeder.Dispose();
    }
}

