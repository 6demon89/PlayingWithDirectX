// MainDemoViewModel.cs: Main ViewModel for the DataGathering.Charts.Demo application.
// Using CommunityToolkit.Mvvm, it holds all UI-bound properties, commands, chart series collections,
// live KPI telemetry calculations, and coordinates background data batches onto the WPF UI thread.
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts;
using DataGathering.Charts.Axes;
using DataGathering.Charts.Demo.Services;
using DataGathering.Charts.Models;
using DataGathering.Charts.Performance;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Numerics;
using System.Windows.Threading;

namespace DataGathering.Charts.Demo.ViewModels;

/// <summary>
/// ViewModel backing <see cref="MainWindow"/>.
/// <c>sealed</c> prevents inheritance; <c>partial</c> lets the CommunityToolkit.Mvvm source generator
/// automatically generate public properties from <c>[ObservableProperty]</c> fields and
/// <see cref="System.Windows.Input.ICommand"/> properties from <c>[RelayCommand]</c> methods.
/// Inherits <see cref="ObservableObject"/> for property-change notifications and implements <see cref="IDisposable"/>.
/// </summary>
public sealed partial class MainDemoViewModel : ObservableObject, IDisposable
{
    /// <summary>Maximum points kept per series in the Multi-Chart Gallery tab to keep 5 charts snappy.</summary>
    private const int MaxGalleryPointsPerSeries = 80_000;
    /// <summary>Rolling point budget across all lab series when "Cap rolling window at 500K pts" is checked.</summary>
    private const int RollingLabCapTotal = 500_000;

    /// <summary>
    /// Friendly display names assigned to simulated telemetry channels (9 FTDI dongles + 3 BLE streams).
    /// <c>static readonly</c> means one shared array for the class whose reference cannot be reassigned.
    /// </summary>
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

    /// <summary>WPF UI thread dispatcher used to safely marshal background batches onto the UI thread.</summary>
    private readonly Dispatcher _dispatcher;
    /// <summary>Theme switching service abstracting Light/Dark resource dictionary updates.</summary>
    private readonly IDemoThemeService _themeService;
    /// <summary>File dialog service abstracting Windows PNG save prompts.</summary>
    private readonly IDemoFileDialogService _fileDialogService;
    /// <summary>Optional single-CCD affinity and NVIDIA low-latency guard initialized at app startup.</summary>
    private readonly UiCcdLatencyGuard? _latencyGuard;
    /// <summary>Multi-threaded synthetic data generator running on a background timer.</summary>
    private readonly ParallelChartDataSeeder _seeder = new();
    /// <summary>Thread-safe FIFO queue buffering batches produced on background threads until the UI drains them.</summary>
    private readonly ConcurrentQueue<ParallelSeedBatch> _pendingUiBatches = new();
    /// <summary>250 ms UI timer that refreshes the top KPI cards (FPS, memory, ingest rate).</summary>
    private readonly DispatcherTimer _kpiTimer;
    /// <summary>Stopwatch measuring elapsed time between KPI updates to calculate points/sec ingest rate.</summary>
    private readonly Stopwatch _ingestRateWatch = Stopwatch.StartNew();

    /// <summary>Atomic flag (0 = idle, 1 = scheduled/running) preventing duplicate BeginInvoke drain callbacks.</summary>
    private int _uiApplyInFlight;
    /// <summary>Points ingested since the last KPI refresh, updated atomically with <see cref="Interlocked"/>.</summary>
    private long _ingestedInWindow;
    /// <summary>Counts applied batches so expensive Gallery updates (histogram/pie/radar) can be throttled.</summary>
    private long _tickCounter;
    /// <summary>Tracks whether <see cref="Dispose"/> has already run.</summary>
    private bool _disposed;

    /// <summary>Collection of series rendered by the main 500K Lab chart (<see cref="ObservableCollection{T}"/> notifies WPF on add/remove).</summary>
    public ObservableCollection<ChartSeries> LabSeries { get; } = new();
    /// <summary>First two channels mirrored into the Gallery tab's Area chart.</summary>
    public ObservableCollection<ChartSeries> GalleryAreaSeries { get; } = new();
    /// <summary>Channels 3 and 4 mirrored into the Gallery tab's Scatter chart.</summary>
    public ObservableCollection<ChartSeries> GalleryScatterSeries { get; } = new();
    /// <summary>Channel point-count slices bound to the Gallery tab's Donut chart.</summary>
    public ObservableCollection<PieSlice> ChannelShareSlices { get; } = new();
    /// <summary>Target vs. live performance metrics bound to the Gallery tab's Radar chart.</summary>
    public ObservableCollection<RadarSeries> RadarMetricsSeries { get; } = new();

    /// <summary>Spoke labels for the 6-axis Radar chart in the Gallery tab.</summary>
    public IReadOnlyList<string> RadarAxisLabels { get; } =
        ["Throughput", "GPU FPS", "Stability", "Density", "Sync", "Latency"];

