// D3DBarChartHost.cs: Pre-configured GPU-accelerated vertical bar (column) chart WPF control.
// Think of it like a row of vertical skyscrapers whose heights represent data values, with slight breathing room
// between neighbors (72% bar width) and slightly translucent shading (88% opacity).
// Fits in DataGathering.Charts.Controls as a specialized subclass of `D3DChartHost` and serves as the base class
// for `D3DHistogramChartHost`.
// C# keywords used: `public`, `class`, `: D3DChartHost` (inheritance), and `float` literals (`0.72f`, `0.88f`).

using DataGathering.Charts.Models;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Pre-configured GPU vertical bar/column chart control.
/// </summary>
/// <remarks>
/// Sets <see cref="D3DChartHost.ChartType"/> to <see cref="ChartSeriesType.Bar"/> with a 72% slot width
/// and 88% fill opacity; also serves as the base class for <see cref="D3DHistogramChartHost"/>.
/// </remarks>
public class D3DBarChartHost : D3DChartHost
{
    /// <summary>
    /// Initializes a new <see cref="D3DBarChartHost"/> with 72% slot width and 88% bar opacity.
    /// </summary>
    public D3DBarChartHost()
    {
        // Use Bar mode where each column occupies 72% of its bin width with slight visual separation.
        ChartType = ChartSeriesType.Bar;
        BarWidthFraction = 0.72f;
        FillOpacity = 0.88f;
    }
}
