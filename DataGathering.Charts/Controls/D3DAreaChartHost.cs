// D3DAreaChartHost.cs: Pre-configured GPU-accelerated area chart WPF control with translucent fill under the curve.
// Think of it like a line graph painted like a mountain silhouette—a crisp 2-pixel outline along the ridge with
// soft 36%-opacity shading down to the baseline.
// Fits in DataGathering.Charts.Controls as a specialized subclass of `D3DChartHost` for XAML dashboards.
// C# keywords used: `public`, `class`, `: D3DChartHost` (inheritance), and `float` literals (`0.36f`, `2f`).

using DataGathering.Charts.Models;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Pre-configured GPU area chart control rendering a line with a semi-transparent shaded region down to the baseline.
/// </summary>
/// <remarks>
/// Sets <see cref="D3DChartHost.ChartType"/> to <see cref="ChartSeriesType.Area"/> with 36% fill opacity
/// and a 2-pixel top outline stroke.
/// </remarks>
public class D3DAreaChartHost : D3DChartHost
{
    /// <summary>
    /// Initializes a new <see cref="D3DAreaChartHost"/> with translucent area fill and 2-pixel top line.
    /// </summary>
    public D3DAreaChartHost()
    {
        // Enable area fill shading (36% opacity) topped by a 2 px outline stroke.
        ChartType = ChartSeriesType.Area;
        FillOpacity = 0.36f;
        LineThickness = 2f;
    }
}