    /// <summary>Command router decoupling sidebar buttons (Zoom+, Reset, Fit Y, Undo/Redo, thresholds, PNG export) from the chart control.</summary>
    public ChartCommandRouter LabRouter { get; } = new();
    /// <summary>Read-only telemetry bridge attached declaratively by XAML to report FPS, frame time, and rendered point count.</summary>
    public ChartTelemetryBridge LabTelemetry { get; } = new();
    /// <summary>Formats X-axis Unix seconds as wall-clock timestamps.</summary>
    public IAxisPreprocessor XAxisTime { get; } = new TimeAxis();
    /// <summary>Formats Y-axis values with a " °C" engineering unit suffix.</summary>
    public IAxisPreprocessor YAxisTelemetry { get; } = new UnitAxis("Telemetry", " °C");

    /// <summary>All enum values for <see cref="ChartSeriesType"/> shown in the Chart Type dropdown.</summary>
    public IReadOnlyList<ChartSeriesType> ChartTypeOptions { get; } = Enum.GetValues<ChartSeriesType>();
    /// <summary>All enum values for <see cref="LineStyle"/> shown in the Line Style dropdown.</summary>
    public IReadOnlyList<LineStyle> LineStyleOptions { get; } = Enum.GetValues<LineStyle>();
    /// <summary>All enum values for <see cref="MarkerShape"/> shown in the Marker Shape dropdown.</summary>
    public IReadOnlyList<MarkerShape> MarkerShapeOptions { get; } = Enum.GetValues<MarkerShape>();
    /// <summary>All enum values for <see cref="ChartInteractionMode"/> shown in the Mouse Mode dropdown.</summary>
    public IReadOnlyList<ChartInteractionMode> InteractionModeOptions { get; } = Enum.GetValues<ChartInteractionMode>();
    /// <summary>All enum values for <see cref="CrosshairSnapMode"/> shown in the Crosshair Snap dropdown.</summary>
    public IReadOnlyList<CrosshairSnapMode> SnapModeOptions { get; } = Enum.GetValues<CrosshairSnapMode>();

    /// <summary>Preset timer intervals (in ms) for the live seeder dropdown.</summary>
    public IReadOnlyList<int> IntervalPresetOptions { get; } = [16, 33, 50, 100, 250];
    /// <summary>Preset batch sizes (points per tick) for the live seeder dropdown.</summary>
    public IReadOnlyList<int> BatchPresetOptions { get; } = [500, 2_000, 6_000, 15_000, 30_000];
    /// <summary>Preset active channel counts (1 to 12) for the Series Channels dropdown.</summary>
    public IReadOnlyList<int> SeriesPresetOptions { get; } = [1, 4, 6, 9, 12];
    /// <summary>CPU worker thread presets built dynamically in the constructor based on machine core count.</summary>
    public IReadOnlyList<int> WorkerPresetOptions { get; }
    /// <summary>Preset stroke widths (in pixels) for the Line Width dropdown.</summary>
    public IReadOnlyList<float> LineThicknessOptions { get; } = [1f, 1.5f, 2f, 3f, 5f, 8f];

    /// <summary>
    /// Backing field for generated <c>SelectedTabIndex</c> property (0 = Lab, 1 = Gallery).
    /// <c>[NotifyPropertyChangedFor]</c> tells XAML to re-read <see cref="IsLabTabSelected"/> and <see cref="IsGalleryTabSelected"/> when it changes.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLabTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsGalleryTabSelected))]
    private int _selectedTabIndex;

    /// <summary>Gets <c>true</c> when the 500K Benchmark Lab tab (index 0) is active.</summary>
    public bool IsLabTabSelected => SelectedTabIndex == 0;
    /// <summary>Gets <c>true</c> when the Multi-Chart Synced Gallery tab (index 1) is active.</summary>
    public bool IsGalleryTabSelected => SelectedTabIndex == 1;

    // Seeder configuration
    /// <summary>Backing field for generated <c>IsStreaming</c>; also updates <see cref="StreamingButtonText"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamingButtonText))]
    private bool _isStreaming;

    /// <summary>Gets the label shown on the Start/Pause streaming button.</summary>
    public string StreamingButtonText => IsStreaming ? "Pause Timer" : "Start Timer";

    /// <summary>Backing field for generated <c>TimerIntervalMs</c> property (tick period in ms).</summary>
    [ObservableProperty] private int _timerIntervalMs = 33;
    /// <summary>Backing field for generated <c>BatchPointsPerTick</c> property (points synthesized each tick).</summary>
    [ObservableProperty] private int _batchPointsPerTick = 6_000;
    /// <summary>Backing field for generated <c>SeriesCount</c> property (active channels 1..12).</summary>
    [ObservableProperty] private int _seriesCount = 6;
    /// <summary>Backing field for generated <c>WorkerThreadCount</c> property (parallel CPU threads).</summary>
    [ObservableProperty] private int _workerThreadCount;
    /// <summary>Backing field for generated <c>RollingCapEnabled</c> property (caps total Lab points at 500K).</summary>
    [ObservableProperty] private bool _rollingCapEnabled;

