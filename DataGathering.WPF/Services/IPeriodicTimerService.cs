// =============================================================================
// File: IPeriodicTimerService.cs
// Layer: WPF Services (Background Polling Timer Contract)
// Purpose:
//   Defines a simple start/stop timer abstraction used by ViewModels to poll
//   for new database records or refresh sample feeds on a regular interval.
// =============================================================================

namespace DataGathering.WPF.Services;

/// <summary>
/// Contract for a repeatable asynchronous polling timer that runs a callback at fixed intervals.
/// </summary>
/// <remarks>
/// Inherits <see cref="IDisposable"/> so stopping the timer or closing the app cleanly cancels any pending waits
/// and frees underlying OS timer resources.
/// </remarks>
public interface IPeriodicTimerService : IDisposable
{
    /// <summary>
    /// Starts (or restarts) the timer so that <paramref name="callback"/> is invoked repeatedly every <paramref name="interval"/>.
    /// </summary>
    /// <param name="interval">
    /// The <see cref="TimeSpan"/> delay between ticks (for example, 1 second).
    /// </param>
    /// <param name="callback">
    /// An asynchronous delegate (<see cref="Func{T, TResult}"/>) taking a <see cref="CancellationToken"/> and returning
    /// a <see cref="Task"/>. Using <c>Func&lt;CancellationToken, Task&gt;</c> lets the timer <c>await</c> each tick
    /// before scheduling the next, preventing overlapping runs.
    /// </param>
    void Start(TimeSpan interval, Func<CancellationToken, Task> callback);

    /// <summary>
    /// Stops any active timer ticks and cancels in-flight timer waits.
    /// </summary>
    void Stop();
}

