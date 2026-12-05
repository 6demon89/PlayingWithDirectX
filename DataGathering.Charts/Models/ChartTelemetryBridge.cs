// ============================================================================
// File: ChartTelemetryBridge.cs
// What it is: A tiny, allocation-free MVVM bridge object holding an optional link
//             to an IChartTelemetrySource so ViewModels can read FPS, frame time,
//             and drawn point counts without referencing a WPF control class.
// Analogy: Like a cordless baby monitor receiver in the parent's room (ViewModel):
//          when the nursery transmitter (chart View) is plugged in via an
//          Attached Behavior, the receiver reports live stats; when unplugged, it
//          safely reports zeroes instead of crashing or leaking memory.
// Who uses it: ViewModels own an instance and bind it to a chart in XAML via an
//              attached behavior.
// C# keywords:
//   - sealed class : Reference type that cannot be inherited/subclassed.
//   - ? (nullable) : Marks _source as nullable because no view may be attached yet.
//   - ?. / ??      : Null-conditional and null-coalescing operators returning safe defaults.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Lightweight, allocation-free MVVM bridge that lets a ViewModel read live rendering
/// telemetry (<see cref="CurrentFps"/>, <see cref="LastFrameTimeMs"/>, <see cref="LastRenderedPointCount"/>)
/// from an <see cref="IChartTelemetrySource"/> attached declaratively by the View.
/// </summary>
/// <remarks>
/// All property reads return safe <c>0</c> defaults when no chart view is currently attached.
/// </remarks>
public sealed class ChartTelemetryBridge
{
    // Holds the currently attached chart telemetry source, or null when detached.
    private IChartTelemetrySource? _source;

    /// <summary>Gets whether a live <see cref="IChartTelemetrySource"/> is currently attached.</summary>
    /// <remarks>Checked by ViewModels before updating telemetry-dependent KPI cards.</remarks>
    public bool IsAttached => _source is not null;

    /// <summary>Gets the attached chart's most recently measured FPS, or <c>0</c> if detached.</summary>
    /// <remarks>Forwards directly to <see cref="IChartTelemetrySource.CurrentFps"/> with zero allocations.</remarks>
    public double CurrentFps => _source?.CurrentFps ?? 0.0;

    /// <summary>Gets the attached chart's last frame render time in milliseconds, or <c>0</c> if detached.</summary>
    /// <remarks>Forwards directly to <see cref="IChartTelemetrySource.LastFrameTimeMs"/> with zero allocations.</remarks>
    public double LastFrameTimeMs => _source?.LastFrameTimeMs ?? 0.0;

    /// <summary>Gets the number of raw points drawn in the last rendered frame, or <c>0</c> if detached.</summary>
    /// <remarks>Forwards directly to <see cref="IChartTelemetrySource.LastRenderedPointCount"/> with zero allocations.</remarks>
    public int LastRenderedPointCount => _source?.LastRenderedPointCount ?? 0;

    /// <summary>
    /// Connects this bridge to <paramref name="source"/> so telemetry reads return live chart metrics.
    /// </summary>
    /// <param name="source">The chart telemetry source to monitor, or <c>null</c> to clear.</param>
    public void Attach(IChartTelemetrySource? source)
    {
        // Replace the active reference atomically; assigning a reference in .NET is thread-safe.
        _source = source;
    }

    /// <summary>
    /// Disconnects the current telemetry source when a view unloads or detaches.
    /// </summary>
    /// <param name="expectedSource">
    /// Optional expected source reference; when provided, detachment occurs only if that exact
    /// instance is still attached so an older unloading view never detaches a newer view.
    /// </param>
    public void Detach(IChartTelemetrySource? expectedSource = null)
    {
        // Guard against an old view unloading after a new view has already attached.
        if (expectedSource is null || ReferenceEquals(_source, expectedSource))
            _source = null;
    }
}