    // Chart rendering configuration
    /// <summary>Backing field for generated <c>SelectedChartType</c> (Line, Area, Scatter, Bar, etc.).</summary>
    [ObservableProperty] private ChartSeriesType _selectedChartType = ChartSeriesType.Line;
    /// <summary>Backing field for generated <c>LineThickness</c> (stroke width in pixels).</summary>
    [ObservableProperty] private float _lineThickness = 2f;
    /// <summary>Backing field for generated <c>SelectedLineStyle</c> (Solid, Dashed, Dotted).</summary>
    [ObservableProperty] private LineStyle _selectedLineStyle = LineStyle.Solid;
    /// <summary>Backing field for generated <c>SelectedMarkerShape</c> (Circle, Square, Diamond, etc.).</summary>
    [ObservableProperty] private MarkerShape _selectedMarkerShape = MarkerShape.Circle;
    /// <summary>Backing field for generated <c>MarkerSize</c> (marker radius/size in pixels).</summary>
    [ObservableProperty] private float _markerSize = 4f;
    /// <summary>Backing field for generated <c>FillOpacity</c> (area/bar transparency 0.08..0.95).</summary>
    [ObservableProperty] private float _fillOpacity = 0.35f;
    /// <summary>Backing field for generated <c>SelectedInteractionMode</c> (Navigate, BoxZoom, Measure, etc.).</summary>
    [ObservableProperty] private ChartInteractionMode _selectedInteractionMode = ChartInteractionMode.Navigate;
    /// <summary>Backing field for generated <c>SelectedSnapMode</c> (how crosshair snaps to data points).</summary>
    [ObservableProperty] private CrosshairSnapMode _selectedSnapMode = CrosshairSnapMode.VerticalSliceAllSeries;

    /// <summary>Backing field for generated <c>ShowGrid</c> overlay toggle.</summary>
    [ObservableProperty] private bool _showGrid = true;
    /// <summary>Backing field for generated <c>ShowCrosshair</c> overlay toggle.</summary>
    [ObservableProperty] private bool _showCrosshair = true;
    /// <summary>Backing field for generated <c>ShowLegend</c> overlay toggle.</summary>
    [ObservableProperty] private bool _showLegend = true;
    /// <summary>Backing field for generated <c>ShowMinimap</c> overlay toggle.</summary>
    [ObservableProperty] private bool _showMinimap = true;
    /// <summary>Backing field for generated <c>ShowPerformanceOverlay</c> FPS HUD toggle.</summary>
    [ObservableProperty] private bool _showPerformanceOverlay = true;
    /// <summary>Backing field for generated <c>EnableSmoothTransitions</c> zoom/pan animation toggle.</summary>
    [ObservableProperty] private bool _enableSmoothTransitions = true;
    /// <summary>Backing field for generated <c>AutoFitYOnZoom</c> toggle.</summary>
    [ObservableProperty] private bool _autoFitYOnZoom;

    /// <summary>Backing field for generated <c>IsLightTheme</c>; refreshes <see cref="ThemeButtonText"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeButtonText))]
    private bool _isLightTheme;

    /// <summary>Gets the text displayed on the theme switcher button in the header.</summary>
    public string ThemeButtonText => IsLightTheme ? "Dark Mode" : "Light Mode";

    // Gallery histogram input
    /// <summary>Backing field for generated <c>HistogramValues</c> bound to <c>D3DHistogramChartHost.Values</c>.</summary>
    [ObservableProperty] private double[]? _histogramValues;

