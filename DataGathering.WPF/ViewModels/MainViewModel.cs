using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DataGathering.Common;
using DataGathering.WPF.Models;
using DataGathering.WPF.Services;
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
    private CancellationTokenSource? _activeLoadCts;

    private DateTime? _loadedRangeStart;
    private DateTime? _loadedRangeEnd;
    private int _lastSeenId;
    private int _isPolling;
    private int _initialized;
    private int _disposed;

    private SensorStatistics _temperatureStats = SensorStatistics.Empty;
    private SensorStatistics _humidityStats = SensorStatistics.Empty;

    [ObservableProperty]
    private DataRange _selectedRange = DataRange.Today;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _dbPath;

    [ObservableProperty]
    private string _lastUpdateTime = string.Empty;

    [ObservableProperty]
    private string _temperature = string.Empty;

    [ObservableProperty]
    private string _temperatureLow = string.Empty;

    [ObservableProperty]
    private string _temperatureHigh = string.Empty;

    [ObservableProperty]
    private string _humidity = string.Empty;

    [ObservableProperty]
    private string _humidityLow = string.Empty;

    [ObservableProperty]
    private string _humidityHigh = string.Empty;

    public IAxisPreprocessor XAxisTime { get; }
    public IAxisPreprocessor YAxisTemperature { get; }
    public IAxisPreprocessor YAxisHumidity { get; }

    public BatchObservableCollection<TelegramDescriptor> DecodedSelectedTelegram { get; } = new();
    public BatchObservableCollection<ChartItem> ChartItemsTemperature { get; } = new();
    public BatchObservableCollection<ChartItem> ChartItemsHumidity { get; } = new();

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

        XAxisTime = xAxisTime;
        YAxisTemperature = yAxisTemperature;
        YAxisHumidity = yAxisHumidity;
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
                DecodedSelectedTelegram.AddRange(decoded.Telegrams);
                ChartItemsTemperature.AddRange(decoded.Temperatures);
                ChartItemsHumidity.AddRange(decoded.Humidities);

                _temperatureStats = _temperatureStats.Merge(decoded.TemperatureStats);
                _humidityStats = _humidityStats.Merge(decoded.HumidityStats);
                ApplyStatistics(updateTimestamp);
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

        DateTime updateTimestamp = _timeProvider.GetLocalNow().DateTime;

        await _dispatcher.InvokeAsync(() =>
        {
            DecodedSelectedTelegram.ReplaceAll(decoded.Telegrams);
            ChartItemsTemperature.ReplaceAll(decoded.Temperatures);
            ChartItemsHumidity.ReplaceAll(decoded.Humidities);

            _temperatureStats = decoded.TemperatureStats;
            _humidityStats = decoded.HumidityStats;
            ApplyStatistics(updateTimestamp);
        }, cancellationToken).ConfigureAwait(false);

        _loadedRangeStart = startInclusive;
        _loadedRangeEnd = endExclusive;
        _lastSeenId = watermark;
    }

    private void ApplyStatistics(DateTime updateTimestamp)
    {
        if (_temperatureStats.HasData)
        {
            Temperature = $"{_temperatureStats.Average:0.00} °C";
            TemperatureLow = $"{_temperatureStats.Min:0.00} °C";
            TemperatureHigh = $"{_temperatureStats.Max:0.00} °C";
        }
        else
        {
            Temperature = string.Empty;
            TemperatureLow = string.Empty;
            TemperatureHigh = string.Empty;
        }

        if (_humidityStats.HasData)
        {
            Humidity = $"{_humidityStats.Average:0.00} % r.h.";
            HumidityLow = $"{_humidityStats.Min:0.00} % r.h.";
            HumidityHigh = $"{_humidityStats.Max:0.00} % r.h.";
        }
        else
        {
            Humidity = string.Empty;
            HumidityLow = string.Empty;
            HumidityHigh = string.Empty;
        }

        LastUpdateTime = updateTimestamp.ToString("HH:mm:ss:ff dd.MM.yyyy");
    }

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

