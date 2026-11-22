using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _pollInterval;

    private readonly SemaphoreSlim _dataLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _loadCtsSync = new();
    private readonly Dictionary<string, SensorSeriesViewModel> _sensorLookup = new(StringComparer.Ordinal);
    private CancellationTokenSource? _activeLoadCts;

    private DateTime? _loadedRangeStart;
    private DateTime? _loadedRangeEnd;
    private int _lastSeenId;
    private int _isPolling;
    private int _initialized;
    private int _disposed;

    private SensorStatistics _temperatureStats = SensorStatistics.Empty;
    private SensorStatistics _humidityStats = SensorStatistics.Empty;

    public TelemetrySummaryViewModel Summary { get; } = new();
    public ChartWorkspaceViewModel Chart { get; }
    public TelegramInspectorViewModel TelegramInspector { get; }
    public ObservableCollection<SensorSeriesViewModel> Sensors { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTodaySelected))]
    [NotifyPropertyChangedFor(nameof(IsWeekSelected))]
    [NotifyPropertyChangedFor(nameof(IsAllDataSelected))]
    private DataRange _selectedRange = DataRange.Today;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _dbPath;

    [ObservableProperty]
    private string _statusText = "Ready";

    public bool IsTodaySelected => SelectedRange == DataRange.Today;
    public bool IsWeekSelected => SelectedRange == DataRange.ThisWeek;
    public bool IsAllDataSelected => SelectedRange == DataRange.All;

    public MainViewModel(
        IBleDataRepository repository,
        IBleTelegramDecoder decoder,
        IDispatcherService dispatcher,
        IPeriodicTimerService timerService,
        IAxisPreprocessor xAxisTime,
        IAxisPreprocessor yAxisTemperature,
        IAxisPreprocessor yAxisHumidity,
        TimeProvider? timeProvider = null,
        TimeSpan? pollInterval = null)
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
        _timeProvider = timeProvider ?? TimeProvider.System;
        _pollInterval = pollInterval ?? DefaultPollInterval;

        Chart = new ChartWorkspaceViewModel(xAxisTime, yAxisTemperature, yAxisHumidity);
        TelegramInspector = new TelegramInspectorViewModel(dispatcher);
        _dbPath = _repository.DatabasePath;
    }

    [RelayCommand]
    private async Task InitializeAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
            return;

        await LoadDataAsync(SelectedRange).ConfigureAwait(false);

        if (Volatile.Read(ref _disposed) == 0)
            _timerService.Start(_pollInterval, PollForNewDataAsync);
    }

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
                IsLoading = true;
                StatusText = $"Loading {FormatRangeLabel(range)}...";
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
                await _dispatcher.InvokeAsync(() => StatusText = "Load failed — check trace log").ConfigureAwait(false);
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
            if (startInclusive != _loadedRangeStart || endExclusive != _loadedRangeEnd)
            {
                await LoadDataCoreAsync(currentRange, token).ConfigureAwait(false);
                return;
            }

            int watermark = await _repository.GetMaxAdvertisementIdAsync(token).ConfigureAwait(false);
            if (watermark <= _lastSeenId)
                return;

            IReadOnlyList<BleAdvertisementProjection> newAdvertisements = await _repository
                .GetAdvertisementsAsync(startInclusive, endExclusive, _lastSeenId, watermark, token)
                .ConfigureAwait(false);

            if (newAdvertisements.Count == 0)
            {
                _lastSeenId = watermark;
                return;
            }

            DecodedSensorBatch decoded = await Task
                .Run(() => _decoder.Decode(newAdvertisements), token)
                .ConfigureAwait(false);

            token.ThrowIfCancellationRequested();

            DateTime updateTimestamp = _timeProvider.GetLocalNow().DateTime;

            await _dispatcher.InvokeAsync(() =>
            {
                TelegramInspector.AppendRange(decoded.Telegrams);
                Chart.ChartItemsTemperature.AddRange(decoded.Temperatures);
                Chart.ChartItemsHumidity.AddRange(decoded.Humidities);
                Chart.NotifyDataCountsChanged();

                RegisterSensors(decoded.Sensors);

                _temperatureStats = _temperatureStats.Merge(decoded.TemperatureStats);
                _humidityStats = _humidityStats.Merge(decoded.HumidityStats);
                Summary.Update(
                    _temperatureStats,
                    _humidityStats,
                    Chart.ChartItemsTemperature.Count,
                    Chart.ChartItemsHumidity.Count,
                    Sensors.Count,
                    updateTimestamp);

                StatusText = $"Synced +{newAdvertisements.Count:N0} packets";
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

            ReplaceSensors(decoded.Sensors);

            _temperatureStats = decoded.TemperatureStats;
            _humidityStats = decoded.HumidityStats;
            Summary.Update(
                _temperatureStats,
                _humidityStats,
                Chart.ChartItemsTemperature.Count,
                Chart.ChartItemsHumidity.Count,
                Sensors.Count,
                updateTimestamp);

            StatusText = $"{FormatRangeLabel(range)} · {advertisements.Count:N0} packets ({sw.ElapsedMilliseconds} ms)";
        }, cancellationToken).ConfigureAwait(false);

        _loadedRangeStart = startInclusive;
        _loadedRangeEnd = endExclusive;
        _lastSeenId = watermark;
    }

    private void ReplaceSensors(IReadOnlyList<string> discoveredSensors)
    {
        Sensors.Clear();
        _sensorLookup.Clear();
        Chart.ClearHiddenSeries();
        RegisterSensors(discoveredSensors);
    }

    private void RegisterSensors(IReadOnlyList<string> discoveredSensors)
    {
        for (int i = 0; i < discoveredSensors.Count; i++)
        {
            string address = discoveredSensors[i];
            if (_sensorLookup.ContainsKey(address))
                continue;

            var sensorVm = new SensorSeriesViewModel(
                address,
                Sensors.Count,
                (vm, visible) => Chart.SetSeriesVisibility(vm.DeviceAddress, visible));
            _sensorLookup.Add(address, sensorVm);
            Sensors.Add(sensorVm);
        }
    }

    private static string FormatRangeLabel(DataRange range) => range switch
    {
        DataRange.Today => "Today",
        DataRange.ThisWeek => "This Week",
        DataRange.All => "All Data",
        _ => range.ToString()
    };

    private (DateTime? Start, DateTime? End) GetRangeBounds(DataRange range)
    {
        DateTime today = _timeProvider.GetLocalNow().Date;
        return range switch
        {
            DataRange.Today => (today, today.AddDays(1)),
            DataRange.ThisWeek => GetCurrentWeekBounds(today),
            DataRange.All => (null, null),
            _ => throw new ArgumentOutOfRangeException(nameof(range))
        };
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
