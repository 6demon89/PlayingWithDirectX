// D3DScatterChartHost.cs: Pre-configured GPU-accelerated scatter plot WPF control rendering unlinked circular markers.
// Think of it like plotting pins on a map without connecting strings between them—ideal for seeing individual
// sample distributions, clusters, and outliers.
// Fits in DataGathering.Charts.Controls as a specialized subclass of `D3DChartHost` for XAML or code-behind use.
// C# keywords used: `public`, `class`, `: D3DChartHost` (class inheritance), and `4f` (32-bit `float` literal).

using DataGathering.Charts.Models;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Pre-configured GPU scatter plot control rendering individual data points as circular markers.
/// </summary>
/// <remarks>
/// Configures <see cref="D3DChartHost.ChartType"/> to <see cref="ChartSeriesType.Scatter"/> with 4-pixel
/// <see cref="MarkerShape.Circle"/> markers.
/// </remarks>
public class D3DScatterChartHost : D3DChartHost
{
    /// <summary>
    /// Initializes a new <see cref="D3DScatterChartHost"/> configured for circular scatter markers.
    /// </summary>
    public D3DScatterChartHost()
    {
        // Switch base rendering mode to unlinked point markers with 4 px circles.
        ChartType = ChartSeriesType.Scatter;
        MarkerShape = MarkerShape.Circle;
        MarkerSize = 4f;
    }
}