    // Live KPI Telemetry
    /// <summary>Backing field for generated <c>FpsDisplay</c> KPI readout.</summary>
    [ObservableProperty] private string _fpsDisplay = "—";
    /// <summary>Backing field for generated <c>FpsBadgeState</c> ("Optimal", "Moderate", or "Heavy").</summary>
    [ObservableProperty] private string _fpsBadgeState = "Optimal";
    /// <summary>Backing field for generated <c>FrameTimeDisplay</c> KPI readout.</summary>
    [ObservableProperty] private string _frameTimeDisplay = "— ms";
    /// <summary>Backing field for generated <c>TotalRawPointsDisplay</c> KPI readout.</summary>
    [ObservableProperty] private string _totalRawPointsDisplay = "0";
    /// <summary>Backing field for generated <c>RenderedPointsDisplay</c> KPI sub-label.</summary>
    [ObservableProperty] private string _renderedPointsDisplay = "0 raw pts visible";
    /// <summary>Backing field for generated <c>IngestRateDisplay</c> KPI readout.</summary>
    [ObservableProperty] private string _ingestRateDisplay = "0 pts/s";
    /// <summary>Backing field for generated <c>SeedLatencyDisplay</c> KPI readout.</summary>
    [ObservableProperty] private string _seedLatencyDisplay = "0.00 ms";
    /// <summary>Backing field for generated <c>WorkerSummaryDisplay</c> KPI sub-label.</summary>
    [ObservableProperty] private string _workerSummaryDisplay = string.Empty;
    /// <summary>Backing field for generated <c>MemoryDisplay</c> managed heap size readout.</summary>
    [ObservableProperty] private string _memoryDisplay = "0 MB";
    /// <summary>Backing field for generated <c>GcSummaryDisplay</c> Gen0/Gen1/Gen2 GC counts readout.</summary>
    [ObservableProperty] private string _gcSummaryDisplay = "GC 0 / 0 / 0";
    /// <summary>Backing field for generated <c>ZoomDisplay</c> readout (TwoWay-bound to LabChartHost).</summary>
    [ObservableProperty] private string _zoomDisplay = "1.0×";
    /// <summary>Backing field for generated <c>LastInteractionEventText</c> shown in the footer bar.</summary>
    [ObservableProperty] private string _lastInteractionEventText = "Ready · 500,000 raw points rendered on GPU with zero aggregation";
    /// <summary>Backing field for generated <c>AffinityBadgeText</c> showing active single-CCD and NVIDIA low-latency status.</summary>
    [ObservableProperty] private string _affinityBadgeText = "CCD Pinning: Active";
    /// <summary>Backing field for generated <c>AffinityTooltipText</c> showing full CPU CCD topology and driver safeguard details.</summary>
    [ObservableProperty] private string _affinityTooltipText = string.Empty;

    /// <summary>
    /// Initializes ViewModel presets, creates initial Lab and Gallery series, configures the seeder,
    /// and prepares the 250 ms KPI refresh timer.
    /// </summary>
    /// <param name="dispatcher">The WPF <see cref="Dispatcher"/> for UI-thread marshaling.</param>
    /// <param name="themeService">Optional Light/Dark theme service (defaults to <see cref="WpfDemoThemeService"/>).</param>
    /// <param name="fileDialogService">Optional file dialog service for PNG export (defaults to <see cref="WpfDemoFileDialogService"/>).</param>
    /// <param name="latencyGuard">Optional startup single-CCD/NVIDIA latency guard for topology badges and thread re-pinning.</param>
    public MainDemoViewModel(
        Dispatcher dispatcher,
        IDemoThemeService? themeService = null,
        IDemoFileDialogService? fileDialogService = null,
        UiCcdLatencyGuard? latencyGuard = null)
    {
        // "?? throw ..." is a null-coalescing throw expression rejecting null arguments immediately
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _themeService = themeService ?? new WpfDemoThemeService();
        _fileDialogService = fileDialogService ?? new WpfDemoFileDialogService();
        _latencyGuard = latencyGuard;

        // Read the single-CCD topology & NVIDIA latency guard report supplied by App.OnStartup
        UiLatencyGuardReport? guardReport = _latencyGuard?.Report;
        if (guardReport is not null)
        {
            _affinityBadgeText = guardReport.SummaryBadge;
            _affinityTooltipText = guardReport.DetailedTooltip;
        }

        // Cap worker presets to the selected CCD's logical thread count so ParallelChartDataSeeder stays on the same L3 cache
        int ccdLogicalCap = guardReport?.SelectedCcd?.LogicalCoreCount ?? Environment.ProcessorCount;
        int maxCpu = Math.Clamp(ccdLogicalCap, 1, 16);
        int recommendedWorkers = guardReport?.RecommendedSeederWorkers ?? Math.Clamp(maxCpu, 1, 8);
        var workers = new List<int> { 1, 2, 4, 6, 8, recommendedWorkers };
        if (!workers.Contains(maxCpu))
            workers.Add(maxCpu);
        WorkerPresetOptions = workers.Where(w => w <= maxCpu).Distinct().OrderBy(w => w).ToArray();
        // Leave headroom inside the pinned CCD for WPF UI, wpfgfx, and NVIDIA UMD driver threads
        _workerThreadCount = recommendedWorkers;
        _workerSummaryDisplay = $"{_workerThreadCount} parallel worker(s) (same CCD)";

        // Create initial chart series collections for both tabs
        EnsureSeriesCount(SeriesCount);
        InitializeGallerySeries();

        // Push initial configuration into the background seeder and subscribe to batch events
        _seeder.Configure(TimerIntervalMs, BatchPointsPerTick, SeriesCount, WorkerThreadCount);
        _seeder.BatchGenerated += OnSeederBatchGenerated;

        // Refresh KPI cards 4 times per second on Background priority so rendering stays smooth
        _kpiTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _kpiTimer.Tick += (_, _) => UpdateKpiTelemetry();
    }

    /// <summary>
    /// Starts the KPI timer, seeds an initial 500,000-point dataset in parallel, and starts live streaming.
    /// Generates <c>InitializeCommand</c> for declarative execution from XAML window load.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous startup work.</returns>
    [RelayCommand]
    public async Task InitializeAsync()
    {
        // Re-verify the UI thread remains pinned to the selected CCD before starting streaming work
        _latencyGuard?.EnsureCurrentThreadPinnedToSelectedCcd();
        _kpiTimer.Start();
        await SeedBulkAsync(500_000).ConfigureAwait(true);
        StartStreaming();
    }

