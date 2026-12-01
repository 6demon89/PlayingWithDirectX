// D3DSplineChartHost.cs: Pre-configured GPU-accelerated smooth spline curve chart WPF control.
// Think of it like bending a flexible drafting strip smoothly through your data points instead of connecting
// them with sharp straight-line corners, drawn with a 2.2-pixel anti-aliased stroke.
// Fits in DataGathering.Charts.Controls as a specialized subclass of `D3DChartHost`.
// C# keywords used: `public`, `class`, `: D3DChartHost` (inheritance), and `2.2f` (32-bit `float` literal).

using DataGathering.Charts.Models;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Pre-configured GPU smooth spline curve chart control.
/// </summary>
/// <remarks>
/// Configures <see cref="D3DChartHost.ChartType"/> to <see cref="ChartSeriesType.Spline"/> with a 2.2-pixel stroke.
/// </remarks>
public class D3DSplineChartHost : D3DChartHost
{
    /// <summary>
    /// Initializes a new <see cref="D3DSplineChartHost"/> with smooth curve interpolation and a 2.2 px stroke.
    /// </summary>
    public D3DSplineChartHost()
    {
        // Use GPU spline interpolation with a slightly heavier 2.2 px curve stroke.
        ChartType = ChartSeriesType.Spline;
        LineThickness = 2.2f;
    }
}
