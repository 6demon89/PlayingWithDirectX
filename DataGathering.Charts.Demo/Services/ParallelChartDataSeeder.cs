using System.Diagnostics;

namespace DataGathering.Charts.Demo.Services;

public sealed record ChannelBatch(int ChannelIndex, double[] Xs, float[] Ys, float[] YLows);

public sealed record ParallelSeedBatch(
    ChannelBatch[] Channels,
    int TotalNewPoints,
    double GenerationMs,
    double[] SampledYForHistogram);

/// <summary>
/// High-throughput multi-threaded data seeder driven by a background <see cref="PeriodicTimer"/>.
/// Uses <see cref="Parallel.For(int, int, ParallelOptions, Action{int})"/> to synthesize multiple
/// realistic telemetry waveforms concurrently (simulating 9 FTDI dongles + 3 Android BLE streams)
/// without ever stalling the WPF UI / D3D11 render thread.
/// </summary>
public sealed class ParallelChartDataSeeder : IDisposable
{
    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private long _sampleCursor;
    private long _totalGenerated;
    private bool _disposed;

    private int _intervalMs = 33;
    private int _batchPointsPerTick = 4_000;
    private int _channelCount = 6;
    private int _workerThreads = Math.Clamp(Environment.ProcessorCount, 1, 12);

