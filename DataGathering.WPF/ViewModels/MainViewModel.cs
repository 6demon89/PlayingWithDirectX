using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;

namespace DataGathering.WPF.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(15);

    private readonly IBleDataRepository _repository;
    private readonly IBleTelegramDecoder _decoder;
    private readonly IDispatcherService _dispatcher;
    private readonly IPeriodicTimerService _timerService;
    private readonly IShellService _shellService;
    private readonly ICoreServiceClient? _coreServiceClient;
    private readonly IEnOceanDataRepository? _enOceanRepository;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _pollInterval;

    private readonly SemaphoreSlim _dataLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _loadCtsSync = new();
    private readonly Dictionary<string, SensorSeriesViewModel> _sensorLookup = new(StringComparer.Ordinal);
    private readonly HashSet<string> _persistedHiddenSensors = new(StringComparer.Ordinal);
    private readonly HashSet<int> _seenBleIds = new();
    private CancellationTokenSource? _activeLoadCts;

    private DateTime? _loadedRangeStart;
    private DateTime? _loadedRangeEnd;
    private DateTime? _lastSyncAt;
    private (DateTime StartInclusive, DateTime ToInclusiveDisplay, DateTime EndExclusive) _customRange;
    private int _lastSeenId;
    private bool _hasLoadedRange;
    private string? _lastLoadErrorShort;
    private string? _lastLoadErrorFull;
    private int _isPolling;
    private int _initialized;
    private int _disposed;

    private SensorStatistics _temperatureStats = SensorStatistics.Empty;
    private SensorStatistics _humidityStats = SensorStatistics.Empty;
    private SensorStatistics _illuminationStats = SensorStatistics.Empty;
    private SensorStatistics _voltageStats = SensorStatistics.Empty;
    private SensorStatistics _rssiStats = SensorStatistics.Empty;

    public TelemetrySummaryViewModel Summary { get; } = new();
    public ChartWorkspaceViewModel Chart { get; }
    public TelegramInspectorViewModel TelegramInspector { get; }
    public EnOceanWorkbenchViewModel EnOcean { get; }
    public HelpCenterViewModel Help { get; } = new();
    public ObservableCollection<SensorSeriesViewModel> Sensors { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBleWorkspaceSelected))]
    [NotifyPropertyChangedFor(nameof(IsEnOceanWorkspaceSelected))]
    [NotifyPropertyChangedFor(nameof(IsHelpWorkspaceSelected))]
    private int _selectedWorkspaceIndex;

    public bool IsBleWorkspaceSelected => SelectedWorkspaceIndex == 0;
    public bool IsEnOceanWorkspaceSelected => SelectedWorkspaceIndex == 1;
    public bool IsHelpWorkspaceSelected => SelectedWorkspaceIndex == 2;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTodaySelected))]
    [NotifyPropertyChangedFor(nameof(IsWeekSelected))]
    [NotifyPropertyChangedFor(nameof(IsAllDataSelected))]
    [NotifyPropertyChangedFor(nameof(IsCustomSelected))]
    private DataRange _selectedRange = DataRange.Today;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _dbPath;

    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private string _syncIndicatorText = "Syncing…";

    [ObservableProperty]
    private string _syncIndicatorTooltip = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSidebarCollapsed))]
    private bool _isSidebarExpanded = true;

    public bool IsSidebarCollapsed => !IsSidebarExpanded;

    [ObservableProperty]
    private bool _isHelpDrawerOpen;

    [ObservableProperty]
    private bool _isDemoMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeLabel))]
    [NotifyPropertyChangedFor(nameof(ThemeTooltip))]
    private AppThemePreference _themePreference = AppThemePreference.System;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSensorSearchText))]
    private string _sensorSearchText = string.Empty;

    [ObservableProperty]
    private string? _soloSensorAddress;

    public bool HasSensorSearchText => !string.IsNullOrWhiteSpace(SensorSearchText);

    public string ThemeLabel => ThemePreference switch
    {
        AppThemePreference.Dark => "Dark",
        AppThemePreference.Light => "Light",
        _ => "Auto"
    };

    public string ThemeTooltip => $"Appearance: {ThemeLabel} (click to cycle System → Dark → Light)";

    public bool IsTodaySelected => SelectedRange is DataRange.Today or DataRange.Last24Hours;
    public bool IsWeekSelected => SelectedRange == DataRange.ThisWeek;
    public bool IsAllDataSelected => SelectedRange == DataRange.All;
    public bool IsCustomSelected => SelectedRange == DataRange.Custom;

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
        IEnOceanDataRepository? enOceanRepository = null)
    {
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
        _coreServiceClient = coreServiceClient;
        _enOceanRepository = enOceanRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _pollInterval = pollInterval ?? DefaultPollInterval;

        DateTime localToday = _timeProvider.GetLocalNow().DateTime.Date;
        _customRange = (localToday.AddDays(-1), localToday.AddDays(1).AddSeconds(-1), localToday.AddDays(1));

        EnOcean = new EnOceanWorkbenchViewModel(
            coreServiceClient,
            dispatcher,
            csvExportService: csvExportService,
            openSetupGuide: () => OpenHelpTopic("2"),
            repository: enOceanRepository,
            timeProvider: _timeProvider);
        EnOcean.IsWorkspaceActive = IsEnOceanWorkspaceSelected;
        EnOcean.ServiceConnected += OnCoreServiceConnected;

        if (_coreServiceClient is not null)
            _coreServiceClient.BleAdvertisementsReceived += OnLiveBleAdvertisementsReceived;

        TelegramInspector = new TelegramInspectorViewModel(dispatcher, csvExportService);

        Chart = new ChartWorkspaceViewModel(
            xAxisTime,
            yAxisTemperature,
            yAxisHumidity,
            LoadDataAsync,
            LoadCustomRangeAsync,
            ToggleInspectorDrawer,
            loadSampleData: LoadDemoData,
            openGuide: () => OpenHelpTopic("0"));

        Chart.SelectedRange = _selectedRange;
        Chart.CustomFromDate = _customRange.StartInclusive.Date;
        Chart.CustomFromTimeText = "00:00:00";
        Chart.CustomToDate = localToday;
        Chart.CustomToTimeText = "23:59:59";
        Chart.ActiveRangeSummary = $"Today ({localToday:yyyy-MM-dd})";
        Chart.IsInspectorVisible = TelegramInspector.IsExpanded;
        Chart.IsWorkspaceActive = IsBleWorkspaceSelected;

        Summary.ActiveRangeLabel = Chart.ActiveRangeSummary;
        Summary.SetActiveChannel(Chart.SelectedTabIndex);
        Summary.ConfigureChannelCallback(channelIndex =>
        {
            SelectedWorkspaceIndex = 0;
            Chart.SelectedTabIndex = channelIndex;
        });

        Chart.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ChartWorkspaceViewModel.SelectedTabIndex))
                Summary.SetActiveChannel(Chart.SelectedTabIndex);
            else if (args.PropertyName == nameof(ChartWorkspaceViewModel.ActiveRangeSummary))
                Summary.ActiveRangeLabel = Chart.ActiveRangeSummary;
        };

        TelegramInspector.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(TelegramInspectorViewModel.IsExpanded))
                Chart.IsInspectorVisible = TelegramInspector.IsExpanded;
        };

        _themePreference = ThemePaletteManager.CurrentPreference;
        ThemePaletteManager.ThemeApplied += OnThemeApplied;

        _dbPath = _repository.DatabasePath;
        _syncIndicatorTooltip = $"SQLite DB: {_dbPath}";
    }

    partial void OnSelectedWorkspaceIndexChanged(int value)
    {
        if (value != 0) Chart.IsWorkspaceActive = false;
        if (value != 1) EnOcean.IsWorkspaceActive = false;
        if (value == 0) Chart.IsWorkspaceActive = true;
        if (value == 1) EnOcean.IsWorkspaceActive = true;
    }

    private void OnThemeApplied(bool isLightTheme)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            for (int i = 0; i < Sensors.Count; i++)
                Sensors[i].RefreshThemeBrush();
            EnOcean.RefreshThemeBrushes();
        });
    }

    partial void OnSensorSearchTextChanged(string value)
    {
        string query = value?.Trim() ?? string.Empty;
        for (int i = 0; i < Sensors.Count; i++)
        {
            SensorSeriesViewModel s = Sensors[i];
            s.IsVisibleInSidebar = string.IsNullOrEmpty(query)
                || s.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || s.DeviceProfile.Contains(query, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void ToggleInspectorDrawer()
    {
        TelegramInspector.IsExpanded = !TelegramInspector.IsExpanded;
    }

    [RelayCommand]
    private async Task InitializeAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
            return;

        _ = EnOcean.InitializeAsync();
        await LoadDataAsync(SelectedRange).ConfigureAwait(false);

        if (Volatile.Read(ref _disposed) == 0)
            _timerService.Start(_pollInterval, PollForNewDataAsync);
    }

    [RelayCommand]
    private void SelectBleWorkspace() => SelectedWorkspaceIndex = 0;

    [RelayCommand]
    private void SelectEnOceanWorkspace() => SelectedWorkspaceIndex = 1;

    [RelayCommand]
    private void SelectHelpWorkspace() => SelectedWorkspaceIndex = 2;

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;

    [RelayCommand]
    private void ToggleHelpDrawer() => IsHelpDrawerOpen = !IsHelpDrawerOpen;

    [RelayCommand]
    private void CloseHelpDrawer() => IsHelpDrawerOpen = false;

    [RelayCommand]
    private void CycleTheme()
    {
        AppThemePreference next = ThemePreference switch
        {
            AppThemePreference.System => AppThemePreference.Dark,
            AppThemePreference.Dark => AppThemePreference.Light,
            _ => AppThemePreference.System
        };
        ThemePreference = next;
        ThemePaletteManager.SetThemePreference(next);
    }

    [RelayCommand]
    private void ClearSensorSearch() => SensorSearchText = string.Empty;

    [RelayCommand]
    private void OpenHelpTopic(string? sectionIndexText)
    {
        if (int.TryParse(sectionIndexText, out int sectionIndex))
            Help.SelectedSectionIndex = Math.Clamp(sectionIndex, 0, 4);
        SelectedWorkspaceIndex = 2;
    }

    [RelayCommand]
    private void LoadDemoData()
    {
        DateTime now = _timeProvider.GetLocalNow().DateTime;
        DecodedSensorBatch sample = SampleTelemetryGenerator.GenerateSampleBatch(now);

        IsDemoMode = true;
        SelectedWorkspaceIndex = 0;
        SoloSensorAddress = null;
        _persistedHiddenSensors.Clear();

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

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ExitDemoModeAsync()
    {
        IsDemoMode = false;
        return LoadDataAsync(SelectedRange);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task TodayAsync() => LoadDataAsync(DataRange.Today);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task WeekAsync() => LoadDataAsync(DataRange.ThisWeek);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task AllDataAsync() => LoadDataAsync(DataRange.All);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RefreshAsync()
    {
        IsDemoMode = false;
        return LoadDataAsync(SelectedRange);
    }

    [RelayCommand]
    private void ShowAllSensors()
    {
        SoloSensorAddress = null;
        _persistedHiddenSensors.Clear();
        for (int i = 0; i < Sensors.Count; i++)
            Sensors[i].IsVisible = true;
        Chart.ClearHiddenSeries();
    }

    [RelayCommand]
    private void HideAllSensors()
    {
        SoloSensorAddress = null;
        for (int i = 0; i < Sensors.Count; i++)
        {
            _persistedHiddenSensors.Add(Sensors[i].DeviceAddress);
            Sensors[i].IsVisible = false;
        }
    }

    private void SoloSensor(SensorSeriesViewModel target)
    {
        if (string.Equals(SoloSensorAddress, target.DeviceAddress, StringComparison.Ordinal))
        {
            ShowAllSensors();
            return;
        }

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

    [RelayCommand]
    private void OpenDatabaseFolder() => _shellService.RevealFileInExplorer(DbPath);

    [RelayCommand]
    private void CopyDatabasePath()
    {
        if (string.IsNullOrWhiteSpace(DbPath))
            return;
        try
        {
            Clipboard.SetText(DbPath);
            StatusText = "Copied DB path to clipboard";
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Clipboard copy failed: {0}", ex.Message);
        }
    }

    public Task LoadCustomRangeAsync(DateTime fromInclusive, DateTime toInclusive)
    {
        if (fromInclusive > toInclusive)
            (fromInclusive, toInclusive) = (toInclusive, fromInclusive);

        lock (_loadCtsSync)
        {
            _customRange = (fromInclusive, toInclusive, toInclusive.AddSeconds(1));
        }

        return LoadDataAsync(DataRange.Custom);
    }

    public async Task LoadDataAsync(DataRange range)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        CancellationTokenSource loadCts = ReplaceActiveLoadCts();
        CancellationToken cancellationToken = loadCts.Token;

        bool lockAcquired = false;
        try
        {
            await _dataLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockAcquired = true;

            await _dispatcher.InvokeAsync(() =>
            {
                IsDemoMode = false;
                SelectedRange = range;
                Chart.SelectedRange = range;
                IsLoading = true;
                StatusText = $"Loading {FormatRangeLabel(range)}…";
                SyncIndicatorText = "Syncing…";
            }, cancellationToken).ConfigureAwait(false);

            await LoadDataCoreAsync(range, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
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

            ReleaseLoadCts(loadCts);
        }
    }

    public async Task PollForNewDataAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || IsDemoMode)
            return;
        if (Interlocked.CompareExchange(ref _isPolling, 1, 0) != 0)
            return;

        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _disposeCts.Token);
        CancellationToken token = linkedCts.Token;

        bool lockAcquired = false;
        try
        {
            if (!await _dataLock.WaitAsync(0, token).ConfigureAwait(false))
                return;
            lockAcquired = true;

            if (IsDemoMode)
                return;

            DataRange currentRange = SelectedRange;
            (DateTime? startInclusive, DateTime? endExclusive) = GetRangeBounds(currentRange);
            bool isRollingWindow = currentRange is DataRange.Last12Hours or DataRange.Last24Hours;
            if (!_hasLoadedRange ||
                (!isRollingWindow && (startInclusive != _loadedRangeStart || endExclusive != _loadedRangeEnd)))
            {
                await LoadDataCoreAsync(currentRange, token).ConfigureAwait(false);
                return;
            }

            int watermark = await _repository.GetMaxAdvertisementIdAsync(token).ConfigureAwait(false);
            bool isUnboundedPipe = watermark == SqliteBleDataRepository.UnboundedPipeWatermark;
            DateTime now = _timeProvider.GetLocalNow().DateTime;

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

            int? afterIdExclusive = isUnboundedPipe
                ? (_lastSeenId > 0 ? _lastSeenId : null)
                : _lastSeenId;

            IReadOnlyList<BleAdvertisementProjection> newAdvertisements = await _repository
                .GetAdvertisementsAsync(startInclusive, isRollingWindow ? null : endExclusive, afterIdExclusive, watermark, token)
                .ConfigureAwait(false);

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

            Interlocked.Exchange(ref _isPolling, 0);
        }
    }

    private async Task LoadDataCoreAsync(DataRange range, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        (DateTime? startInclusive, DateTime? endExclusive) = GetRangeBounds(range);
        int watermark = await _repository.GetMaxAdvertisementIdAsync(cancellationToken).ConfigureAwait(false);

        IReadOnlyList<BleAdvertisementProjection> advertisements = watermark > 0
            ? await _repository
                .GetAdvertisementsAsync(startInclusive, endExclusive, null, watermark, cancellationToken)
                .ConfigureAwait(false)
            : Array.Empty<BleAdvertisementProjection>();

        DecodedSensorBatch decoded = advertisements.Count > 0
            ? await Task.Run(() => _decoder.Decode(advertisements), cancellationToken).ConfigureAwait(false)
            : DecodedSensorBatch.Empty;

        cancellationToken.ThrowIfCancellationRequested();
        sw.Stop();

        DateTime updateTimestamp = _timeProvider.GetLocalNow().DateTime;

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

        int resolvedLastSeenId = watermark == SqliteBleDataRepository.UnboundedPipeWatermark
            ? GetMaxAdvertisementId(advertisements, 0)
            : watermark;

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

    private void OnCoreServiceConnected()
    {
        if (Volatile.Read(ref _disposed) != 0 || IsDemoMode)
            return;

        _ = CatchUpFromStorageAsync();
    }

    private async Task CatchUpFromStorageAsync()
    {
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

            if (!_hasLoadedRange ||
                (!isRollingWindow && (startInclusive != _loadedRangeStart || endExclusive != _loadedRangeEnd)))
            {
                await LoadDataCoreAsync(currentRange, token).ConfigureAwait(false);
                return;
            }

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

    private void OnLiveBleAdvertisementsReceived(IReadOnlyList<BleAdvertisementDto> incoming)
    {
        if (incoming is null || incoming.Count == 0 || Volatile.Read(ref _disposed) != 0 || IsDemoMode)
            return;

        _ = ProcessLiveBleBatchAsync(incoming);
    }

    private async Task ProcessLiveBleBatchAsync(IReadOnlyList<BleAdvertisementDto> incoming)
    {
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

            var applicable = new List<BleAdvertisementProjection>(incoming.Count);
            int maxIncomingId = _lastSeenId;

            for (int i = 0; i < incoming.Count; i++)
            {
                BleAdvertisementDto dto = incoming[i];
                DateTime ts = dto.ReceivedAt.Kind == DateTimeKind.Utc
                    ? dto.ReceivedAt.ToLocalTime()
                    : dto.ReceivedAt;

                if (startInclusive.HasValue && ts < startInclusive.Value)
                    continue;
                if (!isRollingWindow && endExclusive.HasValue && ts >= endExclusive.Value)
                    continue;
                if (dto.Id > 0 && !_seenBleIds.Add(dto.Id))
                    continue;

                if (dto.Id > maxIncomingId)
                    maxIncomingId = dto.Id;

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

            if (applicable.Count == 0)
                return;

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

    private static int GetMaxAdvertisementId(IReadOnlyList<BleAdvertisementProjection> rows, int seed)
    {
        int maxId = seed;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Id > maxId)
                maxId = rows[i].Id;
        }
        return maxId;
    }

    private List<BleAdvertisementProjection> FilterUnseenAdvertisements(IReadOnlyList<BleAdvertisementProjection> rows)
    {
        var unseen = new List<BleAdvertisementProjection>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Id <= 0 || _seenBleIds.Add(row.Id))
                unseen.Add(row);
        }
        return unseen;
    }

    private async Task AppendBleAdvertisementsAsync(
        IReadOnlyList<BleAdvertisementProjection> advertisements,
        DateTime now,
        string statusMessage,
        CancellationToken token)
    {
        DecodedSensorBatch decoded = await Task
            .Run(() => _decoder.Decode(advertisements), token)
            .ConfigureAwait(false);

        token.ThrowIfCancellationRequested();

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

    private int TotalDatasetPoints() => Math.Max(
        Math.Max(Chart.ChartItemsTemperature.Count, Chart.ChartItemsHumidity.Count),
        Math.Max(Chart.ChartItemsIllumination.Count, Math.Max(Chart.ChartItemsVoltage.Count, Chart.ChartItemsRssi.Count)));

    private void ReplaceSensors(IReadOnlyList<SensorSummaryInfo> discoveredSensors, DateTime now)
    {
        Sensors.Clear();
        _sensorLookup.Clear();
        Chart.ClearHiddenSeries();
        RegisterOrUpdateSensors(discoveredSensors, now);
    }

    private void RegisterOrUpdateSensors(IReadOnlyList<SensorSummaryInfo> discoveredSensors, DateTime now)
    {
        string searchQuery = SensorSearchText?.Trim() ?? string.Empty;

        for (int i = 0; i < discoveredSensors.Count; i++)
        {
            SensorSummaryInfo info = discoveredSensors[i];
            if (_sensorLookup.TryGetValue(info.DeviceAddress, out var existing))
            {
                existing.UpdateTelemetry(info, now);
                continue;
            }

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

            if (_persistedHiddenSensors.Contains(info.DeviceAddress))
            {
                sensorVm.IsVisible = false;
                Chart.SetSeriesVisibility(info.DeviceAddress, false);
            }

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

    private void RefreshSensorAges(DateTime now)
    {
        for (int i = 0; i < Sensors.Count; i++)
            Sensors[i].RefreshRelativeTime(now);
    }

    private void UpdateSyncIndicator(DateTime now)
    {
        if (!_lastSyncAt.HasValue)
        {
            SyncIndicatorText = "Synced: < 2m ago";
            SyncIndicatorTooltip = $"SQLite DB: {DbPath}";
            return;
        }

        TimeSpan elapsed = now - _lastSyncAt.Value;
        SyncIndicatorText = elapsed.TotalMinutes < 2
            ? "Synced: < 2 min ago"
            : $"Synced: {(int)elapsed.TotalMinutes} min ago";

        SyncIndicatorTooltip = $"{StatusText}\nLast sync: {_lastSyncAt.Value:HH:mm:ss dd.MM.yyyy}\nDB: {DbPath}";
    }

    private static string FormatShortSyncError(Exception ex)
    {
        string raw = ex.Message ?? string.Empty;
        int nl = raw.IndexOfAny(['\r', '\n']);
        string line = (nl >= 0 ? raw[..nl] : raw).Trim();
        if (string.IsNullOrEmpty(line))
            return "Sync error";
        if (line.Length > 46)
            line = string.Concat(line.AsSpan(0, 45), "…");
        return $"Sync error: {line}";
    }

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

    private string FormatActiveRangeSummary(DataRange range, DateTime? startInclusive, DateTime? endExclusive)
    {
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

    private (DateTime StartInclusive, DateTime ToInclusiveDisplay, DateTime EndExclusive) GetCustomRangeSnapshot()
    {
        lock (_loadCtsSync)
            return _customRange;
    }

    private (DateTime? Start, DateTime? End) GetRangeBounds(DataRange range)
    {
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

    private (DateTime? Start, DateTime? End) GetCustomRangeBounds()
    {
        (DateTime start, _, DateTime endExclusive) = GetCustomRangeSnapshot();
        return (start, endExclusive);
    }

    private static (DateTime? Start, DateTime? End) GetCurrentWeekBounds(DateTime today)
    {
        int daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        DateTime weekStart = today.AddDays(-daysSinceMonday);
        return (weekStart, weekStart.AddDays(7));
    }

    private CancellationTokenSource ReplaceActiveLoadCts()
    {
        var nextCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        CancellationTokenSource? previous;
        lock (_loadCtsSync)
        {
            previous = _activeLoadCts;
            _activeLoadCts = nextCts;
        }

        try
        {
            previous?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        return nextCts;
    }

    private void ReleaseLoadCts(CancellationTokenSource cts)
    {
        lock (_loadCtsSync)
        {
            if (ReferenceEquals(_activeLoadCts, cts))
                _activeLoadCts = null;
        }

        cts.Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        ThemePaletteManager.ThemeApplied -= OnThemeApplied;
        EnOcean.ServiceConnected -= OnCoreServiceConnected;
        if (_coreServiceClient is not null)
            _coreServiceClient.BleAdvertisementsReceived -= OnLiveBleAdvertisementsReceived;
        _timerService.Dispose();
        EnOcean.Dispose();
        TelegramInspector.Dispose();
        _disposeCts.Cancel();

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

        _repository.Dispose();
        _enOceanRepository?.Dispose();
        _disposeCts.Dispose();
        _dataLock.Dispose();
    }
}
