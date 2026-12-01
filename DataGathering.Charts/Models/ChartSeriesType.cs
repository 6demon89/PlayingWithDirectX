// ============================================================================
// File: ChartSeriesType.cs
// What it is: A named menu of chart styles (Line, Area, StepLine, Scatter, Bar,
//             Stem, Spline, RangeBand) telling the GPU renderer how to turn raw
//             (X, Y) points into visible shapes.
// Analogy: Like choosing a graph template in a spreadsheet ("connect dots with
//          a line", "fill under the curve", "draw vertical bars", or "draw a ribbon").
// Who uses it: Configured on ChartSeries.ChartType or D3DChartHost, and matched
//              by SeriesGpuBuffer and HLSL shader dispatch logic.
// C# keywords:
//   - public enum : Named set of integer constants (0..8) representing mutually
//                   exclusive series rendering styles.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Selects the visual geometry used to render a data series on the GPU.
/// Numeric values match the shader dispatch logic in the chart renderer.
/// </summary>
/// <remarks>
/// Each enum integer value maps directly to a specific Direct3D rendering pipeline path
/// and HLSL shader combination.
/// </remarks>
public enum ChartSeriesType
{
    /// <summary>Connected straight line segments between consecutive points.</summary>
    /// <remarks>Numeric value <c>0</c>. Default series style for continuous signals.</remarks>
    Line = 0,

    /// <summary>Line with a translucent shaded fill down to the baseline.</summary>
    /// <remarks>Numeric value <c>1</c>. Combines a top stroke with a filled polygon beneath.</remarks>
    Area = 1,

    /// <summary>Staircase line holding each Y value horizontally until the next X sample.</summary>
    /// <remarks>Numeric value <c>2</c>. Ideal for digital/discrete state changes or sample-and-hold signals.</remarks>
    StepLine = 2,

    /// <summary>Staircase line with a shaded area fill down to the baseline.</summary>
    /// <remarks>Numeric value <c>3</c>. Combines <see cref="StepLine"/> edges with a filled area underneath.</remarks>
    StepArea = 3,

    /// <summary>Disconnected point markers (circles, squares, etc.) without connecting lines.</summary>
    /// <remarks>Numeric value <c>4</c>. Rendered with SDF shapes via <c>Scatter.hlsl</c>.</remarks>
    Scatter = 4,

    /// <summary>Vertical bars extending from the baseline to each point's Y value.</summary>
    /// <remarks>Numeric value <c>5</c>. Rendered as instanced quads via <c>Bar.hlsl</c>.</remarks>
    Bar = 5,

    /// <summary>Lollipop/stem lines from the baseline to each data point with markers.</summary>
    /// <remarks>Numeric value <c>6</c>. Useful for impulse plots and sparse discrete measurements.</remarks>
    Stem = 6,

    /// <summary>Smooth Catmull-Rom curved spline passing through every data point.</summary>
    /// <remarks>Numeric value <c>7</c>. Interpolates smooth curves between adjacent samples.</remarks>
    Spline = 7,

    /// <summary>Shaded ribbon between an upper Y series and a lower YLow series.</summary>
    /// <remarks>Numeric value <c>8</c>. Uses both Y and YLow values for confidence intervals or min/max bands.</remarks>
    RangeBand = 8
}