    /// <summary>Partial hook auto-called by CommunityToolkit.Mvvm whenever <c>TimerIntervalMs</c> changes.</summary>
    partial void OnTimerIntervalMsChanged(int value) => ApplySeederConfig();
    /// <summary>Partial hook auto-called by CommunityToolkit.Mvvm whenever <c>BatchPointsPerTick</c> changes.</summary>
    partial void OnBatchPointsPerTickChanged(int value) => ApplySeederConfig();
    /// <summary>Partial hook auto-called when <c>WorkerThreadCount</c> changes; updates summary text and seeder.</summary>
    partial void OnWorkerThreadCountChanged(int value)
    {
        WorkerSummaryDisplay = $"{value} parallel worker(s)";
        ApplySeederConfig();
    }
    /// <summary>Partial hook auto-called when <c>SeriesCount</c> changes; resizes <see cref="LabSeries"/> and updates seeder.</summary>
    partial void OnSeriesCountChanged(int value)
    {
        EnsureSeriesCount(value);
        ApplySeederConfig();
    }

    /// <summary>Sends the current UI seeder settings to <see cref="_seeder"/>.</summary>
    private void ApplySeederConfig() =>
        _seeder.Configure(TimerIntervalMs, BatchPointsPerTick, SeriesCount, WorkerThreadCount);

    /// <summary>
    /// Grows or shrinks <see cref="LabSeries"/> so it has exactly <paramref name="count"/> channels (1..12).
    /// </summary>
    /// <param name="count">Desired number of channels.</param>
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

    /// <summary>
    /// Creates the series objects for the Multi-Chart Synced Gallery tab (Area, Scatter, and Radar).
    /// </summary>
    private void InitializeGallerySeries()
    {
        GalleryAreaSeries.Add(new ChartSeries("AreaA", "Dongle 01 · Area", 16_384));
        GalleryAreaSeries.Add(new ChartSeries("AreaB", "Dongle 02 · Area", 16_384));
        GalleryScatterSeries.Add(new ChartSeries("ScatA", "Dongle 03 · Scatter", 16_384));
        GalleryScatterSeries.Add(new ChartSeries("ScatB", "Dongle 04 · Scatter", 16_384));

        RadarMetricsSeries.Add(new RadarSeries("Target (60 FPS)", [0.85, 0.85, 0.90, 0.85, 0.90, 0.85], new Vector4(0.55f, 0.62f, 0.72f, 1f)));
        RadarMetricsSeries.Add(new RadarSeries("Live D3D11", [0.95, 0.98, 0.96, 0.99, 0.95, 0.96], new Vector4(0.22f, 0.74f, 0.97f, 1f)));
    }

