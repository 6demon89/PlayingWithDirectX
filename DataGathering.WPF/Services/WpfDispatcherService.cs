// =============================================================================
// File: WpfDispatcherService.cs
// Layer: WPF Services (UI Thread Marshaling Implementation)
// Purpose:
//   Implements IDispatcherService using WPF's System.Windows.Threading.Dispatcher
//   so background workers can safely schedule UI updates back onto the main
//   UI thread without causing cross-thread InvalidOperationExceptions.
// =============================================================================

using System.Windows.Threading;

namespace DataGathering.WPF.Services;

/// <summary>
/// WPF implementation of <see cref="IDispatcherService"/> backed by a WPF <see cref="Dispatcher"/>.
/// </summary>
/// <remarks>
/// <c>sealed</c> means no other class can inherit from <see cref="WpfDispatcherService"/>, which communicates intent
/// and enables slight runtime optimizations.
/// </remarks>
public sealed class WpfDispatcherService : IDispatcherService
{
    /// <summary>
    /// Stores the WPF <see cref="Dispatcher"/> tied to the application's UI thread.
    /// <c>readonly</c> guarantees this field can only be assigned inside the constructor.
    /// </summary>
    private readonly Dispatcher _dispatcher;

    /// <summary>
    /// Initializes a new <see cref="WpfDispatcherService"/> wrapping the provided WPF <see cref="Dispatcher"/>.
    /// </summary>
    /// <param name="dispatcher">The UI thread dispatcher (typically <c>Application.Current.Dispatcher</c>).</param>
    public WpfDispatcherService(Dispatcher dispatcher)
    {
        // Guard clause: fail immediately with ArgumentNullException if a null dispatcher was passed in.
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
    }

    /// <summary>
    /// Executes <paramref name="action"/> immediately if already on the UI thread, or queues it onto the UI thread otherwise.
    /// </summary>
    /// <param name="action">The UI-updating callback to run.</param>
    /// <param name="cancellationToken">Optional token to cancel execution before or while queued.</param>
    /// <returns>A <see cref="Task"/> representing completion of the dispatched work.</returns>
    public Task InvokeAsync(Action action, CancellationToken cancellationToken = default)
    {
        // Guard against a null delegate before touching the dispatcher.
        ArgumentNullException.ThrowIfNull(action);

        // CheckAccess() returns true if the current thread IS the UI thread that owns _dispatcher.
        if (_dispatcher.CheckAccess())
        {
            // Honor cancellation even on the synchronous fast-path.
            cancellationToken.ThrowIfCancellationRequested();
            // Run the action directly without extra thread-hopping overhead.
            action();
            // Return an already-finished Task since the work is done.
            return Task.CompletedTask;
        }

        // We are on a background thread: enqueue the action on the UI thread at Normal priority
        // and return its .Task so callers can 'await' until the UI thread finishes running it.
        return _dispatcher.InvokeAsync(action, DispatcherPriority.Normal, cancellationToken).Task;
    }
}

