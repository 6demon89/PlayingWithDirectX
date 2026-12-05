// ============================================================================
// File: IChartTelemetrySource.cs
// What it is: A read-only interface (contract) exposing live rendering performance
//             numbers from a chart control (FPS, last frame time, and drawn point
//             count) without exposing any WPF control details.
// Analogy: Like a dashboard speedometer plug: any gauge or ViewModel can read
//          speed and RPM from the plug without knowing which car brand or UI
//          widget sits behind the dashboard.
// Who uses it: Chart controls (such as D3DChartHost) implement this interface,
//              and ChartTelemetryBridge reads from it in MVVM apps.
// C# keywords:
//   - public interface : Contract declaring properties any implementing type must provide.
//   - get;             : Read-only property accessor (callers can read but not overwrite).
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Read-only performance telemetry contract exposed by a chart control so ViewModels
/// can inspect FPS, frame duration, and rendered point count without holding a UI control reference.
/// </summary>
/// <remarks>
/// Reading these properties performs no allocations and does not touch GPU buffers,
/// making it safe to poll from a low-priority UI telemetry timer.
/// </remarks>
public interface IChartTelemetrySource
{
    /// <summary>Gets the most recently measured rendering rate in frames per second (FPS).</summary>
    /// <remarks>Returns <c>0</c> until the first full FPS measurement window elapses.</remarks>
    double CurrentFps { get; }

    /// <summary>Gets the duration in milliseconds of the most recently rendered frame.</summary>
    /// <remarks>Measures CPU + GPU submission work for the active chart viewport.</remarks>
    double LastFrameTimeMs { get; }

    /// <summary>Gets the total number of raw data points drawn in the most recently rendered frame.</summary>
    /// <remarks>Reflects unaggregated raw data throughput drawn by Direct3D.</remarks>
    int LastRenderedPointCount { get; }
}