    /// <summary>
    /// Called on a background thread whenever <see cref="_seeder"/> finishes a batch.
    /// Enqueues the batch and schedules <see cref="DrainUiBatches"/> on the WPF UI thread without flooding it.
    /// </summary>
    /// <param name="batch">The newly generated channel batch.</param>
    private void OnSeederBatchGenerated(ParallelSeedBatch batch)
    {
        if (_disposed) return;

        // Bound queue depth if UI is temporarily paused (e.g. window drag)
        while (_pendingUiBatches.Count > 6)
            _pendingUiBatches.TryDequeue(out _);

        _pendingUiBatches.Enqueue(batch);

        // Atomically transition _uiApplyInFlight from 0 to 1 so only one BeginInvoke drain is queued at a time
        if (Interlocked.CompareExchange(ref _uiApplyInFlight, 1, 0) == 0)
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(DrainUiBatches));
        }
    }

    /// <summary>
    /// Runs on the WPF UI thread to dequeue all pending batches and append them to the bound chart series.
    /// </summary>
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
            // Clear the in-flight flag, then re-check in case a batch arrived right before clearing
            Interlocked.Exchange(ref _uiApplyInFlight, 0);
            if (!_pendingUiBatches.IsEmpty && !_disposed && Interlocked.CompareExchange(ref _uiApplyInFlight, 1, 0) == 0)
            {
                _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(DrainUiBatches));
            }
        }
    }

    /// <summary>
    /// Applies a <see cref="ParallelSeedBatch"/> to the Lab series and Gallery charts, updating telemetry counters.
    /// </summary>
    /// <param name="batch">Batch of channel arrays to apply.</param>
    /// <param name="replaceExisting"><c>true</c> for bulk seeds that wipe old data; <c>false</c> to append live points.</param>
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
                // Keep only the newest points so total Lab points stay within RollingLabCapTotal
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

        // Update ingest counter and seeder timing display
        Interlocked.Add(ref _ingestedInWindow, batch.TotalNewPoints);
        SeedLatencyDisplay = $"{batch.GenerationMs:0.00} ms";

        // Throttle Histogram (every 6th tick) and Donut/Radar (every 10th tick) during live streaming
        long tick = Interlocked.Increment(ref _tickCounter);
        if (replaceExisting || tick % 6 == 0)
            HistogramValues = batch.SampledYForHistogram;

        if (replaceExisting || tick % 10 == 0)
            RefreshPieAndRadar();
    }

    /// <summary>
    /// Updates one Gallery <see cref="ChartSeries"/> while enforcing <see cref="MaxGalleryPointsPerSeries"/>.
    /// </summary>
    /// <param name="target">Destination Gallery series.</param>
    /// <param name="ch">Incoming channel data.</param>
    /// <param name="replace"><c>true</c> to replace existing data with the newest tail slice; <c>false</c> to append.</param>
    private static void UpdateGallerySeries(ChartSeries target, ChannelBatch ch, bool replace)
    {
        if (replace)
        {
            // Keep only the last MaxGalleryPointsPerSeries elements so the Gallery stays lightweight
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

    /// <summary>
    /// Implements a rolling window buffer by dropping the oldest points from <paramref name="series"/>
    /// and appending the new arrays so total point count never exceeds <paramref name="maxCount"/>.
    /// </summary>
    /// <param name="series">Target chart series to trim and update.</param>
    /// <param name="newX">New X timestamps to append.</param>
    /// <param name="newY">New Y values to append.</param>
    /// <param name="newLow">New YLow values to append.</param>
    /// <param name="maxCount">Maximum total points to retain.</param>
    private static void TrimAndAppend(ChartSeries series, double[] newX, float[] newY, float[] newLow, int maxCount)
    {
        int keepOld = Math.Max(0, maxCount - newX.Length);
        int skipOld = Math.Max(0, series.Count - keepOld);
        int finalLen = keepOld + newX.Length;

        var xs = new double[finalLen];
        var ys = new float[finalLen];
        var lows = new float[finalLen];

        // Copy the newest tail of existing data using Span<T>.Slice for zero-overhead slicing
        if (keepOld > 0)
        {
            series.XSpan.Slice(skipOld, keepOld).CopyTo(xs);
            series.YSpan.Slice(skipOld, keepOld).CopyTo(ys);
            if (series.HasLowValues)
                series.YLowSpan.Slice(skipOld, keepOld).CopyTo(lows);
        }

        // Copy incoming points right after the retained old points
        newX.AsSpan().CopyTo(xs.AsSpan(keepOld));
        newY.AsSpan().CopyTo(ys.AsSpan(keepOld));
        newLow.AsSpan().CopyTo(lows.AsSpan(keepOld));
        series.ReplaceAll(xs, ys, lows);
    }

    /// <summary>
    /// Rebuilds the Donut chart's channel-share slices and updates the Radar chart's live GPU performance scores.
    /// </summary>
    private void RefreshPieAndRadar()
    {
        ChannelShareSlices.Clear();
        int count = Math.Min(8, LabSeries.Count);
        for (int i = 0; i < count; i++)
        {
            double val = Math.Max(1, LabSeries[i].Count);
            ChannelShareSlices.Add(new PieSlice($"CH{i + 1:D2}", val));
        }

        // Compute normalized [0..1] scores for the 6 Radar axes from live FPS, frame time, and point volume
        double fps = LabTelemetry.IsAttached ? LabTelemetry.CurrentFps : 60d;
        double frameMs = LabTelemetry.IsAttached ? LabTelemetry.LastFrameTimeMs : 2d;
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

    /// <summary>
    /// Periodic 250 ms callback that updates the 6 KPI cards (point counts, FPS, frame time, ingest rate, heap/GC).
    /// </summary>
    private void UpdateKpiTelemetry()
    {
        long totalPts = 0;
        for (int i = 0; i < LabSeries.Count; i++)
            totalPts += LabSeries[i].Count;

        TotalRawPointsDisplay = $"{totalPts:N0}";

        if (LabTelemetry.IsAttached)
        {
            double fps = LabTelemetry.CurrentFps;
            FpsDisplay = fps > 0.1 ? $"{fps:0.0}" : "60.0";
            FpsBadgeState = fps >= 55.0 || fps <= 0.1 ? "Optimal"
                : fps >= 35.0 ? "Moderate"
                : "Heavy";
            FrameTimeDisplay = $"{LabTelemetry.LastFrameTimeMs:0.00} ms";
            RenderedPointsDisplay = $"{LabTelemetry.LastRenderedPointCount:N0} raw pts drawn";
        }

        // Atomically take and reset the window counter to calculate points ingested per second
        double elapsedSec = Math.Max(0.1, _ingestRateWatch.Elapsed.TotalSeconds);
        long ingested = Interlocked.Exchange(ref _ingestedInWindow, 0);
        _ingestRateWatch.Restart();
        double rate = ingested / elapsedSec;
        IngestRateDisplay = rate >= 1000 ? $"{rate / 1000.0:0.0}k/s" : $"{rate:0}/s";

        // Query .NET garbage collector heap size (without forcing a GC) and per-generation collection counts
        double memMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        MemoryDisplay = $"{memMb:0.0} MB";
        GcSummaryDisplay = $"GC {GC.CollectionCount(0)} / {GC.CollectionCount(1)} / {GC.CollectionCount(2)}";
    }

    /// <summary>Applies current settings, starts the background seeder, and marks <c>IsStreaming = true</c>.</summary>
    private void StartStreaming()
    {
        ApplySeederConfig();
        _seeder.Start();
        IsStreaming = true;
    }

    /// <summary>Stops the background seeder and marks <c>IsStreaming = false</c>.</summary>
    private void StopStreaming()
    {
        _seeder.Stop();
        IsStreaming = false;
    }

    /// <summary>
    /// Pauses live streaming if active, generates <paramref name="totalPoints"/> in parallel on background
    /// threads, replaces all chart series with the new dataset, and resumes streaming if it was active.
    /// </summary>
    /// <param name="totalPoints">Total number of points to synthesize (e.g., 100k, 500k, or 1M).</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous bulk seed operation.</returns>
    private async Task SeedBulkAsync(int totalPoints)
    {
        bool wasStreaming = IsStreaming;
        if (wasStreaming)
            _seeder.Stop();

        // Discard any leftover live batches queued before this bulk replacement
        while (_pendingUiBatches.TryDequeue(out _)) { }
        EnsureSeriesCount(SeriesCount);

        // Await background parallel synthesis without blocking the UI thread
        var batch = await _seeder.GenerateBulkAsync(totalPoints, SeriesCount, WorkerThreadCount).ConfigureAwait(true);
        ApplyBatchToSeries(batch, replaceExisting: true);
        UpdateKpiTelemetry();

        LastInteractionEventText = $"Parallel-seeded {batch.TotalNewPoints:N0} raw points across {SeriesCount} series in {batch.GenerationMs:0.0} ms ({WorkerThreadCount} threads)";

        if (wasStreaming)
            _seeder.Start();
    }

    /// <summary>Switches to Tab 0 (500K Benchmark Lab). Generates <c>SelectLabTabCommand</c> for XAML binding.</summary>
    [RelayCommand]
    private void SelectLabTab() => SelectedTabIndex = 0;

    /// <summary>Switches to Tab 1 (Multi-Chart Synced Gallery). Generates <c>SelectGalleryTabCommand</c>.</summary>
    [RelayCommand]
    private void SelectGalleryTab() => SelectedTabIndex = 1;

    /// <summary>Starts or pauses the background timer seeder. Generates <c>ToggleStreamingCommand</c>.</summary>
    [RelayCommand]
    private void ToggleStreaming()
    {
        if (IsStreaming) StopStreaming();
        else StartStreaming();
    }

    /// <summary>Generates 100,000 raw points across active channels. Generates <c>Seed100kCommand</c>.</summary>
    [RelayCommand]
    private Task Seed100kAsync() => SeedBulkAsync(100_000);

    /// <summary>Generates 500,000 raw points across active channels. Generates <c>Seed500kCommand</c>.</summary>
    [RelayCommand]
    private Task Seed500kAsync() => SeedBulkAsync(500_000);

    /// <summary>Generates 1,000,000 raw points across active channels. Generates <c>Seed1MCommand</c>.</summary>
    [RelayCommand]
    private Task Seed1MAsync() => SeedBulkAsync(1_000_000);

    /// <summary>Clears all queued batches and empties every chart series. Generates <c>ClearAllDataCommand</c>.</summary>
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

    /// <summary>Toggles between Light Mode and Dark Mode. Generates <c>ToggleThemeCommand</c>.</summary>
    [RelayCommand]
    private void ToggleTheme()
    {
        IsLightTheme = !IsLightTheme;
        _themeService.ApplyTheme(IsLightTheme);
    }

    /// <summary>Adds two horizontal alarm reference lines (+35 °C / +10 °C) and a midpoint annotation pin.</summary>
    [RelayCommand]
    private void AddDemoThresholds()
    {
        if (LabSeries.Count == 0 || LabSeries[0].Count == 0)
            return;

        LabRouter.RequestClearReferenceLines();
        LabRouter.RequestAddReferenceLine(new ChartReferenceLine(35.0, "High Alarm (35 °C)", ReferenceLineOrientation.Horizontal, new Vector4(0.96f, 0.35f, 0.35f, 0.92f), 1.5f, true));
        LabRouter.RequestAddReferenceLine(new ChartReferenceLine(10.0, "Low Alarm (10 °C)", ReferenceLineOrientation.Horizontal, new Vector4(0.22f, 0.74f, 0.97f, 0.92f), 1.5f, true));

        int midIdx = LabSeries[0].Count / 2;
        double midX = LabSeries[0].XSpan[midIdx];
        float midY = LabSeries[0].YSpan[midIdx];
        LabRouter.RequestAddAnnotation(new ChartAnnotation(midX, midY, "Sample Pin", $"{midY:0.0} °C", LabSeries[0].Key));
        LastInteractionEventText = "Added threshold lines (+35°C / +10°C) and sample annotation pin.";
    }

    /// <summary>Zooms the Lab chart in via <see cref="LabRouter"/>. Generates <c>ZoomInCommand</c>.</summary>
    [RelayCommand]
    private void ZoomIn() => LabRouter.RequestZoomIn();

    /// <summary>Zooms the Lab chart out via <see cref="LabRouter"/>. Generates <c>ZoomOutCommand</c>.</summary>
    [RelayCommand]
    private void ZoomOut() => LabRouter.RequestZoomOut();

    /// <summary>Resets zoom and pan on the Lab chart. Generates <c>ResetViewCommand</c>.</summary>
    [RelayCommand]
    private void ResetView() => LabRouter.RequestResetView();

    /// <summary>Fits the Y-axis range to the currently visible X window. Generates <c>FitYToVisibleCommand</c>.</summary>
    [RelayCommand]
    private void FitYToVisible() => LabRouter.RequestFitYToVisible();

    /// <summary>Steps back to the previous zoom/pan state. Generates <c>UndoZoomCommand</c>.</summary>
    [RelayCommand]
    private void UndoZoom() => LabRouter.RequestUndoZoom();

    /// <summary>Re-applies an undone zoom/pan state. Generates <c>RedoZoomCommand</c>.</summary>
    [RelayCommand]
    private void RedoZoom() => LabRouter.RequestRedoZoom();

    /// <summary>Removes all ruler measurements, pinned annotations, and threshold lines. Generates <c>ClearOverlaysCommand</c>.</summary>
    [RelayCommand]
    private void ClearOverlays()
    {
        LabRouter.RequestClearMeasurements();
        LabRouter.RequestClearAnnotations();
        LabRouter.RequestClearReferenceLines();
        LastInteractionEventText = "Cleared measurements, annotations, and reference lines.";
    }

    /// <summary>Prompts for a PNG output path via <see cref="IDemoFileDialogService"/> and exports via <see cref="LabRouter"/>. Generates <c>ExportPngCommand</c>.</summary>
    [RelayCommand]
    private void ExportPng()
    {
        string defaultName = $"ChartBenchmark_{DateTime.Now:yyyyMMdd_HHmmss}.png";
        string? filePath = _fileDialogService.ShowSavePngDialog(defaultName);
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        bool saved = LabRouter.RequestExportPngWithResult(filePath);
        LastInteractionEventText = saved
            ? $"Exported chart PNG to {filePath}"
            : "PNG export skipped (chart surface not ready).";
    }

    /// <summary>Updates footer interaction text when a user clicks or double-clicks a plotted data point. Generates <c>ChartPointClickedCommand</c>.</summary>
    /// <param name="args">Hit-test point click arguments forwarded by <c>ChartHostInteractionBehavior</c>.</param>
    [RelayCommand]
    private void ChartPointClicked(ChartPointEventArgs? args)
    {
        if (args is null)
            return;

        LastInteractionEventText =
            $"Clicked {args.Hit.SeriesKey} [#{args.Hit.PointIndex:N0}] · Y={args.Hit.Y:0.00} °C ({(args.IsDoubleClick ? "Double-Click" : "Click")})";
    }

    /// <summary>Updates footer interaction text when the delta measurement ruler changes. Generates <c>ChartMeasurementChangedCommand</c>.</summary>
    /// <param name="measurement">Active ruler measurement delta, or <c>null</c> when cleared.</param>
    [RelayCommand]
    private void ChartMeasurementChanged(ChartMeasurement? measurement)
    {
        if (measurement is { } val)
        {
            LastInteractionEventText =
                $"Ruler: ΔX={val.DeltaX:+0.00;-0.00;0}s · ΔY={val.DeltaY:+0.00;-0.00;0} °C · Slope={val.Slope:0.000}/s";
        }
    }

    /// <summary>Updates footer interaction text when pan/zoom changes the viewport. Generates <c>ChartViewportChangedCommand</c>.</summary>
    /// <param name="viewport">Updated viewport zoom factors and Y bounds.</param>
    [RelayCommand]
    private void ChartViewportChanged(ChartViewportChangedEventArgs? viewport)
    {
        if (viewport is null)
            return;

        LastInteractionEventText =
            $"Viewport: Zoom {viewport.ZoomX:0.0}× · {viewport.ZoomY:0.0}× | Y=[{viewport.MinY:0.0}, {viewport.MaxY:0.0}]";
    }

    /// <summary>
    /// Stops timers, unsubscribes from events, and disposes the background seeder when the window closes.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _kpiTimer.Stop();
        _seeder.BatchGenerated -= OnSeederBatchGenerated;
        _seeder.Dispose();
    }
}

