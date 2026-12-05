// =============================================================================
// File: FakeChartTelemetrySource.cs
// Layer: DataGathering.Charts.Tests (In-Memory Test Double)
// Purpose:
//   Lightweight, hardware-independent implementation of IChartTelemetrySource so
//   unit tests can verify ChartTelemetryBridge attach, read, and guarded-detach
//   behavior without creating a Direct3D device, swap chain, or WPF Window.
// C# Keywords Used:
//   - sealed class : Non-inheritable test double implementing IChartTelemetrySource.
//   - get; set;    : Auto-implemented properties letting tests change live metrics.
// =============================================================================

using DataGathering.Charts.Models;

namespace DataGathering.Charts.Tests;

/// <summary>
/// Pure in-memory stub implementing <see cref="IChartTelemetrySource"/> for unit tests.
/// </summary>
/// <remarks>
/// Allows tests to mutate <see cref="CurrentFps"/>, <see cref="LastFrameTimeMs"/>, and
/// <see cref="LastRenderedPointCount"/> dynamically without GPU or window dependencies.
/// </remarks>
public sealed class FakeChartTelemetrySource : IChartTelemetrySource
{
    /// <summary>Gets or sets the simulated rendering frame rate in frames per second.</summary>
    public double CurrentFps { get; set; }

    /// <summary>Gets or sets the simulated frame render duration in milliseconds.</summary>
    public double LastFrameTimeMs { get; set; }

    /// <summary>Gets or sets the simulated raw point count drawn in the latest frame.</summary>
    public int LastRenderedPointCount { get; set; }
}

