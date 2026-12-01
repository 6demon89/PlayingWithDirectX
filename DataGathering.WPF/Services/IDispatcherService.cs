// =============================================================================
// File: IDispatcherService.cs
// Layer: WPF Services (UI Thread Marshaling Contract)
// Purpose:
//   Defines an abstraction over the WPF UI Dispatcher so background tasks can
//   safely run UI-bound updates (like modifying ObservableCollections) on the
//   single thread that owns the WPF window.
// =============================================================================

namespace DataGathering.WPF.Services;

/// <summary>
/// Contract for marshaling (scheduling) an action onto the application's UI thread.
/// </summary>
/// <remarks>
/// In Windows Presentation Foundation (WPF), UI controls and data-bound collections can only be modified by the
/// thread that created them (the "UI thread"). Background threads (such as SQLite queries or timers) call
/// <see cref="InvokeAsync"/> to hand UI updates back to that thread safely.
/// </remarks>
public interface IDispatcherService
{
    /// <summary>
    /// Runs the specified <paramref name="action"/> on the UI thread asynchronously.
    /// </summary>
    /// <param name="action">
    /// A parameterless <see cref="Action"/> delegate (a reference to a method or lambda expression like <c>() =&gt; ... </c>)
    /// containing the code that must execute on the UI thread.
    /// </param>
    /// <param name="cancellationToken">
    /// Optional <see cref="CancellationToken"/> allowing the caller to cancel the queued work before it runs.
    /// </param>
    /// <returns>
    /// A <see cref="Task"/> that completes once <paramref name="action"/> has finished running on the UI thread.
    /// </returns>
    Task InvokeAsync(Action action, CancellationToken cancellationToken = default);
}

