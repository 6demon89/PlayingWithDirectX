// ParallelChartDataSeeder.cs: High-throughput multi-threaded synthetic telemetry generator for the demo app.
// Think of it like a multi-lane factory assembly line running on background CPU threads: every tick of a timer,
// it synthesizes realistic multi-channel sensor waveforms (sine, cosine, square-like, and FM waves with noise)
// in parallel so the WPF UI and Direct3D 11 chart renderer stay completely smooth.
// Fits in DataGathering.Charts.Demo as the background data-producer service feeding `ParallelSeedBatch` snapshots
// into the demo ViewModel (for both live streaming and bulk 500k/1M point seeding).
// C# keywords used: `public`, `sealed` (non-inheritable `class`), `IDisposable` (deterministic resource cleanup),
// `lock` (thread synchronization), `PeriodicTimer`, `Parallel.For`, `async`/`await`, `event`, and nullable (`?`).
using System.Diagnostics;

namespace DataGathering.Charts.Demo.Services;

/// <summary>
/// High-throughput multi-threaded data seeder driven by a background <see cref="PeriodicTimer"/>.
/// Uses <see cref="Parallel.For(int, int, ParallelOptions, Action{int})"/> to synthesize multiple
/// realistic telemetry waveforms concurrently (simulating 9 FTDI dongles + 3 Android BLE streams)
/// without ever stalling the WPF UI / D3D11 render thread.
/// </summary>
/// <remarks>
/// Implements <see cref="IDisposable"/> so the background timer and cancellation token can be stopped cleanly on exit.
/// Thread-safety is maintained with <c>lock (_sync)</c> for configuration snapshots and <see cref="Interlocked"/>
/// atomic operations for sample counters.
/// </remarks>
public sealed class ParallelChartDataSeeder : IDisposable
{
    /// <summary>Lock object used with <c>lock (_sync)</c> so multiple threads don't read/write settings simultaneously.</summary>
    private readonly object _sync = new();
    /// <summary>Signals cancellation to stop the background timer loop; <c>?</c> means it can be <c>null</c> when stopped.</summary>
    private CancellationTokenSource? _cts;
    /// <summary>Tracks the running background <see cref="Task"/> for the timer loop, or <c>null</c> when idle.</summary>
    private Task? _loopTask;
    /// <summary>Monotonically increasing sample counter shared atomically across batches so X timestamps never overlap.</summary>
    private long _sampleCursor;
    /// <summary>Cumulative count of all points generated since startup or last reset.</summary>
    private long _totalGenerated;
    /// <summary>Guards against using or disposing this instance more than once.</summary>
    private bool _disposed;

    /// <summary>Milliseconds between live timer ticks (default 33 ms ≈ 30 ticks/sec).</summary>
    private int _intervalMs = 33;
    /// <summary>Target total points generated across all channels on each timer tick.</summary>
    private int _batchPointsPerTick = 4_000;
    /// <summary>Number of independent waveform channels to synthesize (1 to 12).</summary>
    private int _channelCount = 6;
    /// <summary>Maximum CPU worker threads to use inside <see cref="Parallel.For(int, int, ParallelOptions, Action{int})"/>.</summary>
    private int _workerThreads = Math.Clamp(Environment.ProcessorCount, 1, 12);

