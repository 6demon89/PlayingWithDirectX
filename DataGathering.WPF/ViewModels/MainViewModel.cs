// ============================================================================
// File: MainViewModel.cs
// Role in WPF MVVM Architecture:
//   Top-level (root) ViewModel bound to MainWindow.DataContext. Owns the child
//   ViewModels for all three workspaces (BLE Telemetry, EnOcean Live, and
//   Help Center), orchestrates SQLite loading, periodic 15-second background
//   polling, live NamedPipe BLE streaming from CoreService, sensor sidebar
//   filtering/solo/visibility, theme cycling, and deterministic disposal.
// ============================================================================

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace DataGathering.WPF.ViewModels;

/// <summary>
/// Root ViewModel for the entire DataGathering desktop application.
/// Inherits <see cref="ObservableObject"/> for WPF data binding and implements <see cref="IDisposable"/>
/// to cleanly shut down timers, pipe subscriptions, database repositories, and background tasks on exit.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// Default interval (15 seconds) between automatic SQLite polling checks for newly synced BLE packets.
    /// </summary>
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Repository reading stored BLE advertisements from the local SQLite database (or CoreService pipe fallback).
    /// </summary>
    private readonly IBleDataRepository _repository;

    /// <summary>
    /// Decoder converting raw 0x03DA BLE advertising bytes into temperature, humidity, lux, voltage, and log rows.
    /// </summary>
    private readonly IBleTelegramDecoder _decoder;

    /// <summary>
    /// Service marshalling property updates from worker threads onto the WPF UI thread.
    /// </summary>
    private readonly IDispatcherService _dispatcher;

    /// <summary>
    /// Periodic timer wrapper triggering <see cref="PollForNewDataAsync"/> on each tick.
    /// </summary>
    private readonly IPeriodicTimerService _timerService;

    /// <summary>
    /// OS shell helper used to open Windows Explorer to the SQLite database folder.
    /// </summary>
    private readonly IShellService _shellService;

    /// <summary>
    /// Clipboard helper used to copy diagnostic paths cleanly without touching WPF UI statics directly.
    /// </summary>
    private readonly IClipboardService _clipboardService;

    /// <summary>
    /// Optional NamedPipe client connected to DataGathering.CoreService for live BLE and EnOcean streaming.
    /// </summary>
    private readonly ICoreServiceClient? _coreServiceClient;

    /// <summary>
    /// Optional EnOcean SQLite repository injected into <see cref="EnOcean"/> and disposed on exit.
    /// </summary>
    private readonly IEnOceanDataRepository? _enOceanRepository;

    /// <summary>
    /// Abstraction over wall-clock time (<see cref="TimeProvider.System"/> in production, fake clock in unit tests).
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Configured polling interval (defaults to <see cref="DefaultPollInterval"/>).
    /// </summary>
    private readonly TimeSpan _pollInterval;

    /// <summary>
    /// Async-friendly mutual-exclusion lock (<see cref="SemaphoreSlim"/> with count 1) ensuring range loads,
    /// periodic polls, catch-up syncs, and live BLE batches never corrupt shared state concurrently.
    /// </summary>
    private readonly SemaphoreSlim _dataLock = new(1, 1);

    /// <summary>
    /// Master cancellation token source cancelled once when <see cref="Dispose"/> is called.
    /// </summary>
    private readonly CancellationTokenSource _disposeCts = new();

    /// <summary>
    /// Lightweight synchronous lock protecting <see cref="_activeLoadCts"/> and <see cref="_customRange"/>.
    /// </summary>
    private readonly object _loadCtsSync = new();

    /// <summary>
    /// Fast dictionary mapping BLE device address to its sidebar <see cref="SensorSeriesViewModel"/>.
    /// </summary>
    private readonly Dictionary<string, SensorSeriesViewModel> _sensorLookup = new(StringComparer.Ordinal);

    /// <summary>
    /// Remembers which sensor addresses the user hid so reloading a different time range preserves hidden traces.
    /// </summary>
    private readonly HashSet<string> _persistedHiddenSensors = new(StringComparer.Ordinal);

    /// <summary>
    /// Tracks database advertisement row IDs already processed in the current range so live pipe + polling
    /// never double-count or duplicate points.
    /// </summary>
    private readonly HashSet<int> _seenBleIds = new();

    /// <summary>
    /// Cancellation token source for the currently executing range-load operation (cancelled if user picks a new range).
    /// </summary>
    private CancellationTokenSource? _activeLoadCts;

    /// <summary>
    /// Inclusive lower timestamp bound of the currently loaded range (used to detect range drift).
    /// </summary>
    private DateTime? _loadedRangeStart;

    /// <summary>
    /// Exclusive upper timestamp bound of the currently loaded range.
    /// </summary>
    private DateTime? _loadedRangeEnd;

    /// <summary>
    /// Local timestamp of the most recent successful data sync or live append.
    /// </summary>
    private DateTime? _lastSyncAt;

    /// <summary>
    /// Tuple holding the currently selected Custom range bounds (inclusive start, inclusive display end, exclusive query end).
    /// </summary>
    private (DateTime StartInclusive, DateTime ToInclusiveDisplay, DateTime EndExclusive) _customRange;

    /// <summary>
    /// Highest SQLite advertisement ID loaded/processed so far, used for incremental polling.
    /// </summary>
    private int _lastSeenId;

    /// <summary>
    /// True once at least one full <see cref="LoadDataCoreAsync"/> pass has succeeded for the active range.
    /// </summary>
    private bool _hasLoadedRange;

    /// <summary>
    /// Short error string captured when a background load fails (displayed if live packets continue arriving).
    /// </summary>
    private string? _lastLoadErrorShort;

    /// <summary>
    /// Full diagnostic error string (with DB path) shown in the sync indicator tooltip after a load error.
    /// </summary>
    private string? _lastLoadErrorFull;

    /// <summary>
    /// Atomic flag (0 = idle, 1 = polling) used with <see cref="Interlocked.CompareExchange"/> to skip overlapping poll ticks.
    /// </summary>
    private int _isPolling;

    /// <summary>
    /// Atomic flag ensuring <see cref="InitializeAsync"/> executes only once.
    /// </summary>
    private int _initialized;

    /// <summary>
    /// Atomic flag (0 = alive, 1 = disposed) read safely across threads via <see cref="Volatile.Read"/>.
    /// </summary>
    private int _disposed;

    /// <summary>
    /// Running aggregated statistics for Temperature across the active dataset.
    /// </summary>
    private SensorStatistics _temperatureStats = SensorStatistics.Empty;

    /// <summary>
    /// Running aggregated statistics for Humidity across the active dataset.
    /// </summary>
    private SensorStatistics _humidityStats = SensorStatistics.Empty;

    /// <summary>
    /// Running aggregated statistics for Illumination across the active dataset.
    /// </summary>
    private SensorStatistics _illuminationStats = SensorStatistics.Empty;

    /// <summary>
    /// Running aggregated statistics for Energy Storage Voltage across the active dataset.
    /// </summary>
    private SensorStatistics _voltageStats = SensorStatistics.Empty;

    /// <summary>
    /// Running aggregated statistics for BLE RSSI across the active dataset.
    /// </summary>
    private SensorStatistics _rssiStats = SensorStatistics.Empty;

    /// <summary>
    /// Child ViewModel for the top KPI summary cards in the BLE Telemetry workspace.
    /// </summary>
    public TelemetrySummaryViewModel Summary { get; } = new();

    /// <summary>
    /// Child ViewModel for the BLE interactive charts and time-window controls.
    /// </summary>
    public ChartWorkspaceViewModel Chart { get; }

    /// <summary>
    /// Child ViewModel for the collapsible bottom BLE telegram table and CSV exporter.
    /// </summary>
    public TelegramInspectorViewModel TelegramInspector { get; }

    /// <summary>
    /// Child ViewModel for the EnOcean Live hardware/telemetry workspace.
    /// </summary>
    public EnOceanWorkbenchViewModel EnOcean { get; }

    /// <summary>
    /// Child ViewModel for the built-in Guide &amp; Help workspace.
    /// </summary>
    public HelpCenterViewModel Help { get; } = new();

    /// <summary>
    /// Observable collection of BLE sensor cards displayed in the left sidebar.
    /// </summary>
    public ObservableCollection<SensorSeriesViewModel> Sensors { get; } = new();

    /// <summary>
    /// Zero-based active top-level workspace tab (0 = BLE Telemetry, 1 = EnOcean Live, 2 = Guide &amp; Help).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBleWorkspaceSelected))]
    [NotifyPropertyChangedFor(nameof(IsEnOceanWorkspaceSelected))]
    [NotifyPropertyChangedFor(nameof(IsHelpWorkspaceSelected))]
    private int _selectedWorkspaceIndex;

    /// <summary>
    /// True when the BLE Telemetry workspace (index 0) is active.
    /// </summary>
    public bool IsBleWorkspaceSelected => SelectedWorkspaceIndex == 0;

    /// <summary>
    /// True when the EnOcean Live workspace (index 1) is active.
    /// </summary>
    public bool IsEnOceanWorkspaceSelected => SelectedWorkspaceIndex == 1;

    /// <summary>
    /// True when the Guide &amp; Help workspace (index 2) is active.
    /// </summary>
    public bool IsHelpWorkspaceSelected => SelectedWorkspaceIndex == 2;

    /// <summary>
    /// Currently selected BLE time window preset (defaults to Today).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTodaySelected))]
    [NotifyPropertyChangedFor(nameof(IsWeekSelected))]
    [NotifyPropertyChangedFor(nameof(IsAllDataSelected))]
    [NotifyPropertyChangedFor(nameof(IsCustomSelected))]
    private DataRange _selectedRange = DataRange.Today;

    /// <summary>
    /// True while a full range load is in progress (shows loading spinner/overlay).
    /// </summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>
    /// File system path to the SQLite database displayed in tooltips and used by Explorer/Copy commands.
    /// </summary>
    [ObservableProperty]
    private string _dbPath;

    /// <summary>
    /// Status bar message describing the most recent load or action (e.g. "Today · 1,240 packets (42 ms)").
    /// </summary>
    [ObservableProperty]
    private string _statusText = "Ready";

    /// <summary>
    /// Short sync badge text in the header/sidebar (e.g. "Synced: &lt; 2 min ago", "Sample Preview").
    /// </summary>
    [ObservableProperty]
    private string _syncIndicatorText = "Syncing…";

    /// <summary>
    /// Detailed tooltip for the sync badge showing last sync time and database path.
    /// </summary>
    [ObservableProperty]
    private string _syncIndicatorTooltip = string.Empty;

    /// <summary>
    /// True when the left navigation/sensor sidebar is expanded; false when collapsed into a compact rail.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSidebarCollapsed))]
    private bool _isSidebarExpanded = true;

    /// <summary>
    /// Inverse convenience property for XAML bindings showing collapsed-rail icons.
    /// </summary>
    public bool IsSidebarCollapsed => !IsSidebarExpanded;

    /// <summary>
    /// True when the quick F1 Help drawer is open on the right side.
    /// </summary>
    [ObservableProperty]
    private bool _isHelpDrawerOpen;

    /// <summary>
    /// True when viewing generated in-memory sample telemetry instead of real SQLite/live data.
    /// </summary>
    [ObservableProperty]
    private bool _isDemoMode;

    /// <summary>
    /// Active visual theme preference (System / Dark / Light).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeLabel))]
    [NotifyPropertyChangedFor(nameof(ThemeTooltip))]
    private AppThemePreference _themePreference = AppThemePreference.System;

    /// <summary>
    /// Search box text filtering the BLE sensor list in the left sidebar.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSensorSearchText))]
    private string _sensorSearchText = string.Empty;

    /// <summary>
    /// Device address of the currently soloed BLE sensor, or <c>null</c> when not in solo mode.
    /// </summary>
    [ObservableProperty]
    private string? _soloSensorAddress;

    /// <summary>
    /// True when <see cref="SensorSearchText"/> is non-empty (shows the Clear Search button).
    /// </summary>
    public bool HasSensorSearchText => !string.IsNullOrWhiteSpace(SensorSearchText);

    /// <summary>
    /// Short display label for the theme toggle button ("Dark", "Light", or "Auto").
    /// </summary>
    public string ThemeLabel => ThemePreference switch
    {
        AppThemePreference.Dark => "Dark",
        AppThemePreference.Light => "Light",
        _ => "Auto"
    };

    /// <summary>
    /// Tooltip explaining the current theme mode and what clicking it will do.
    /// </summary>
    public string ThemeTooltip => $"Appearance: {ThemeLabel} (click to cycle System → Dark → Light)";

    /// <summary>
    /// True when Today or Last24Hours is active.
    /// </summary>
    public bool IsTodaySelected => SelectedRange is DataRange.Today or DataRange.Last24Hours;

    /// <summary>
    /// True when ThisWeek is active.
    /// </summary>
    public bool IsWeekSelected => SelectedRange == DataRange.ThisWeek;

    /// <summary>
    /// True when All Data is active.
    /// </summary>
    public bool IsAllDataSelected => SelectedRange == DataRange.All;

    /// <summary>
    /// True when Custom range mode is active.
    /// </summary>
    public bool IsCustomSelected => SelectedRange == DataRange.Custom;

    /// <summary>
    /// Constructs the root <see cref="MainViewModel"/>, wires up all child ViewModels,
    /// synchronizes cross-ViewModel events, and subscribes to live pipe and theme notifications.
    /// </summary>
    /// <param name="repository">BLE data repository.</param>
    /// <param name="decoder">BLE 0x03DA telegram decoder.</param>
    /// <param name="dispatcher">UI thread dispatcher abstraction.</param>
    /// <param name="timerService">Periodic polling timer service.</param>
    /// <param name="xAxisTime">Shared time X-axis preprocessor.</param>
    /// <param name="yAxisTemperature">Temperature Y-axis preprocessor.</param>
    /// <param name="yAxisHumidity">Humidity Y-axis preprocessor.</param>
    /// <param name="shellService">Optional Explorer/shell service (defaults to <see cref="WpfShellService"/>).</param>
    /// <param name="timeProvider">Optional clock provider (defaults to <see cref="TimeProvider.System"/>).</param>
    /// <param name="pollInterval">Optional polling interval override (defaults to 15 seconds).</param>
    /// <param name="coreServiceClient">Optional NamedPipe client for live streaming.</param>
    /// <param name="csvExportService">Optional CSV export helper.</param>
    /// <param name="enOceanRepository">Optional EnOcean SQLite repository.</param>
    /// <param name="fileDialogService">Optional open/save file dialog service.</param>
    /// <param name="clipboardService">Optional clipboard service.</param>
    public MainViewModel(
        IBleDataRepository repository,
        IBleTelegramDecoder decoder,
        IDispatcherService dispatcher,
        IPeriodicTimerService timerService,
        IAxisPreprocessor xAxisTime,
        IAxisPreprocessor yAxisTemperature,
        IAxisPreprocessor yAxisHumidity,
        IShellService? shellService = null,
        TimeProvider? timeProvider = null,
        TimeSpan? pollInterval = null,
        ICoreServiceClient? coreServiceClient = null,
        ICsvExportService? csvExportService = null,
        IEnOceanDataRepository? enOceanRepository = null,
        IFileDialogService? fileDialogService = null,
        IClipboardService? clipboardService = null)
    {
        // Fail fast if any mandatory dependency is missing.
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(timerService);
        ArgumentNullException.ThrowIfNull(xAxisTime);
        ArgumentNullException.ThrowIfNull(yAxisTemperature);
        ArgumentNullException.ThrowIfNull(yAxisHumidity);

        _repository = repository;
        _decoder = decoder;
        _dispatcher = dispatcher;
        _timerService = timerService;
        _shellService = shellService ?? new WpfShellService();
        _clipboardService = clipboardService ?? new WpfClipboardService();
        _coreServiceClient = coreServiceClient;
        _enOceanRepository = enOceanRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _pollInterval = pollInterval ?? DefaultPollInterval;

        // Initialize default custom range to yesterday 00:00:00 through today 23:59:59.
        DateTime localToday = _timeProvider.GetLocalNow().DateTime.Date;
        _customRange = (localToday.AddDays(-1), localToday.AddDays(1).AddSeconds(-1), localToday.AddDays(1));

        // Create the EnOcean Live workbench ViewModel and subscribe to CoreService reconnect events.
        EnOcean = new EnOceanWorkbenchViewModel(
            coreServiceClient,
            dispatcher,
            csvExportService: csvExportService,
            openSetupGuide: () => OpenHelpTopic("2"),
            repository: enOceanRepository,
            timeProvider: _timeProvider,
            fileDialogService: fileDialogService,
            clipboardService: _clipboardService);
        EnOcean.IsWorkspaceActive = IsEnOceanWorkspaceSelected;
        EnOcean.ServiceConnected += OnCoreServiceConnected;

        // Subscribe to real-time BLE advertisements pushed over the NamedPipe when CoreService is available.
        if (_coreServiceClient is not null)
            _coreServiceClient.BleAdvertisementsReceived += OnLiveBleAdvertisementsReceived;

        // Create the bottom BLE Telegram Inspector ViewModel.
        TelegramInspector = new TelegramInspectorViewModel(dispatcher, csvExportService, _clipboardService);

        // Create the BLE Chart workspace ViewModel with callbacks back into MainViewModel.
        Chart = new ChartWorkspaceViewModel(
            xAxisTime,
            yAxisTemperature,
            yAxisHumidity,
            LoadDataAsync,
            LoadCustomRangeAsync,
            ToggleInspectorDrawer,
            loadSampleData: LoadDemoData,
            openGuide: () => OpenHelpTopic("0"));

        // Synchronize initial chart dates, range label, inspector toggle state, and active workspace flag.
        Chart.SelectedRange = _selectedRange;
        Chart.CustomFromDate = _customRange.StartInclusive.Date;
        Chart.CustomFromTimeText = "00:00:00";
        Chart.CustomToDate = localToday;
        Chart.CustomToTimeText = "23:59:59";
        Chart.ActiveRangeSummary = $"Today ({localToday:yyyy-MM-dd})";
        Chart.IsInspectorVisible = TelegramInspector.IsExpanded;
        Chart.IsWorkspaceActive = IsBleWorkspaceSelected;

        // Synchronize the top KPI summary cards with the active channel and range summary.
        Summary.ActiveRangeLabel = Chart.ActiveRangeSummary;
        Summary.SetActiveChannel(Chart.SelectedTabIndex);
        Summary.ConfigureChannelCallback(channelIndex =>
        {
            SelectedWorkspaceIndex = 0;
            Chart.SelectedTabIndex = channelIndex;
        });

        // Keep Summary synchronized whenever the user switches chart tabs or changes the active range label.
        Chart.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChartWorkspaceViewModel.SelectedTabIndex))
                Summary.SetActiveChannel(Chart.SelectedTabIndex);
            else if (args.PropertyName == nameof(ChartWorkspaceViewModel.ActiveRangeSummary))
                Summary.ActiveRangeLabel = Chart.ActiveRangeSummary;
        };

        // Mirror TelegramInspector's expanded state onto Chart.IsInspectorVisible for the toolbar toggle button.
        TelegramInspector.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(TelegramInspectorViewModel.IsExpanded))
                Chart.IsInspectorVisible = TelegramInspector.IsExpanded;
        };

        // Read the current theme preference and listen for system/user theme switches to refresh series brushes.
        _themePreference = ThemePaletteManager.CurrentPreference;
        ThemePaletteManager.ThemeApplied += OnThemeApplied;

        _dbPath = _repository.DatabasePath;
        _syncIndicatorTooltip = $"SQLite DB: {_dbPath}";
    }

    /// <summary>
    /// Source-generated partial hook called when the user switches top-level workspaces (BLE / EnOcean / Help).
    /// Toggles <c>IsWorkspaceActive</c> on the native chart hosts so hidden workspaces do not render over active tabs.
    /// </summary>
    /// <param name="value">Newly selected workspace index.</param>
    partial void OnSelectedWorkspaceIndexChanged(int value)
    {
        // Deactivate any workspace not currently selected before activating the selected one.
        if (value != 0) Chart.IsWorkspaceActive = false;
        if (value != 1) EnOcean.IsWorkspaceActive = false;
        if (value == 0) Chart.IsWorkspaceActive = true;
        if (value == 1) EnOcean.IsWorkspaceActive = true;
    }

    /// <summary>
    /// Callback invoked when the application theme changes; marshals onto the UI thread to update all brush colors.
    /// </summary>
    /// <param name="isLightTheme">True if the newly applied theme is Light; false for Dark.</param>
    private void OnThemeApplied(bool isLightTheme)
    {
        // WPF Brushes must be created/updated on the UI thread via _dispatcher.
        _ = _dispatcher.InvokeAsync(() =>
        {
            for (int i = 0; i < Sensors.Count; i++)
                Sensors[i].RefreshThemeBrush();
            EnOcean.RefreshThemeBrushes();
        });
    }

    /// <summary>
    /// Source-generated partial hook filtering sidebar BLE sensor cards whenever <see cref="SensorSearchText"/> changes.
    /// </summary>
    /// <param name="value">New search text.</param>
    partial void OnSensorSearchTextChanged(string value)
    {
        // Trim query and update each sensor's IsVisibleInSidebar flag based on name or profile match.
        string query = value?.Trim() ?? string.Empty;
        for (int i = 0; i < Sensors.Count; i++)
        {
            SensorSeriesViewModel s = Sensors[i];
            s.IsVisibleInSidebar = string.IsNullOrEmpty(query)
                || s.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || s.DeviceProfile.Contains(query, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Toggles the bottom BLE Telegram Inspector drawer open or closed.
    /// </summary>
    private void ToggleInspectorDrawer()
    {
        // Flipping IsExpanded triggers PropertyChanged, which also updates Chart.IsInspectorVisible.
        TelegramInspector.IsExpanded = !TelegramInspector.IsExpanded;
    }

    /// <summary>
    /// One-time async startup command invoked when the main window finishes loading.
    /// Starts the EnOcean workbench, loads the initial BLE time range, and starts the 15-second poll timer.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing startup initialization.</returns>
    [RelayCommand]
    private async Task InitializeAsync()
    {
        // Guard against starting after Dispose() or running initialization twice.
        if (Volatile.Read(ref _disposed) != 0)
            return;
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
            return;

        // Kick off EnOcean initialization in parallel while loading initial BLE telemetry.
        _ = EnOcean.InitializeAsync();
        await LoadDataAsync(SelectedRange).ConfigureAwait(false);

        // Start background polling only if the app hasn't been closed during the initial load.
        if (Volatile.Read(ref _disposed) == 0)
            _timerService.Start(_pollInterval, PollForNewDataAsync);
    }

    /// <summary>Command switching to the BLE Telemetry workspace (tab 0).</summary>
    [RelayCommand]
    private void SelectBleWorkspace() => SelectedWorkspaceIndex = 0;

    /// <summary>Command switching to the EnOcean Live workspace (tab 1).</summary>
    [RelayCommand]
    private void SelectEnOceanWorkspace() => SelectedWorkspaceIndex = 1;

    /// <summary>Command switching to the Guide &amp; Help workspace (tab 2).</summary>
    [RelayCommand]
    private void SelectHelpWorkspace() => SelectedWorkspaceIndex = 2;

    /// <summary>Command expanding or collapsing the left sidebar rail.</summary>
    [RelayCommand]
    private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;

    /// <summary>Command toggling the F1 quick-help slide-over drawer.</summary>
    [RelayCommand]
    private void ToggleHelpDrawer() => IsHelpDrawerOpen = !IsHelpDrawerOpen;

    /// <summary>Command explicitly closing the F1 quick-help drawer.</summary>
    [RelayCommand]
    private void CloseHelpDrawer() => IsHelpDrawerOpen = false;

    /// <summary>
    /// Command cycling the application theme preference: System (Auto) → Dark → Light → System.
    /// </summary>
    [RelayCommand]
    private void CycleTheme()
    {
        // Choose the next preference in the 3-state cycle and apply it globally.
        AppThemePreference next = ThemePreference switch
        {
            AppThemePreference.System => AppThemePreference.Dark,
            AppThemePreference.Dark => AppThemePreference.Light,
            _ => AppThemePreference.System
        };
        ThemePreference = next;
        ThemePaletteManager.SetThemePreference(next);
    }

    /// <summary>Command clearing the sidebar BLE sensor search text.</summary>
    [RelayCommand]
    private void ClearSensorSearch() => SensorSearchText = string.Empty;

    /// <summary>
    /// Command jumping directly to a specific section inside the Guide &amp; Help workspace.
    /// </summary>
    /// <param name="sectionIndexText">String tab index ("0".."4") passed from XAML or code.</param>
    [RelayCommand]
    private void OpenHelpTopic(string? sectionIndexText)
    {
        // Parse and clamp the section index to 0..4, then switch to the Help workspace.
        if (int.TryParse(sectionIndexText, out int sectionIndex))
            Help.SelectedSectionIndex = Math.Clamp(sectionIndex, 0, 4);
        SelectedWorkspaceIndex = 2;
    }

    /// <summary>
    /// Command generating 24 hours of realistic in-memory sample STM 550B telemetry
    /// so new users can explore charts and filters without hardware or database changes.
    /// </summary>
    [RelayCommand]
    private void LoadDemoData()
    {
        // Generate synthetic sample dataset relative to the current local clock.
        DateTime now = _timeProvider.GetLocalNow().DateTime;
        DecodedSensorBatch sample = SampleTelemetryGenerator.GenerateSampleBatch(now);

        // Enable Demo Mode (pauses polling/live appends) and switch to the BLE workspace.
        IsDemoMode = true;
        SelectedWorkspaceIndex = 0;
        SoloSensorAddress = null;
        _persistedHiddenSensors.Clear();

        // Populate the inspector, all 5 chart channels, sidebar sensors, and KPI summary cards.
        TelegramInspector.ReplaceAll(sample.Telegrams);
        Chart.ChartItemsTemperature.ReplaceAll(sample.Temperatures);
        Chart.ChartItemsHumidity.ReplaceAll(sample.Humidities);
        Chart.ChartItemsIllumination.ReplaceAll(sample.Illuminations);
        Chart.ChartItemsVoltage.ReplaceAll(sample.Voltages);
        Chart.ChartItemsRssi.ReplaceAll(sample.Rssis);
        Chart.NotifyDataCountsChanged();

        ReplaceSensors(sample.Sensors, now);

        _temperatureStats = sample.TemperatureStats;
        _humidityStats = sample.HumidityStats;
        _illuminationStats = sample.IlluminationStats;
        _voltageStats = sample.VoltageStats;
        _rssiStats = sample.RssiStats;

        Summary.Update(
            _temperatureStats,
            _humidityStats,
            _illuminationStats,
            _voltageStats,
            TotalDatasetPoints(),
            Sensors.Count,
            now);

        Chart.ActiveRangeSummary = "Sample 24h Dataset (In-Memory)";
        StatusText = $"Sample Mode · {sample.Temperatures.Count:N0} pts";
        SyncIndicatorText = "Sample Preview";
        SyncIndicatorTooltip = "Viewing in-memory sample telemetry. Your SQLite database is untouched.";
    }

    /// <summary>
    /// Async command leaving Demo Mode and reloading real data for the selected range.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the reload.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ExitDemoModeAsync()
    {
        // Turn off Demo Mode and reload real database telemetry.
        IsDemoMode = false;
        return LoadDataAsync(SelectedRange);
    }

    /// <summary>Async command loading Today's BLE telemetry.</summary>
    /// <returns>A <see cref="Task"/> representing the load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task TodayAsync() => LoadDataAsync(DataRange.Today);

    /// <summary>Async command loading This Week's BLE telemetry.</summary>
    /// <returns>A <see cref="Task"/> representing the load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task WeekAsync() => LoadDataAsync(DataRange.ThisWeek);

    /// <summary>Async command loading All stored BLE telemetry.</summary>
    /// <returns>A <see cref="Task"/> representing the load.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task AllDataAsync() => LoadDataAsync(DataRange.All);

    /// <summary>Async command exiting Demo Mode (if active) and manually refreshing the current range.</summary>
    /// <returns>A <see cref="Task"/> representing the refresh.</returns>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RefreshAsync()
    {
        // Ensure Demo Mode is cleared on explicit refresh, then reload the current range.
        IsDemoMode = false;
        return LoadDataAsync(SelectedRange);
    }

    /// <summary>
    /// Command making every BLE sensor trace visible in the charts and clearing solo/hidden state.
    /// </summary>
    [RelayCommand]
    private void ShowAllSensors()
    {
        // Reset solo state, clear persisted hidden addresses, and show every sensor card.
        SoloSensorAddress = null;
        _persistedHiddenSensors.Clear();
        for (int i = 0; i < Sensors.Count; i++)
            Sensors[i].IsVisible = true;
        Chart.ClearHiddenSeries();
    }

    /// <summary>
    /// Command hiding every BLE sensor trace from the charts.
    /// </summary>
    [RelayCommand]
    private void HideAllSensors()
    {
        // Clear solo state and mark every sensor hidden in both the persisted set and its ViewModel.
        SoloSensorAddress = null;
        for (int i = 0; i < Sensors.Count; i++)
        {
            _persistedHiddenSensors.Add(Sensors[i].DeviceAddress);
            Sensors[i].IsVisible = false;
        }
    }

    /// <summary>
    /// Isolates a single BLE sensor on the chart, or restores all sensors if that sensor is already soloed.
    /// </summary>
    /// <param name="target">The sensor card whose Solo button was clicked.</param>
    private void SoloSensor(SensorSeriesViewModel target)
    {
        // Clicking Solo again on the already-soloed sensor toggles back to showing all sensors.
        if (string.Equals(SoloSensorAddress, target.DeviceAddress, StringComparison.Ordinal))
        {
            ShowAllSensors();
            return;
        }

        // Otherwise hide all sensors except target.
        SoloSensorAddress = target.DeviceAddress;
        _persistedHiddenSensors.Clear();
        for (int i = 0; i < Sensors.Count; i++)
        {
            SensorSeriesViewModel s = Sensors[i];
            bool keep = string.Equals(s.DeviceAddress, target.DeviceAddress, StringComparison.Ordinal);
            if (!keep)
                _persistedHiddenSensors.Add(s.DeviceAddress);
            s.IsVisible = keep;
        }
    }

    /// <summary>Command opening Windows Explorer with the SQLite database file selected.</summary>
    [RelayCommand]
    private void OpenDatabaseFolder() => _shellService.RevealFileInExplorer(DbPath);

    /// <summary>Command copying the SQLite database file path to the Windows clipboard.</summary>
    [RelayCommand]
    private void CopyDatabasePath()
    {
        // Guard against empty path and catch transient clipboard lock failures.
        if (string.IsNullOrWhiteSpace(DbPath))
            return;
        try
        {
            _clipboardService.SetText(DbPath);
            StatusText = "Copied DB path to clipboard";
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Clipboard copy failed: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Stores custom inclusive start/end timestamps (swapping if inverted) and loads <see cref="DataRange.Custom"/>.
    /// </summary>
    /// <param name="fromInclusive">Start of the custom window (inclusive).</param>
    /// <param name="toInclusive">End of the custom window (inclusive for display; +1 second exclusive for SQL queries).</param>
    /// <returns>A <see cref="Task"/> representing the load.</returns>
    public Task LoadCustomRangeAsync(DateTime fromInclusive, DateTime toInclusive)
    {
        // Tuple swap ensures fromInclusive <= toInclusive if callers pass them reversed.
        if (fromInclusive > toInclusive)
            (fromInclusive, toInclusive) = (toInclusive, fromInclusive);

        // Protect _customRange updates with _loadCtsSync so background pollers read a consistent tuple.
        lock (_loadCtsSync)
        {
            _customRange = (fromInclusive, toInclusive, toInclusive.AddSeconds(1));
        }

        return LoadDataAsync(DataRange.Custom);
    }

    /// <summary>
    /// Cancels any previous in-flight load, acquires <see cref="_dataLock"/>, updates loading indicators,
    /// and executes <see cref="LoadDataCoreAsync"/> for <paramref name="range"/>.
    /// </summary>
    /// <param name="range">The time window preset (or Custom) to load.</param>
    /// <returns>A <see cref="Task"/> representing the load lifecycle.</returns>
    public async Task LoadDataAsync(DataRange range)
    {
        // Abort early if the ViewModel has already been disposed.
        if (Volatile.Read(ref _disposed) != 0)
            return;

        // Cancel any older range load so only the user's latest selection proceeds.
        CancellationTokenSource loadCts = ReplaceActiveLoadCts();
        CancellationToken cancellationToken = loadCts.Token;

        bool lockAcquired = false;
        try
        {
            // Wait asynchronously for exclusive access to shared collections and state.
            await _dataLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockAcquired = true;

            // Update UI loading state on the WPF dispatcher thread before starting DB/decode work.
            await _dispatcher.InvokeAsync(() =>
            {
                IsDemoMode = false;
                SelectedRange = range;
                Chart.SelectedRange = range;
                IsLoading = true;
                StatusText = $"Loading {FormatRangeLabel(range)}…";
                SyncIndicatorText = "Syncing…";
            }, cancellationToken).ConfigureAwait(false);

            // Execute the actual database fetch, decoding, and UI replacement.
            await LoadDataCoreAsync(range, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal when superseded by a newer LoadDataAsync call or shutdown.
        }
        catch (ObjectDisposedException)
        {
            // Normal if disposed mid-flight.
        }
        catch (Exception ex)
        {
            // Log full exception and surface a compact error summary in the sync indicator.
            Trace.TraceError("Failed to load BLE data for range {0}: {1}", range, ex);
            string shortError = FormatShortSyncError(ex);
            string fullError = $"BLE load error ({FormatRangeLabel(range)}): {ex.Message}\nDB: {DbPath}";
            _lastLoadErrorShort = shortError;
            _lastLoadErrorFull = fullError;
            try
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    StatusText = "Load failed — check trace log";
                    SyncIndicatorText = shortError;
                    SyncIndicatorTooltip = fullError;
                }).ConfigureAwait(false);
            }
            catch
            {
            }
        }
        finally
        {
            // Always clear IsLoading and release _dataLock if we acquired it.
            if (lockAcquired)
            {
                try
                {
                    if (Volatile.Read(ref _disposed) == 0)
                        await _dispatcher.InvokeAsync(() => IsLoading = false).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (ObjectDisposedException)
                {
                }

                _dataLock.Release();
            }

            // Dispose this load's CancellationTokenSource cleanly.
            ReleaseLoadCts(loadCts);
        }
    }

    /// <summary>
    /// Periodic background poll handler checking SQLite (or CoreService pipe fallback) for newly synced BLE packets
    /// with IDs greater than <see cref="_lastSeenId"/> and incrementally appending them.
    /// </summary>
    /// <param name="cancellationToken">Token cancelled when the timer stops.</param>
    /// <returns>A <see cref="Task"/> representing one poll cycle.</returns>
    public async Task PollForNewDataAsync(CancellationToken cancellationToken = default)
    {
        // Skip polling if disposed, in Demo Mode, or if a previous poll tick is still running.
        if (Volatile.Read(ref _disposed) != 0 || IsDemoMode)
            return;
        if (Interlocked.CompareExchange(ref _isPolling, 1, 0) != 0)
            return;

        // Link the timer's token with _disposeCts so disposal cancels any in-flight DB query immediately.
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _disposeCts.Token);
        CancellationToken token = linkedCts.Token;

        bool lockAcquired = false;
        try
        {
            // Try a non-blocking lock acquisition (0 ms timeout); if a manual load holds the lock, skip this tick.
            if (!await _dataLock.WaitAsync(0, token).ConfigureAwait(false))
                return;
            lockAcquired = true;

            if (IsDemoMode)
                return;

            // Check if the day rolled over (e.g. Today bounds changed at midnight) or if initial load hasn't completed.
            DataRange currentRange = SelectedRange;
            (DateTime? startInclusive, DateTime? endExclusive) = GetRangeBounds(currentRange);
            bool isRollingWindow = currentRange is DataRange.Last12Hours or DataRange.Last24Hours;
            if (!_hasLoadedRange ||
                (!isRollingWindow && (startInclusive != _loadedRangeStart || endExclusive != _loadedRangeEnd)))
            {
                await LoadDataCoreAsync(currentRange, token).ConfigureAwait(false);
                return;
            }

            // Query only the max advertisement ID first (cheap watermark check).
            int watermark = await _repository.GetMaxAdvertisementIdAsync(token).ConfigureAwait(false);
            bool isUnboundedPipe = watermark == SqliteBleDataRepository.UnboundedPipeWatermark;
            DateTime now = _timeProvider.GetLocalNow().DateTime;

            // Fast-path: no new rows in SQLite since _lastSeenId; just refresh "X min ago" labels.
            if (!isUnboundedPipe && watermark <= _lastSeenId)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    _lastSyncAt = now;
                    UpdateSyncIndicator(now);
                    RefreshSensorAges(now);
                }, token).ConfigureAwait(false);
                return;
            }

            // Fetch only rows newer than _lastSeenId up to the watermark.
            int? afterIdExclusive = isUnboundedPipe
                ? (_lastSeenId > 0 ? _lastSeenId : null)
                : _lastSeenId;

            IReadOnlyList<BleAdvertisementProjection> newAdvertisements = await _repository
                .GetAdvertisementsAsync(startInclusive, isRollingWindow ? null : endExclusive, afterIdExclusive, watermark, token)
                .ConfigureAwait(false);

            // Deduplicate against IDs already received over the live NamedPipe.
            var unseen = FilterUnseenAdvertisements(newAdvertisements);
            int batchMaxId = GetMaxAdvertisementId(newAdvertisements, _lastSeenId);
            if (unseen.Count == 0)
            {
                _lastSeenId = isUnboundedPipe ? batchMaxId : watermark;
                await _dispatcher.InvokeAsync(() =>
                {
                    _lastSyncAt = now;
                    UpdateSyncIndicator(now);
                    RefreshSensorAges(now);
                }, token).ConfigureAwait(false);
                return;
            }

            // Decode and append the genuinely new packets to charts, inspector, sensors, and summary.
            await AppendBleAdvertisementsAsync(unseen, now, $"Synced +{unseen.Count:N0} packets", token).ConfigureAwait(false);

            _lastSeenId = isUnboundedPipe ? batchMaxId : watermark;
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceError("Failed to poll synced BLE data: {0}", ex);
        }
        finally
        {
            if (lockAcquired)
                _dataLock.Release();

            // Reset atomic polling flag so future timer ticks can run.
            Interlocked.Exchange(ref _isPolling, 0);
        }
    }

    /// <summary>
    /// Queries SQLite for all BLE advertisements inside <paramref name="range"/>, decodes them on a
    /// background thread, replaces all charts/inspector/sensor cards/KPIs on the UI thread, and records
    /// the loaded watermark and seen IDs (must be called while holding <see cref="_dataLock"/>).
    /// </summary>
    /// <param name="range">Time range to load.</param>
    /// <param name="cancellationToken">Token cancelled if a newer load supersedes this one or app disposes.</param>
    /// <returns>A <see cref="Task"/> representing the core load operation.</returns>
    private async Task LoadDataCoreAsync(DataRange range, CancellationToken cancellationToken)
    {
        // Time the full load+decode pipeline for the status bar diagnostic readout.
        var sw = Stopwatch.StartNew();
        (DateTime? startInclusive, DateTime? endExclusive) = GetRangeBounds(range);
        int watermark = await _repository.GetMaxAdvertisementIdAsync(cancellationToken).ConfigureAwait(false);

        // Skip querying rows if the database is empty (watermark <= 0).
        IReadOnlyList<BleAdvertisementProjection> advertisements = watermark > 0
            ? await _repository
                .GetAdvertisementsAsync(startInclusive, endExclusive, null, watermark, cancellationToken)
                .ConfigureAwait(false)
            : Array.Empty<BleAdvertisementProjection>();

        // Decode raw 0x03DA payloads on a thread-pool worker so the UI stays responsive.
        DecodedSensorBatch decoded = advertisements.Count > 0
            ? await Task.Run(() => _decoder.Decode(advertisements), cancellationToken).ConfigureAwait(false)
            : DecodedSensorBatch.Empty;

        cancellationToken.ThrowIfCancellationRequested();
        sw.Stop();

        DateTime updateTimestamp = _timeProvider.GetLocalNow().DateTime;

        // Marshal all ObservableCollection and ViewModel property replacements onto the WPF UI thread.
        await _dispatcher.InvokeAsync(() =>
        {
            TelegramInspector.ReplaceAll(decoded.Telegrams);
            Chart.ChartItemsTemperature.ReplaceAll(decoded.Temperatures);
            Chart.ChartItemsHumidity.ReplaceAll(decoded.Humidities);
            Chart.ChartItemsIllumination.ReplaceAll(decoded.Illuminations);
            Chart.ChartItemsVoltage.ReplaceAll(decoded.Voltages);
            Chart.ChartItemsRssi.ReplaceAll(decoded.Rssis);
            Chart.NotifyDataCountsChanged();

            ReplaceSensors(decoded.Sensors, updateTimestamp);

            _temperatureStats = decoded.TemperatureStats;
            _humidityStats = decoded.HumidityStats;
            _illuminationStats = decoded.IlluminationStats;
            _voltageStats = decoded.VoltageStats;
            _rssiStats = decoded.RssiStats;

            Summary.Update(
                _temperatureStats,
                _humidityStats,
                _illuminationStats,
                _voltageStats,
                TotalDatasetPoints(),
                Sensors.Count,
                updateTimestamp);

            _lastSyncAt = updateTimestamp;
            Chart.ActiveRangeSummary = FormatActiveRangeSummary(range, startInclusive, endExclusive);
            StatusText = $"{FormatRangeLabel(range)} · {advertisements.Count:N0} packets ({sw.ElapsedMilliseconds} ms)";
            UpdateSyncIndicator(updateTimestamp);
        }, cancellationToken).ConfigureAwait(false);

        // If the repository is using the unbounded pipe fallback, derive the last seen ID from returned rows.
        int resolvedLastSeenId = watermark == SqliteBleDataRepository.UnboundedPipeWatermark
            ? GetMaxAdvertisementId(advertisements, 0)
            : watermark;

        // Record range bounds, clear previous load errors, and seed the deduplication ID set.
        _loadedRangeStart = startInclusive;
        _loadedRangeEnd = endExclusive;
        _hasLoadedRange = true;
        _lastLoadErrorShort = null;
        _lastLoadErrorFull = null;
        _lastSeenId = resolvedLastSeenId;
        _seenBleIds.Clear();
        for (int i = 0; i < advertisements.Count; i++)
        {
            if (advertisements[i].Id > 0)
                _seenBleIds.Add(advertisements[i].Id);
        }
    }

    /// <summary>
    /// Event handler invoked when CoreService connects or reconnects over the NamedPipe;
    /// triggers an asynchronous catch-up read from storage.
    /// </summary>
    private void OnCoreServiceConnected()
    {
        // Ignore if disposed or currently viewing in-memory sample data.
        if (Volatile.Read(ref _disposed) != 0 || IsDemoMode)
            return;

        _ = CatchUpFromStorageAsync();
    }

    /// <summary>
    /// Catches up on any BLE advertisements stored while CoreService was disconnected or starting up.
    /// </summary>
    /// <returns>A <see cref="Task"/> representing the catch-up sync.</returns>
    private async Task CatchUpFromStorageAsync()
    {
        // Guard against disposed or demo states.
        if (Volatile.Read(ref _disposed) != 0 || IsDemoMode)
            return;

        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        CancellationToken token = linkedCts.Token;

        bool lockAcquired = false;
        try
        {
            // Wait for exclusive access so catch-up does not collide with LoadDataAsync or PollForNewDataAsync.
            await _dataLock.WaitAsync(token).ConfigureAwait(false);
            lockAcquired = true;

            if (IsDemoMode || Volatile.Read(ref _disposed) != 0)
                return;

            DataRange currentRange = SelectedRange;
            (DateTime? startInclusive, DateTime? endExclusive) = GetRangeBounds(currentRange);
            bool isRollingWindow = currentRange is DataRange.Last12Hours or DataRange.Last24Hours;

            // If we haven't successfully loaded this range yet (or bounds drifted), run a full LoadDataCoreAsync.
            if (!_hasLoadedRange ||
                (!isRollingWindow && (startInclusive != _loadedRangeStart || endExclusive != _loadedRangeEnd)))
            {
                await LoadDataCoreAsync(currentRange, token).ConfigureAwait(false);
                return;
            }

            // Query storage for rows in the active range and append any IDs not yet seen.
            int watermark = await _repository.GetMaxAdvertisementIdAsync(token).ConfigureAwait(false);
            if (watermark <= 0)
                return;

            IReadOnlyList<BleAdvertisementProjection> rows = await _repository
                .GetAdvertisementsAsync(startInclusive, isRollingWindow ? null : endExclusive, null, watermark, token)
                .ConfigureAwait(false);

            var unseen = FilterUnseenAdvertisements(rows);
            if (unseen.Count > 0)
            {
                DateTime now = _timeProvider.GetLocalNow().DateTime;
                await AppendBleAdvertisementsAsync(unseen, now, $"Synced +{unseen.Count:N0} BLE", token).ConfigureAwait(false);
            }

            // Advance _lastSeenId watermark if newer IDs were observed.
            int targetWatermark = watermark == SqliteBleDataRepository.UnboundedPipeWatermark
                ? GetMaxAdvertisementId(rows, _lastSeenId)
                : watermark;
            if (targetWatermark > _lastSeenId)
                _lastSeenId = targetWatermark;
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            // Log catch-up failure and update the sync indicator only if no initial range load succeeded yet.
            Trace.TraceError("Failed to catch up BLE data on CoreService connect: {0}", ex);
            if (!_hasLoadedRange)
            {
                string shortError = FormatShortSyncError(ex);
                string fullError = $"BLE catch-up error ({FormatRangeLabel(SelectedRange)}): {ex.Message}\nDB: {DbPath}";
                _lastLoadErrorShort = shortError;
                _lastLoadErrorFull = fullError;
                try
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        SyncIndicatorText = shortError;
                        SyncIndicatorTooltip = fullError;
                    }).ConfigureAwait(false);
                }
                catch
                {
                }
            }
        }
        finally
        {
            if (lockAcquired)
                _dataLock.Release();
        }
    }

    /// <summary>
    /// Event handler invoked by <see cref="_coreServiceClient"/> when a live batch of BLE advertisements
    /// arrives over the NamedPipe from CoreService.
    /// </summary>
    /// <param name="incoming">Batch of DTOs pushed from CoreService.</param>
    private void OnLiveBleAdvertisementsReceived(IReadOnlyList<BleAdvertisementDto> incoming)
    {
        // Ignore empty batches, disposed state, or Demo Mode.
        if (incoming is null || incoming.Count == 0 || Volatile.Read(ref _disposed) != 0 || IsDemoMode)
            return;

        _ = ProcessLiveBleBatchAsync(incoming);
    }

    /// <summary>
    /// Filters incoming live BLE DTOs against the active time window and <see cref="_seenBleIds"/>,
    /// decodes hex payloads into projections, and appends them to the charts and inspector.
    /// </summary>
    /// <param name="incoming">Live BLE DTO batch from the NamedPipe.</param>
    /// <returns>A <see cref="Task"/> representing live batch processing.</returns>
    private async Task ProcessLiveBleBatchAsync(IReadOnlyList<BleAdvertisementDto> incoming)
    {
        // Double-check lifecycle and Demo Mode before waiting for the lock.
        if (Volatile.Read(ref _disposed) != 0 || IsDemoMode)
            return;

        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        CancellationToken token = linkedCts.Token;

        bool lockAcquired = false;
        try
        {
            await _dataLock.WaitAsync(token).ConfigureAwait(false);
            lockAcquired = true;

            if (IsDemoMode || Volatile.Read(ref _disposed) != 0)
                return;

            DataRange currentRange = SelectedRange;
            (DateTime? startInclusive, DateTime? endExclusive) = GetRangeBounds(currentRange);
            bool isRollingWindow = currentRange is DataRange.Last12Hours or DataRange.Last24Hours;

            // Ensure baseline history is loaded before appending live packets; if DB load fails, still show live packets!
            if (!_hasLoadedRange ||
                (!isRollingWindow && (startInclusive != _loadedRangeStart || endExclusive != _loadedRangeEnd)))
            {
                try
                {
                    await LoadDataCoreAsync(currentRange, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception loadEx)
                {
                    Trace.TraceWarning("Live BLE range reload failed; continuing with live batch: {0}", loadEx.Message);
                    _lastLoadErrorShort = FormatShortSyncError(loadEx);
                    _lastLoadErrorFull = $"BLE load error ({FormatRangeLabel(currentRange)}): {loadEx.Message}\nDB: {DbPath}";
                }
            }

            // Convert eligible DTOs into BleAdvertisementProjection structs.
            var applicable = new List<BleAdvertisementProjection>(incoming.Count);
            int maxIncomingId = _lastSeenId;

            for (int i = 0; i < incoming.Count; i++)
            {
                BleAdvertisementDto dto = incoming[i];
                // Convert UTC timestamps from CoreService to local time to match chart X-axis bounds.
                DateTime ts = dto.ReceivedAt.Kind == DateTimeKind.Utc
                    ? dto.ReceivedAt.ToLocalTime()
                    : dto.ReceivedAt;

                // Skip packets outside the currently selected time window or already processed by ID.
                if (startInclusive.HasValue && ts < startInclusive.Value)
                    continue;
                if (!isRollingWindow && endExclusive.HasValue && ts >= endExclusive.Value)
                    continue;
                if (dto.Id > 0 && !_seenBleIds.Add(dto.Id))
                    continue;

                if (dto.Id > maxIncomingId)
                    maxIncomingId = dto.Id;

                // Decode hex payload (preferring full AdvertisementDataHex over ManufacturerDataHex).
                byte[] payload = Array.Empty<byte>();
                string hex = !string.IsNullOrWhiteSpace(dto.AdvertisementDataHex)
                    ? dto.AdvertisementDataHex
                    : dto.ManufacturerDataHex;
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    try { payload = Convert.FromHexString(hex); }
                    catch { }
                }

                applicable.Add(new BleAdvertisementProjection(dto.Id, ts, dto.DeviceAddress, dto.Rssi, payload));
            }

            // Nothing applicable in the active range? Exit cleanly.
            if (applicable.Count == 0)
                return;

            // Decode and append all applicable live packets, then advance _lastSeenId.
            DateTime now = _timeProvider.GetLocalNow().DateTime;
            await AppendBleAdvertisementsAsync(applicable, now, $"Live +{applicable.Count:N0} BLE", token).ConfigureAwait(false);
            _lastSeenId = maxIncomingId;
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Trace.TraceError("Failed processing live BLE batch: {0}", ex);
        }
        finally
        {
            if (lockAcquired)
                _dataLock.Release();
        }
    }

    /// <summary>
    /// Scans a list of advertisement rows to find the largest row <c>Id</c>, starting from <paramref name="seed"/>.
    /// </summary>
    /// <param name="rows">Advertisement rows returned by the repository.</param>
    /// <param name="seed">Initial minimum/fallback ID.</param>
    /// <returns>Maximum ID found.</returns>
    private static int GetMaxAdvertisementId(IReadOnlyList<BleAdvertisementProjection> rows, int seed)
    {
        // Linear scan for maximum Id.
        int maxId = seed;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Id > maxId)
                maxId = rows[i].Id;
        }
        return maxId;
    }

    /// <summary>
    /// Returns only advertisements whose positive database IDs have not yet been added to <see cref="_seenBleIds"/>.
    /// </summary>
    /// <param name="rows">Candidate rows from SQLite.</param>
    /// <returns>List of unseen rows.</returns>
    private List<BleAdvertisementProjection> FilterUnseenAdvertisements(IReadOnlyList<BleAdvertisementProjection> rows)
    {
        // HashSet.Add returns true only if the ID was not already present.
        var unseen = new List<BleAdvertisementProjection>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Id <= 0 || _seenBleIds.Add(row.Id))
                unseen.Add(row);
        }
        return unseen;
    }

    /// <summary>
    /// Decodes an incremental batch of BLE advertisements on a background thread and appends the resulting
    /// points, telegram rows, sensor updates, and merged KPI statistics on the UI thread.
    /// </summary>
    /// <param name="advertisements">New advertisements to decode and append.</param>
    /// <param name="now">Current local timestamp.</param>
    /// <param name="statusMessage">Status bar message shown after appending.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A <see cref="Task"/> representing the append operation.</returns>
    private async Task AppendBleAdvertisementsAsync(
        IReadOnlyList<BleAdvertisementProjection> advertisements,
        DateTime now,
        string statusMessage,
        CancellationToken token)
    {
        // Decode raw BLE packets on a worker thread.
        DecodedSensorBatch decoded = await Task
            .Run(() => _decoder.Decode(advertisements), token)
            .ConfigureAwait(false);

        token.ThrowIfCancellationRequested();

        // Marshal UI updates to the WPF dispatcher thread.
        await _dispatcher.InvokeAsync(() =>
        {
            TelegramInspector.AppendRange(decoded.Telegrams);
            Chart.ChartItemsTemperature.AddRange(decoded.Temperatures);
            Chart.ChartItemsHumidity.AddRange(decoded.Humidities);
            Chart.ChartItemsIllumination.AddRange(decoded.Illuminations);
            Chart.ChartItemsVoltage.AddRange(decoded.Voltages);
            Chart.ChartItemsRssi.AddRange(decoded.Rssis);

            Chart.NotifyDataCountsChanged();

            RegisterOrUpdateSensors(decoded.Sensors, now);

            // Merge incremental statistics into the running totals.
            _temperatureStats = _temperatureStats.Merge(decoded.TemperatureStats);
            _humidityStats = _humidityStats.Merge(decoded.HumidityStats);
            _illuminationStats = _illuminationStats.Merge(decoded.IlluminationStats);
            _voltageStats = _voltageStats.Merge(decoded.VoltageStats);
            _rssiStats = _rssiStats.Merge(decoded.RssiStats);

            Summary.Update(
                _temperatureStats,
                _humidityStats,
                _illuminationStats,
                _voltageStats,
                TotalDatasetPoints(),
                Sensors.Count,
                now);

            _lastSyncAt = now;
            StatusText = statusMessage;
            // If DB loading failed earlier while live pipe packets are arriving, keep surfacing "Live only · <error>".
            if (!_hasLoadedRange && !string.IsNullOrEmpty(_lastLoadErrorShort))
            {
                const string prefix = "Sync error: ";
                string detail = _lastLoadErrorShort.StartsWith(prefix, StringComparison.Ordinal)
                    ? _lastLoadErrorShort[prefix.Length..]
                    : _lastLoadErrorShort;
                SyncIndicatorText = string.IsNullOrEmpty(detail) ? "Live only · Sync error" : $"Live only · {detail}";
                SyncIndicatorTooltip = $"{statusMessage}\n{_lastLoadErrorFull}";
            }
            else
            {
                UpdateSyncIndicator(now);
            }
        }, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Computes the highest point count across the five BLE chart channels for the Summary badge.
    /// </summary>
    /// <returns>Maximum point count across Temperature, Humidity, Illumination, Voltage, and RSSI.</returns>
    private int TotalDatasetPoints() => Math.Max(
        Math.Max(Chart.ChartItemsTemperature.Count, Chart.ChartItemsHumidity.Count),
        Math.Max(Chart.ChartItemsIllumination.Count, Math.Max(Chart.ChartItemsVoltage.Count, Chart.ChartItemsRssi.Count)));

    /// <summary>
    /// Clears the sidebar sensor list and populates it fresh from <paramref name="discoveredSensors"/>.
    /// </summary>
    /// <param name="discoveredSensors">Sensor summaries decoded for the active dataset.</param>
    /// <param name="now">Current local timestamp.</param>
    private void ReplaceSensors(IReadOnlyList<SensorSummaryInfo> discoveredSensors, DateTime now)
    {
        // Clear sidebar list, lookup dictionary, and chart hidden filter before re-registering sensors.
        Sensors.Clear();
        _sensorLookup.Clear();
        Chart.ClearHiddenSeries();
        RegisterOrUpdateSensors(discoveredSensors, now);
    }

    /// <summary>
    /// Updates existing sidebar sensor cards or creates new <see cref="SensorSeriesViewModel"/> instances
    /// while preserving any previously hidden sensor selections and active sidebar search filter.
    /// </summary>
    /// <param name="discoveredSensors">Sensor summaries from the latest decode batch.</param>
    /// <param name="now">Current local timestamp.</param>
    private void RegisterOrUpdateSensors(IReadOnlyList<SensorSummaryInfo> discoveredSensors, DateTime now)
    {
        string searchQuery = SensorSearchText?.Trim() ?? string.Empty;

        for (int i = 0; i < discoveredSensors.Count; i++)
        {
            SensorSummaryInfo info = discoveredSensors[i];
            // If this sensor already has a card, just update its telemetry in place.
            if (_sensorLookup.TryGetValue(info.DeviceAddress, out var existing))
            {
                existing.UpdateTelemetry(info, now);
                continue;
            }

            // Create a new sensor card wired with visibility-toggle and Solo callbacks.
            var sensorVm = new SensorSeriesViewModel(
                info,
                Sensors.Count,
                now,
                (vm, visible) =>
                {
                    if (visible)
                        _persistedHiddenSensors.Remove(vm.DeviceAddress);
                    else
                        _persistedHiddenSensors.Add(vm.DeviceAddress);
                    Chart.SetSeriesVisibility(vm.DeviceAddress, visible);
                },
                SoloSensor);

            // Re-apply hidden state if the user had unchecked this device before switching ranges.
            if (_persistedHiddenSensors.Contains(info.DeviceAddress))
            {
                sensorVm.IsVisible = false;
                Chart.SetSeriesVisibility(info.DeviceAddress, false);
            }

            // Apply the current sidebar search query so newly discovered sensors respect active filtering.
            if (!string.IsNullOrEmpty(searchQuery))
            {
                sensorVm.IsVisibleInSidebar =
                    sensorVm.DisplayName.Contains(searchQuery, StringComparison.OrdinalIgnoreCase)
                    || sensorVm.DeviceProfile.Contains(searchQuery, StringComparison.OrdinalIgnoreCase);
            }

            _sensorLookup.Add(info.DeviceAddress, sensorVm);
            Sensors.Add(sensorVm);
        }
    }

    /// <summary>
    /// Refreshes the relative "Xs / Xm" age text on every BLE sensor card in the sidebar.
    /// </summary>
    /// <param name="now">Current local timestamp.</param>
    private void RefreshSensorAges(DateTime now)
    {
        // Update each sensor card's LastPacketAgeDisplay.
        for (int i = 0; i < Sensors.Count; i++)
            Sensors[i].RefreshRelativeTime(now);
    }

    /// <summary>
    /// Formats <see cref="SyncIndicatorText"/> and <see cref="SyncIndicatorTooltip"/> based on <see cref="_lastSyncAt"/>.
    /// </summary>
    /// <param name="now">Current local timestamp.</param>
    private void UpdateSyncIndicator(DateTime now)
    {
        // Show default text if no sync timestamp has been recorded yet.
        if (!_lastSyncAt.HasValue)
        {
            SyncIndicatorText = "Synced: < 2m ago";
            SyncIndicatorTooltip = $"SQLite DB: {DbPath}";
            return;
        }

        // Format elapsed minutes since the last sync.
        TimeSpan elapsed = now - _lastSyncAt.Value;
        SyncIndicatorText = elapsed.TotalMinutes < 2
            ? "Synced: < 2 min ago"
            : $"Synced: {(int)elapsed.TotalMinutes} min ago";

        SyncIndicatorTooltip = $"{StatusText}\nLast sync: {_lastSyncAt.Value:HH:mm:ss dd.MM.yyyy}\nDB: {DbPath}";
    }

    /// <summary>
    /// Truncates an exception's first line to a compact 46-character summary for the sync badge.
    /// </summary>
    /// <param name="ex">Exception thrown during load or catch-up.</param>
    /// <returns>Short single-line error label.</returns>
    private static string FormatShortSyncError(Exception ex)
    {
        // Take only the first line of ex.Message and truncate with an ellipsis if longer than 46 chars.
        string raw = ex.Message ?? string.Empty;
        int nl = raw.IndexOfAny(['\r', '\n']);
        string line = (nl >= 0 ? raw[..nl] : raw).Trim();
        if (string.IsNullOrEmpty(line))
            return "Sync error";
        if (line.Length > 46)
            line = string.Concat(line.AsSpan(0, 45), "…");
        return $"Sync error: {line}";
    }

    /// <summary>
    /// Maps a <see cref="DataRange"/> enum value to a short UI label.
    /// </summary>
    /// <param name="range">Time range preset.</param>
    /// <returns>Display label (e.g. "Today", "This Week").</returns>
    private static string FormatRangeLabel(DataRange range) => range switch
    {
        DataRange.Last12Hours => "12h",
        DataRange.Last24Hours => "24h",
        DataRange.Today => "Today",
        DataRange.ThisWeek => "This Week",
        DataRange.All => "All Data",
        DataRange.Custom => "Custom",
        _ => range.ToString()
    };

    /// <summary>
    /// Formats a detailed active range summary including exact dates for Today, This Week, and Custom windows.
    /// </summary>
    /// <param name="range">Selected time range.</param>
    /// <param name="startInclusive">Resolved inclusive start date/time.</param>
    /// <param name="endExclusive">Resolved exclusive end date/time.</param>
    /// <returns>Human-readable summary string.</returns>
    private string FormatActiveRangeSummary(DataRange range, DateTime? startInclusive, DateTime? endExclusive)
    {
        // Include date details for Today, This Week, and Custom; return short label for rolling/all ranges.
        if (range == DataRange.Today && startInclusive.HasValue)
            return $"Today ({startInclusive.Value:yyyy-MM-dd})";

        if (range == DataRange.ThisWeek && startInclusive.HasValue && endExclusive.HasValue)
            return $"This Week ({startInclusive.Value:MM-dd} → {endExclusive.Value.AddDays(-1):MM-dd})";

        if (range == DataRange.All)
            return "All Data";

        if (range == DataRange.Custom)
        {
            (DateTime start, DateTime toDisplay, _) = GetCustomRangeSnapshot();
            return $"{start:yyyy-MM-dd HH:mm:ss} → {toDisplay:yyyy-MM-dd HH:mm:ss}";
        }

        return FormatRangeLabel(range);
    }

    /// <summary>
    /// Thread-safely reads the current <see cref="_customRange"/> tuple under <see cref="_loadCtsSync"/>.
    /// </summary>
    /// <returns>Tuple of custom range timestamps.</returns>
    private (DateTime StartInclusive, DateTime ToInclusiveDisplay, DateTime EndExclusive) GetCustomRangeSnapshot()
    {
        // Synchronize read against concurrent LoadCustomRangeAsync writes.
        lock (_loadCtsSync)
            return _customRange;
    }

    /// <summary>
    /// Resolves a <see cref="DataRange"/> enum value into concrete nullable start/end local <see cref="DateTime"/> bounds.
    /// </summary>
    /// <param name="range">Selected time range.</param>
    /// <returns>Tuple of inclusive start and exclusive end bounds (<c>null</c> means unbounded).</returns>
    private (DateTime? Start, DateTime? End) GetRangeBounds(DataRange range)
    {
        // Compute bounds relative to _timeProvider so tests and midnight rollovers behave deterministically.
        DateTime now = _timeProvider.GetLocalNow().DateTime;
        DateTime today = now.Date;
        return range switch
        {
            DataRange.Last12Hours => (now.AddHours(-12), null),
            DataRange.Last24Hours => (now.AddHours(-24), null),
            DataRange.Today => (today, today.AddDays(1)),
            DataRange.ThisWeek => GetCurrentWeekBounds(today),
            DataRange.All => (null, null),
            DataRange.Custom => GetCustomRangeBounds(),
            _ => throw new ArgumentOutOfRangeException(nameof(range))
        };
    }

    /// <summary>
    /// Extracts nullable Start/End query bounds from the stored custom range tuple.
    /// </summary>
    /// <returns>Tuple of inclusive start and exclusive end bounds.</returns>
    private (DateTime? Start, DateTime? End) GetCustomRangeBounds()
    {
        // Discard the middle display timestamp (underscore '_') and return query bounds.
        (DateTime start, _, DateTime endExclusive) = GetCustomRangeSnapshot();
        return (start, endExclusive);
    }

    /// <summary>
    /// Computes Monday 00:00:00 through next Monday 00:00:00 (exclusive) for the ISO week containing <paramref name="today"/>.
    /// </summary>
    /// <param name="today">Local midnight date.</param>
    /// <returns>Monday-to-Monday week bounds.</returns>
    private static (DateTime? Start, DateTime? End) GetCurrentWeekBounds(DateTime today)
    {
        // Convert DayOfWeek (Sunday=0..Saturday=6) to days elapsed since Monday (Monday=0..Sunday=6).
        int daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        DateTime weekStart = today.AddDays(-daysSinceMonday);
        return (weekStart, weekStart.AddDays(7));
    }

    /// <summary>
    /// Atomically swaps in a new linked <see cref="CancellationTokenSource"/> for an incoming load
    /// and cancels the previous in-flight load if one was running.
    /// </summary>
    /// <returns>The newly created <see cref="CancellationTokenSource"/>.</returns>
    private CancellationTokenSource ReplaceActiveLoadCts()
    {
        // Link to _disposeCts so disposing MainViewModel automatically cancels any active load too.
        var nextCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        CancellationTokenSource? previous;
        lock (_loadCtsSync)
        {
            previous = _activeLoadCts;
            _activeLoadCts = nextCts;
        }

        // Cancel the superseded load outside the lock, ignoring ObjectDisposedException if it just finished.
        try
        {
            previous?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        return nextCts;
    }

    /// <summary>
    /// Clears <see cref="_activeLoadCts"/> if it still points to <paramref name="cts"/> and disposes <paramref name="cts"/>.
    /// </summary>
    /// <param name="cts">The load's <see cref="CancellationTokenSource"/>.</param>
    private void ReleaseLoadCts(CancellationTokenSource cts)
    {
        // Only null out _activeLoadCts if no newer load has already replaced it.
        lock (_loadCtsSync)
        {
            if (ReferenceEquals(_activeLoadCts, cts))
                _activeLoadCts = null;
        }

        cts.Dispose();
    }

    /// <summary>
    /// Deterministically unsubscribes events, cancels pending operations, and disposes child ViewModels,
    /// timers, repositories, and synchronization primitives when the application exits.
    /// </summary>
    public void Dispose()
    {
        // Atomic idempotent guard ensures Dispose runs at most once even if called from multiple places.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        // Detach event handlers first to prevent callbacks arriving during teardown.
        ThemePaletteManager.ThemeApplied -= OnThemeApplied;
        EnOcean.ServiceConnected -= OnCoreServiceConnected;
        if (_coreServiceClient is not null)
            _coreServiceClient.BleAdvertisementsReceived -= OnLiveBleAdvertisementsReceived;

        // Dispose timer and child ViewModels, then cancel all background tokens.
        _timerService.Dispose();
        EnOcean.Dispose();
        TelegramInspector.Dispose();
        _disposeCts.Cancel();

        // Cancel any currently active range-load CTS.
        CancellationTokenSource? activeLoad;
        lock (_loadCtsSync)
        {
            activeLoad = _activeLoadCts;
            _activeLoadCts = null;
        }

        try
        {
            activeLoad?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        // Dispose repositories and synchronization primitives.
        _repository.Dispose();
        _enOceanRepository?.Dispose();
        _disposeCts.Dispose();
        _dataLock.Dispose();
    }
}
