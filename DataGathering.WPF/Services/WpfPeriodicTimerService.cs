// =============================================================================
// File: WpfPeriodicTimerService.cs
// Layer: WPF Services (Background Polling Timer Implementation)
// Purpose:
//   Implements IPeriodicTimerService using .NET's modern PeriodicTimer so
//   ViewModels can poll SQLite or run demo updates on a background thread
//   without blocking the UI and without overlapping concurrent ticks.
// =============================================================================

using System.Diagnostics;

namespace DataGathering.WPF.Services;

/// <summary>
/// Thread-safe implementation of <see cref="IPeriodicTimerService"/> built on <see cref="PeriodicTimer"/>.
/// </summary>
/// <remarks>
/// Unlike older callback timers that can fire multiple overlapping ticks if a tick runs slow, <see cref="PeriodicTimer"/>
/// awaits each tick sequentially in an <c>async</c> loop.
/// </remarks>
public sealed class WpfPeriodicTimerService : IPeriodicTimerService
{
    /// <summary>
    /// Synchronization lock object protecting <see cref="_cts"/>, <see cref="_timer"/>, and <see cref="_disposed"/>
    /// against race conditions when <see cref="Start"/>, <see cref="Stop"/>, or <see cref="Dispose"/> are called concurrently.
    /// </summary>
    private readonly object _sync = new();

    /// <summary>
    /// Cancellation source used to signal the running timer loop to stop. Nullable (<c>?</c>) because no timer is active initially.
    /// </summary>
    private CancellationTokenSource? _cts;

    /// <summary>
    /// Active <see cref="PeriodicTimer"/> instance, or <c>null</c> when stopped.
    /// </summary>
    private PeriodicTimer? _timer;

    /// <summary>
    /// Tracks whether <see cref="Dispose"/> has already been called so subsequent operations throw <see cref="ObjectDisposedException"/>.
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// Starts (or restarts) periodic execution of <paramref name="callback"/> every <paramref name="interval"/>.
    /// </summary>
    /// <param name="interval">Positive time span between ticks.</param>
    /// <param name="callback">Asynchronous function called on each tick.</param>
    public void Start(TimeSpan interval, Func<CancellationToken, Task> callback)
    {
        // Validate inputs before taking any locks or allocating timer objects.
        ArgumentNullException.ThrowIfNull(callback);
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "Polling interval must be positive.");

        CancellationTokenSource cts;
        PeriodicTimer timer;

        // Enter critical section so Stop/Start/Dispose cannot interleave and leak a timer.
        lock (_sync)
        {
            // Refuse to start if this service instance has already been disposed.
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Stop and dispose any previously running timer before replacing it.
            StopCore();

            // Create fresh cancellation source and PeriodicTimer for this run.
            cts = new CancellationTokenSource();
            timer = new PeriodicTimer(interval);
            _cts = cts;
            _timer = timer;
        }

        // Fire-and-forget the async loop (_ = ... intentionally discards the Task); exceptions inside are caught by RunLoopAsync.
        _ = RunLoopAsync(timer, callback, cts.Token);
    }

    /// <summary>
    /// Stops the active timer (if any) in a thread-safe manner.
    /// </summary>
    public void Stop()
    {
        // Lock to synchronize with Start() and Dispose().
        lock (_sync)
        {
            StopCore();
        }
    }

    /// <summary>
    /// Background loop that awaits each timer tick and invokes the caller's callback until canceled or disposed.
    /// </summary>
    /// <param name="timer">The <see cref="PeriodicTimer"/> generating ticks.</param>
    /// <param name="callback">The async callback to invoke per tick.</param>
    /// <param name="cancellationToken">Token triggered when <see cref="Stop"/> or <see cref="Dispose"/> is called.</param>
    private static async Task RunLoopAsync(
        PeriodicTimer timer,
        Func<CancellationToken, Task> callback,
        CancellationToken cancellationToken)
    {
        try
        {
            // Wait asynchronously for the next tick; ConfigureAwait(false) avoids forcing continuation back onto the UI thread.
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    // Run the user callback and wait for it to finish before waiting for the next tick.
                    await callback(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // Normal shutdown via Stop/Dispose: exit the loop cleanly.
                    break;
                }
                catch (Exception ex)
                {
                    // Log unexpected callback errors to Trace instead of crashing the whole polling loop.
                    Trace.TraceError("Periodic timer callback failed: {0}", ex);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when WaitForNextTickAsync is canceled by Stop() or Dispose().
        }
        catch (ObjectDisposedException)
        {
            // Expected if the PeriodicTimer is disposed concurrently while waiting for a tick.
        }
    }

    /// <summary>
    /// Cancels and disposes the current timer and cancellation source. Must be called while holding <see cref="_sync"/>.
    /// </summary>
    private void StopCore()
    {
        // Null-conditional operator (?.) safely skips Cancel/Dispose if the field is already null.
        _cts?.Cancel();
        _timer?.Dispose();
        _cts?.Dispose();
        _timer = null;
        _cts = null;
    }

    /// <summary>
    /// Stops any active timer and marks this service as permanently disposed.
    /// </summary>
    public void Dispose()
    {
        // Lock to ensure thread-safe, idempotent disposal (safe to call Dispose more than once).
        lock (_sync)
        {
            // If already disposed, do nothing and return early.
            if (_disposed)
                return;

            _disposed = true;
            StopCore();
        }
    }
}

