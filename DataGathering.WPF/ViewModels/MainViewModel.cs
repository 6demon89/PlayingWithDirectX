using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Charts;
using DataGathering.Pipes;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace DataGathering.WPF.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMinutes(2);

    private readonly IBleDataRepository _repository;
    private readonly IBleTelegramDecoder _decoder;
    private readonly IDispatcherService _dispatcher;
    private readonly IPeriodicTimerService _timerService;
    private readonly IShellService _shellService;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _pollInterval;

    private readonly SemaphoreSlim _dataLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _loadCtsSync = new();
    private readonly Dictionary<string, SensorSeriesViewModel> _sensorLookup = new(StringComparer.Ordinal);
    private CancellationTokenSource? _activeLoadCts;

    private DateTime? _loadedRangeStart;
    private DateTime? _loadedRangeEnd;
    private DateTime? _lastSyncAt;
    private (DateTime StartInclusive, DateTime ToInclusiveDisplay, DateTime EndExclusive) _customRange;
    private int _lastSeenId;
    private int _isPolling;
    private int _initialized;
    private int _disposed;

    private SensorStatistics _temperatureStats = SensorStatistics.Empty;
    private SensorStatistics _humidityStats = SensorStatistics.Empty;

    public TelemetrySummaryViewModel Summary { get; } = new();
    public ChartWorkspaceViewModel Chart { get; }
    public TelegramInspectorViewModel TelegramInspector { get; }
    public EnOceanWorkbenchViewModel EnOcean { get; }
    public ObservableCollection<SensorSeriesViewModel> Sensors { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBleWorkspaceSelected))]
    [NotifyPropertyChangedFor(nameof(IsEnOceanWorkspaceSelected))]
    private int _selectedWorkspaceIndex;

    public bool IsBleWorkspaceSelected => SelectedWorkspaceIndex == 0;
    public bool IsEnOceanWorkspaceSelected => SelectedWorkspaceIndex == 1;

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
        ICoreServiceClient? coreServiceClient = null)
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
        _timeProvider = timeProvider ?? TimeProvider.System;
        _pollInterval = pollInterval ?? DefaultPollInterval;

        DateTime localToday = _timeProvider.GetLocalNow().DateTime.Date;
        _customRange = (localToday.AddDays(-1), localToday.AddDays(1).AddSeconds(-1), localToday.AddDays(1));

        EnOcean = new EnOceanWorkbenchViewModel(coreServiceClient, dispatcher);
        TelegramInspector = new TelegramInspectorViewModel(dispatcher);
        Chart = new ChartWorkspaceViewModel(
            xAxisTime,
            yAxisTemperature,
            yAxisHumidity,
            LoadDataAsync,
            LoadCustomRangeAsync,
            ToggleInspectorDrawer);
        Chart.SelectedRange = _selectedRange;
        Chart.CustomFromDate = _customRange.StartInclusive.Date;
        Chart.CustomFromTimeText = "00:00:00";
        Chart.CustomToDate = localToday;
        Chart.CustomToTimeText = "23:59:59";
        Chart.ActiveRangeSummary = $"Today ({localToday:yyyy-MM-dd})";
        Chart.IsInspectorVisible = TelegramInspector.IsExpanded;

        TelegramInspector.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(TelegramInspectorViewModel.IsExpanded))
                Chart.IsInspectorVisible = TelegramInspector.IsExpanded;
        };

        _dbPath = _repository.DatabasePath;
        _syncIndicatorTooltip = $"SQLite DB: {_dbPath}";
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

        await LoadDataAsync(SelectedRange).ConfigureAwait(false);
        _ = EnOcean.ConnectAndRefreshAsync();

        if (Volatile.Read(ref _disposed) == 0)
            _timerService.Start(_pollInterval, PollForNewDataAsync);
    }

    [RelayCommand]
    private void SelectBleWorkspace() => SelectedWorkspaceIndex = 0;

    [RelayCommand]
    private void SelectEnOceanWorkspace() => SelectedWorkspaceIndex = 1;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task TodayAsync() => LoadDataAsync(DataRange.Today);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task WeekAsync() => LoadDataAsync(DataRange.ThisWeek);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task AllDataAsync() => LoadDataAsync(DataRange.All);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RefreshAsync() => LoadDataAsync(SelectedRange);

    [RelayCommand]
    private void ShowAllSensors()
    {
        for (int i = 0; i < Sensors.Count; i++)
            Sensors[i].IsVisible = true;
        Chart.ClearHiddenSeries();
    }

    [RelayCommand]
    private void OpenDatabaseFolder() => _shellService.RevealFileInExplorer(DbPath);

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
            try
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    StatusText = "Load failed — check trace log";
                    SyncIndicatorText = "Sync error";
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
        if (Volatile.Read(ref _disposed) != 0)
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

            DataRange currentRange = SelectedRange;
            (DateTime? startInclusive, DateTime? endExclusive) = GetRangeBounds(currentRange);
            bool isRollingWindow = currentRange is DataRange.Last12Hours or DataRange.Last24Hours;
            if (!isRollingWindow && (startInclusive != _loadedRangeStart || endExclusive != _loadedRangeEnd))
            {
                await LoadDataCoreAsync(currentRange, token).ConfigureAwait(false);
                return;
            }

            int watermark = await _repository.GetMaxAdvertisementIdAsync(token).ConfigureAwait(false);
            DateTime now = _timeProvider.GetLocalNow().DateTime;

            if (watermark <= _lastSeenId)
            {
                await _dispatcher.InvokeAsync(() =>
                {
                    _lastSyncAt = now;
                    UpdateSyncIndicator(now);
                    RefreshSensorAges(now);
                }, token).ConfigureAwait(false);
                return;
            }

            IReadOnlyList<BleAdvertisementProjection> newAdvertisements = await _repository
                .GetAdvertisementsAsync(startInclusive, isRollingWindow ? null : endExclusive, _lastSeenId, watermark, token)
                .ConfigureAwait(false);

            if (newAdvertisements.Count == 0)
            {
                _lastSeenId = watermark;
                await _dispatcher.InvokeAsync(() =>
                {
                    _lastSyncAt = now;
                    UpdateSyncIndicator(now);
                    RefreshSensorAges(now);
                }, token).ConfigureAwait(false);
                return;
            }

            DecodedSensorBatch decoded = await Task
                .Run(() => _decoder.Decode(newAdvertisements), token)
                .ConfigureAwait(false);

            token.ThrowIfCancellationRequested();

            await _dispatcher.InvokeAsync(() =>
            {
                TelegramInspector.AppendRange(decoded.Telegrams);
                Chart.ChartItemsTemperature.AddRange(decoded.Temperatures);
                Chart.ChartItemsHumidity.AddRange(decoded.Humidities);

                Chart.NotifyDataCountsChanged();

                RegisterOrUpdateSensors(decoded.Sensors, now);

                _temperatureStats = _temperatureStats.Merge(decoded.TemperatureStats);
                _humidityStats = _humidityStats.Merge(decoded.HumidityStats);
                Summary.Update(
                    _temperatureStats,
                    _humidityStats,
                    Chart.ChartItemsTemperature.Count,
                    Chart.ChartItemsHumidity.Count,
                    Sensors.Count,
                    now);

                _lastSyncAt = now;
                StatusText = $"Synced +{newAdvertisements.Count:N0} packets";
                UpdateSyncIndicator(now);
            }, token).ConfigureAwait(false);

            _lastSeenId = watermark;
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
            Chart.NotifyDataCountsChanged();

            ReplaceSensors(decoded.Sensors, updateTimestamp);

            _temperatureStats = decoded.TemperatureStats;
            _humidityStats = decoded.HumidityStats;
            Summary.Update(
                _temperatureStats,
                _humidityStats,
                Chart.ChartItemsTemperature.Count,
                Chart.ChartItemsHumidity.Count,
                Sensors.Count,
                updateTimestamp);

            _lastSyncAt = updateTimestamp;
            Chart.ActiveRangeSummary = FormatActiveRangeSummary(range, startInclusive, endExclusive);
            StatusText = $"{FormatRangeLabel(range)} · {advertisements.Count:N0} packets ({sw.ElapsedMilliseconds} ms)";
            UpdateSyncIndicator(updateTimestamp);
        }, cancellationToken).ConfigureAwait(false);

        _loadedRangeStart = startInclusive;
        _loadedRangeEnd = endExclusive;
        _lastSeenId = watermark;
    }

    private void ReplaceSensors(IReadOnlyList<SensorSummaryInfo> discoveredSensors, DateTime now)
    {
        Sensors.Clear();
        _sensorLookup.Clear();
        Chart.ClearHiddenSeries();
        RegisterOrUpdateSensors(discoveredSensors, now);
    }

    private void RegisterOrUpdateSensors(IReadOnlyList<SensorSummaryInfo> discoveredSensors, DateTime now)
    {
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
                (vm, visible) => Chart.SetSeriesVisibility(vm.DeviceAddress, visible));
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
        _disposeCts.Dispose();
        _dataLock.Dispose();
    }
}
