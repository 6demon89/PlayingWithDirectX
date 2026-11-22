using System.Diagnostics;

namespace DataGathering.WPF.Services;

public sealed class WpfPeriodicTimerService : IPeriodicTimerService
{
    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private PeriodicTimer? _timer;
    private bool _disposed;

    public void Start(TimeSpan interval, Func<CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "Polling interval must be positive.");

        CancellationTokenSource cts;
        PeriodicTimer timer;

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopCore();

            cts = new CancellationTokenSource();
            timer = new PeriodicTimer(interval);
            _cts = cts;
            _timer = timer;
        }

        _ = RunLoopAsync(timer, callback, cts.Token);
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopCore();
        }
    }

    private static async Task RunLoopAsync(
        PeriodicTimer timer,
        Func<CancellationToken, Task> callback,
        CancellationToken cancellationToken)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await callback(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Trace.TraceError("Periodic timer callback failed: {0}", ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void StopCore()
    {
        _cts?.Cancel();
        _timer?.Dispose();
        _cts?.Dispose();
        _timer = null;
        _cts = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            StopCore();
        }
    }
}

