// D3DStemChartHost.cs: Pre-configured GPU-accelerated stem (lollipop) chart WPF control.
// Think of it like a row of lollipops standing up from the baseline—each point draws a thin 1.5-pixel vertical
// stick capped by a 4-pixel round head, making discrete impulses or sparse events easy to inspect.
// Fits in DataGathering.Charts.Controls as a specialized subclass of `D3DChartHost`.
// C# keywords used: `public`, `class`, `: D3DChartHost` (inheritance), and `float` literals (`1.5f`, `4f`).

using DataGathering.Charts.Models;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Pre-configured GPU stem (lollipop) chart control drawing vertical stems from the baseline to circular point caps.
/// </summary>
/// <remarks>
/// Configures <see cref="D3DChartHost.ChartType"/> to <see cref="ChartSeriesType.Stem"/> with 1.5-pixel stems
/// and 4-pixel marker caps.
/// </remarks>
public class D3DStemChartHost : D3DChartHost
{
    /// <summary>
    /// Initializes a new <see cref="D3DStemChartHost"/> with 1.5 px stems and 4 px head markers.
    /// </summary>
    public D3DStemChartHost()
    {
        // Configure vertical lollipop stems topped with 4 px markers.
        ChartType = ChartSeriesType.Stem;
        LineThickness = 1.5f;
        MarkerSize = 4f;
    }
}
