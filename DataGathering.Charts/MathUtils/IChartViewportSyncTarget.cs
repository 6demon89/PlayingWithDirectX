// IChartViewportSyncTarget.cs: Interface contract implemented by chart controls that participate in
// synchronized X-axis panning and zooming via `ChartSyncBus`.
// Think of it like a standardized power-plug socket: any chart that implements this single method can be plugged
// into `ChartSyncBus` to automatically receive X-range updates from linked charts.
// Fits in DataGathering.Charts.MathUtils alongside `ChartSyncBus` and is implemented by `D3DChartHost` and unit tests.
// C# keywords used: `public` (accessible everywhere) and `interface` (a contract declaring method signatures without bodies).

namespace DataGathering.Charts.MathUtils;

/// <summary>
/// Implemented by chart controls that can receive synchronized X-axis range updates from <see cref="ChartSyncBus"/>.
/// </summary>
/// <remarks>
/// An <c>interface</c> defines only the required method signature so <see cref="ChartSyncBus"/> can coordinate
/// any chart control (or test double) without knowing its concrete class.
/// </remarks>
public interface IChartViewportSyncTarget
{
    /// <summary>
    /// Applies an absolute X-axis viewport range broadcast from another chart in the same sync group.
    /// </summary>
    /// <param name="absMinX">Minimum visible X value in absolute data units.</param>
    /// <param name="absMaxX">Maximum visible X value in absolute data units.</param>
    void ApplySyncedXRange(double absMinX, double absMaxX);
}
