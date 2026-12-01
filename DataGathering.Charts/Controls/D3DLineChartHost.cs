// D3DLineChartHost.cs: Pre-configured GPU-accelerated line chart WPF control built on `D3DChartHost`.
// Think of it like a ready-to-use "Line Chart" appliance where the dial is already turned to `ChartSeriesType.Line`
// so XAML views can drop in `<charts:D3DLineChartHost />` without extra setup.
// Fits in DataGathering.Charts.Controls as a convenience subclass of `D3DChartHost` and the base class of `NewD3DChartHost`.
// C# keywords used: `public` (accessible everywhere), `class`, and `: D3DChartHost` (inherits all GPU rendering,
// zoom/pan, crosshair, and axis behavior from `D3DChartHost`).

using DataGathering.Charts.Models;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Pre-configured GPU-accelerated line chart control inheriting all rendering and interaction from <see cref="D3DChartHost"/>.
/// </summary>
/// <remarks>
/// Sets <see cref="D3DChartHost.ChartType"/> to <see cref="ChartSeriesType.Line"/> in its constructor while
/// exposing every series, axis, and interaction feature of <see cref="D3DChartHost"/>.
/// </remarks>
public class D3DLineChartHost : D3DChartHost
{
    /// <summary>
    /// Initializes a new <see cref="D3DLineChartHost"/> with <see cref="D3DChartHost.ChartType"/> set to <see cref="ChartSeriesType.Line"/>.
    /// </summary>
    public D3DLineChartHost()
    {
        // Configure the base host to render connected line segments.
        ChartType = ChartSeriesType.Line;
    }
}
