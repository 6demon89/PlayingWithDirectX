// D3DRangeBandChartHost.cs: Pre-configured GPU-accelerated range-band (envelope / confidence interval) chart control.
// Think of it like a shaded weather-forecast ribbon showing both an upper and lower boundary around a signal
// (using each point's `YValue` and `YLowValue`), drawn with 28% translucent fill and 1.8-pixel border edges.
// Fits in DataGathering.Charts.Controls as a specialized subclass of `D3DChartHost`.
// C# keywords used: `public`, `class`, `: D3DChartHost` (inheritance), and `float` literals (`0.28f`, `1.8f`).

using DataGathering.Charts.Models;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Pre-configured GPU range-band (envelope/confidence-interval) chart control.
/// </summary>
/// <remarks>
/// Configures <see cref="D3DChartHost.ChartType"/> to <see cref="ChartSeriesType.RangeBand"/> with 28% band fill
/// opacity and 1.8-pixel boundary strokes.
/// </remarks>
public class D3DRangeBandChartHost : D3DChartHost
{
    /// <summary>
    /// Initializes a new <see cref="D3DRangeBandChartHost"/> with 28% band fill opacity and 1.8 px edge strokes.
    /// </summary>
    public D3DRangeBandChartHost()
    {
        // Shade the region between Y and YLow at 28% opacity with 1.8 px edge lines.
        ChartType = ChartSeriesType.RangeBand;
        FillOpacity = 0.28f;
        LineThickness = 1.8f;
    }
}