    /// <summary>
    /// Gets the starting UTC Unix timestamp (seconds since 1970-01-01) anchored when this seeder was created.
    /// </summary>
    public double BaseUnixTime { get; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>
    /// Gets the total number of points generated so far.
    /// Uses <see cref="Interlocked.Read(ref long)"/> to safely read a 64-bit counter across threads without a lock.
    /// </summary>
    public long TotalGeneratedPoints => Interlocked.Read(ref _totalGenerated);

    /// <summary>
    /// Gets how long the most recent generation pass took, in milliseconds.
    /// </summary>
    public double LastSeedDurationMs { get; private set; }

    /// <summary>
    /// Gets whether the background timer loop is currently active (<c>true</c>) or stopped (<c>false</c>).
    /// </summary>
    public bool IsRunning => _loopTask is not null && !_loopTask.IsCompleted;

    /// <summary>
    /// Raised on a background thread each time a new <see cref="ParallelSeedBatch"/> finishes generating.
    /// Listeners (like the ViewModel) must marshal updates onto the UI thread before touching WPF controls.
    /// </summary>
    public event Action<ParallelSeedBatch>? BatchGenerated;

    /// <summary>
    /// Updates the seeder's speed, batch size, channel count, and thread parallelism safely while running.
    /// Values are clamped with <see cref="Math.Clamp"/> to stay within safe operating bounds.
    /// </summary>
    /// <param name="intervalMs">Desired delay between live ticks in milliseconds (clamped 10..2000).</param>
    /// <param name="batchPointsPerTick">Total points to generate per tick (clamped 100..200,000).</param>
    /// <param name="channelCount">Number of telemetry channels (clamped 1..12).</param>
    /// <param name="workerThreads">Max worker threads for parallel generation (clamped 1..16).</param>
    public void Configure(int intervalMs, int batchPointsPerTick, int channelCount, int workerThreads)
    {
        // Acquire exclusive lock so the timer loop never sees half-updated configuration fields
        lock (_sync)
        {
            _intervalMs = Math.Clamp(intervalMs, 10, 2000);
            _batchPointsPerTick = Math.Clamp(batchPointsPerTick, 100, 200_000);
            _channelCount = Math.Clamp(channelCount, 1, 12);
            _workerThreads = Math.Clamp(workerThreads, 1, 16);
        }
    }

    /// <summary>
    /// Resets both the sample timeline cursor and total-generated counter back to zero atomically.
    /// </summary>
    public void ResetCursor()
    {
        // Interlocked.Exchange atomically sets the value in a thread-safe single CPU operation
        Interlocked.Exchange(ref _sampleCursor, 0);
        Interlocked.Exchange(ref _totalGenerated, 0);
    }

    /// <summary>
    /// Starts the background <see cref="PeriodicTimer"/> loop if it is not already running.
    /// </summary>
    public void Start()
    {
        lock (_sync)
        {
            // Throw an exception if someone tries to restart a seeder that was already disposed
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Guard against starting a second loop if one is already running
            if (_loopTask is not null && !_loopTask.IsCompleted)
                return;

            // Create a fresh cancellation token and launch RunTimerLoopAsync on a thread-pool thread
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _loopTask = Task.Run(() => RunTimerLoopAsync(token), token);
        }
    }

    /// <summary>
    /// Stops the background timer loop and releases its <see cref="CancellationTokenSource"/>.
    /// </summary>
    public void Stop()
    {
        CancellationTokenSource? cts;
        // Detach references inside the lock so we don't call Cancel/Dispose while holding the lock
        lock (_sync)
        {
            cts = _cts;
            _cts = null;
            _loopTask = null;
        }
        // Null-conditional "?." only calls Cancel/Dispose if cts is not null
        try { cts?.Cancel(); } catch { }
        cts?.Dispose();
    }

    /// <summary>
    /// Synthesizes a large bulk dataset (e.g. 500,000 or 1,000,000 raw points) in parallel across worker threads.
    /// </summary>
    /// <param name="totalPoints">Approximate total number of points to synthesize across all channels.</param>
    /// <param name="channelCount">Number of channels (1..12).</param>
    /// <param name="workerThreads">Worker thread limit (1..16).</param>
    /// <param name="cancellationToken">Optional token to cancel the work early.</param>
    /// <returns>A <see cref="Task{TResult}"/> that resolves to the generated <see cref="ParallelSeedBatch"/>.</returns>
    public Task<ParallelSeedBatch> GenerateBulkAsync(int totalPoints, int channelCount, int workerThreads, CancellationToken cancellationToken = default)
    {
        // Task.Run offloads the CPU-heavy Parallel.For loop to a background thread pool thread
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Reset timeline cursor to 0 for a fresh bulk dataset
            Interlocked.Exchange(ref _sampleCursor, 0);
            return GenerateBatchCore(totalPoints, Math.Clamp(channelCount, 1, 12), Math.Clamp(workerThreads, 1, 16), cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    /// Asynchronous loop that waits on a <see cref="PeriodicTimer"/> and emits batches until cancelled.
    /// </summary>
    /// <param name="cancellationToken">Token used to break out of the loop when <see cref="Stop"/> is called.</param>
    private async Task RunTimerLoopAsync(CancellationToken cancellationToken)
    {
        int activeInterval;
        lock (_sync) activeInterval = _intervalMs;
        var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(activeInterval));

        try
        {
            // WaitForNextTickAsync yields without blocking a thread; ConfigureAwait(false) skips UI context capture
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                // Snapshot current configuration under the lock for this tick
                int targetInterval, batchSize, channels, workers;
                lock (_sync)
                {
                    targetInterval = _intervalMs;
                    batchSize = _batchPointsPerTick;
                    channels = _channelCount;
                    workers = _workerThreads;
                }

                // If the user changed the timer interval in the UI, recreate the PeriodicTimer with the new period
                if (targetInterval != activeInterval)
                {
                    timer.Dispose();
                    activeInterval = targetInterval;
                    timer = new PeriodicTimer(TimeSpan.FromMilliseconds(activeInterval));
                }

                // Generate all channel arrays in parallel and notify subscribers (if any are attached via "?.")
                var batch = GenerateBatchCore(batchSize, channels, workers, cancellationToken);
                BatchGenerated?.Invoke(batch);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when Stop() cancels the token; exit the loop gracefully
        }
        finally
        {
            // Always dispose the PeriodicTimer so no OS timer handle leaks
            timer.Dispose();
        }
    }

    /// <summary>
    /// Core parallel data-synthesis engine shared by both live streaming ticks and one-shot bulk seeding.
    /// </summary>
    /// <param name="totalPoints">Total desired points across all channels.</param>
    /// <param name="channelCount">Number of channels to populate.</param>
    /// <param name="workerThreads">Maximum degree of parallelism.</param>
    /// <param name="ct">Cancellation token respected by <see cref="Parallel.For(int, int, ParallelOptions, Action{int})"/>.</param>
    /// <returns>The completed <see cref="ParallelSeedBatch"/> with timing and histogram samples.</returns>
    private ParallelSeedBatch GenerateBatchCore(int totalPoints, int channelCount, int workerThreads, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        // Divide total points evenly per channel (at least 1 point per channel)
        int pointsPerChannel = Math.Max(1, totalPoints / channelCount);
        // Atomically reserve a contiguous range of sample indices [startIdx .. startIdx + pointsPerChannel)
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
            // Allocate one shared set of arrays and split index ranges into chunks across worker threads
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
            // Multiple channels: each parallel iteration allocates and fills one independent channel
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
            // Round-robin across channels so the histogram reflects all active streams
            int ch = g % channelCount;
            int idx = g / channelCount;
            if (idx < results[ch].Ys.Length)
                histSamples[hIdx++] = results[ch].Ys[idx];
        }

        // Record elapsed time and update cumulative point count
        sw.Stop();
        LastSeedDurationMs = sw.Elapsed.TotalMilliseconds;
        int produced = pointsPerChannel * channelCount;
        Interlocked.Add(ref _totalGenerated, produced);

        return new ParallelSeedBatch(results, produced, LastSeedDurationMs, histSamples);
    }

    /// <summary>
    /// Fills a slice <c>[from, to)</c> of a channel's X, Y, and YLow arrays with deterministic,
    /// thread-safe synthetic sensor waveforms (no shared lock needed).
    /// </summary>
    /// <param name="ch">Channel index, which controls baseline offset, frequency, and waveform shape.</param>
    /// <param name="startIdx">Global starting sample index for this batch.</param>
    /// <param name="from">Start index inside the local destination arrays (inclusive).</param>
    /// <param name="to">End index inside the local destination arrays (exclusive).</param>
    /// <param name="xs">Destination array of X timestamps.</param>
    /// <param name="ys">Destination array of Y values.</param>
    /// <param name="yLows">Destination array of lower-bound Y values.</param>
    private void FillChannelSlice(int ch, long startIdx, int from, int to, double[] xs, float[] ys, float[] yLows)
    {
        // Deterministic fast xorshift32 noise per worker slice (zero contention on Random.Shared)
        uint rng = (uint)((ch + 1) * 73856093 ^ (int)(startIdx + from) * 19349663) | 1u;
        double baseTime = BaseUnixTime;
        // Spread channels vertically so multiple lines are easy to distinguish on screen
        float offset = (ch - 2.5f) * 8.5f;
        float freq1 = 0.0022f + ch * 0.00055f;
        float freq2 = 0.017f + ch * 0.0031f;
        float phase = ch * 0.85f;

        for (int i = from; i < to; i++)
        {
            long sample = startIdx + i;
            // Advance timestamp by 10 ms per sample (100 Hz telemetry timebase)
            xs[i] = baseTime + sample * 0.01; // 100 Hz telemetry timebase

            // Fast bitwise xorshift32 pseudo-random generator mapped to roughly [-0.85, +0.85]
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            float noise = ((rng & 0xFFFF) / 32768f - 1f) * 0.85f;

            // C# switch expression picks a distinct waveform recipe based on channel % 4 ("_" = default case)
            float y = (ch % 4) switch
            {
                0 => 22f + offset + MathF.Sin(sample * freq1 + phase) * 9.5f + MathF.Cos(sample * freq2) * 2.1f + noise,
                1 => 22f + offset + MathF.Cos(sample * freq1 * 1.3f + phase) * 7.2f + MathF.Sin(sample * freq2 * 0.6f) * 3.4f + noise * 1.1f,
                2 => 22f + offset + ((MathF.Sin(sample * freq1 * 0.7f + phase) >= 0f ? 6f : -6f) + MathF.Sin(sample * freq2 * 0.3f) * 1.5f) + noise * 0.5f,
                _ => 22f + offset + MathF.Sin(sample * freq1 * 1.8f + MathF.Sin(sample * 0.0004f) * 4f) * 8.0f + noise * 1.4f
            };

            ys[i] = y;
            // Synthesize a smooth lower envelope below Y for RangeBand / Area chart modes
            yLows[i] = y - (2.6f + MathF.Abs(MathF.Sin(sample * 0.0015f + phase)) * 2.2f);
        }
    }

    /// <summary>
    /// Stops the background timer loop and marks this seeder as disposed.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}