    public double BaseUnixTime { get; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public long TotalGeneratedPoints => Interlocked.Read(ref _totalGenerated);
    public double LastSeedDurationMs { get; private set; }
    public bool IsRunning => _loopTask is not null && !_loopTask.IsCompleted;

    public event Action<ParallelSeedBatch>? BatchGenerated;

    public void Configure(int intervalMs, int batchPointsPerTick, int channelCount, int workerThreads)
    {
        lock (_sync)
        {
            _intervalMs = Math.Clamp(intervalMs, 10, 2000);
            _batchPointsPerTick = Math.Clamp(batchPointsPerTick, 100, 200_000);
            _channelCount = Math.Clamp(channelCount, 1, 12);
            _workerThreads = Math.Clamp(workerThreads, 1, 16);
        }
    }

    public void ResetCursor()
    {
        Interlocked.Exchange(ref _sampleCursor, 0);
        Interlocked.Exchange(ref _totalGenerated, 0);
    }

    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_loopTask is not null && !_loopTask.IsCompleted)
                return;

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loopTask = Task.Run(() => RunTimerLoopAsync(token), token);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _cts;
            _cts = null;
            _loopTask = null;
        }
        try { cts?.Cancel(); } catch { }
        cts?.Dispose();
    }

    /// <summary>
    /// Synthesizes a large bulk dataset (e.g. 500,000 or 1,000,000 raw points) in parallel across worker threads.
    /// </summary>
    public Task<ParallelSeedBatch> GenerateBulkAsync(int totalPoints, int channelCount, int workerThreads, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Exchange(ref _sampleCursor, 0);
            return GenerateBatchCore(totalPoints, Math.Clamp(channelCount, 1, 12), Math.Clamp(workerThreads, 1, 16), cancellationToken);
        }, cancellationToken);
    }

    private async Task RunTimerLoopAsync(CancellationToken cancellationToken)
    {
        int activeInterval;
        lock (_sync) activeInterval = _intervalMs;
        var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(activeInterval));

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                int targetInterval, batchSize, channels, workers;
                lock (_sync)
                {
                    targetInterval = _intervalMs;
                    batchSize = _batchPointsPerTick;
                    channels = _channelCount;
                    workers = _workerThreads;
                }

                if (targetInterval != activeInterval)
                {
                    timer.Dispose();
                    activeInterval = targetInterval;
                    timer = new PeriodicTimer(TimeSpan.FromMilliseconds(activeInterval));
                }

                var batch = GenerateBatchCore(batchSize, channels, workers, cancellationToken);
                BatchGenerated?.Invoke(batch);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            timer.Dispose();
        }
    }

    private ParallelSeedBatch GenerateBatchCore(int totalPoints, int channelCount, int workerThreads, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        int pointsPerChannel = Math.Max(1, totalPoints / channelCount);
        long startIdx = Interlocked.Add(ref _sampleCursor, pointsPerChannel) - pointsPerChannel;

        var results = new ChannelBatch[channelCount];
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(workerThreads, 1, Math.Max(1, channelCount)),
            CancellationToken = ct
        };

        // Parallel synthesis per channel (and inner chunking when single channel with huge bulk)
        if (channelCount == 1 && pointsPerChannel >= 20_000 && workerThreads > 1)
        {
            var xs = new double[pointsPerChannel];
            var ys = new float[pointsPerChannel];
            var yLows = new float[pointsPerChannel];
            int chunks = Math.Min(workerThreads, 16);
            int chunkLen = (pointsPerChannel + chunks - 1) / chunks;

            Parallel.For(0, chunks, new ParallelOptions { MaxDegreeOfParallelism = chunks, CancellationToken = ct }, c =>
            {
                int from = c * chunkLen;
                int to = Math.Min(pointsPerChannel, from + chunkLen);
                FillChannelSlice(0, startIdx, from, to, xs, ys, yLows);
            });
            results[0] = new ChannelBatch(0, xs, ys, yLows);
        }
        else
        {
            Parallel.For(0, channelCount, parallelOptions, ch =>
            {
                var xs = new double[pointsPerChannel];
                var ys = new float[pointsPerChannel];
                var yLows = new float[pointsPerChannel];
                FillChannelSlice(ch, startIdx, 0, pointsPerChannel, xs, ys, yLows);
                results[ch] = new ChannelBatch(ch, xs, ys, yLows);
            });
        }

        // Extract compact histogram sample slice (up to 4,000 samples) without blocking render
        int histCount = Math.Min(4000, pointsPerChannel * channelCount);
        var histSamples = new double[histCount];
        int stride = Math.Max(1, (pointsPerChannel * channelCount) / histCount);
        int hIdx = 0;
        for (int g = 0; g < pointsPerChannel * channelCount && hIdx < histCount; g += stride)
        {
            int ch = g % channelCount;
            int idx = g / channelCount;
            if (idx < results[ch].Ys.Length)
                histSamples[hIdx++] = results[ch].Ys[idx];
        }

        sw.Stop();
        LastSeedDurationMs = sw.Elapsed.TotalMilliseconds;
        int produced = pointsPerChannel * channelCount;
        Interlocked.Add(ref _totalGenerated, produced);

        return new ParallelSeedBatch(results, produced, LastSeedDurationMs, histSamples);
    }

    private void FillChannelSlice(int ch, long startIdx, int from, int to, double[] xs, float[] ys, float[] yLows)
    {
        // Deterministic fast xorshift32 noise per worker slice (zero contention on Random.Shared)
        uint rng = (uint)((ch + 1) * 73856093 ^ (int)(startIdx + from) * 19349663) | 1u;
        double baseTime = BaseUnixTime;
        float offset = (ch - 2.5f) * 8.5f;
        float freq1 = 0.0022f + ch * 0.00055f;
        float freq2 = 0.017f + ch * 0.0031f;
        float phase = ch * 0.85f;

        for (int i = from; i < to; i++)
        {
            long sample = startIdx + i;
            xs[i] = baseTime + sample * 0.01; // 100 Hz telemetry timebase

            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            float noise = ((rng & 0xFFFF) / 32768f - 1f) * 0.85f;

            float y = (ch % 4) switch
            {
                0 => 22f + offset + MathF.Sin(sample * freq1 + phase) * 9.5f + MathF.Cos(sample * freq2) * 2.1f + noise,
                1 => 22f + offset + MathF.Cos(sample * freq1 * 1.3f + phase) * 7.2f + MathF.Sin(sample * freq2 * 0.6f) * 3.4f + noise * 1.1f,
                2 => 22f + offset + ((MathF.Sin(sample * freq1 * 0.7f + phase) >= 0f ? 6f : -6f) + MathF.Sin(sample * freq2 * 0.3f) * 1.5f) + noise * 0.5f,
                _ => 22f + offset + MathF.Sin(sample * freq1 * 1.8f + MathF.Sin(sample * 0.0004f) * 4f) * 8.0f + noise * 1.4f
            };

            ys[i] = y;
            yLows[i] = y - (2.6f + MathF.Abs(MathF.Sin(sample * 0.0015f + phase)) * 2.2f);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

