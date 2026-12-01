// ============================================================================
// File: ReferenceLineOrientation.cs
// What it is: Simple two-option switch saying whether a ChartReferenceLine
//             runs horizontally (at a fixed Y threshold) or vertically (at a
//             fixed X marker).
// Analogy: Like choosing between a horizontal "max water level" line or a
//          vertical "race start time" line on a chart.
// Who uses it: Used by ChartReferenceLine.Orientation and D3DChartHost when
//              drawing threshold/marker guidelines.
// C# keywords:
//   - public enum : Named two-value enumeration (0 = Horizontal, 1 = Vertical).
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Specifies whether a <see cref="ChartReferenceLine"/> runs horizontally (constant Y) or vertically (constant X).
/// </summary>
/// <remarks>
/// Determines whether <see cref="ChartReferenceLine.Value"/> is interpreted along the Y axis or X axis.
/// </remarks>
public enum ReferenceLineOrientation
{
    /// <summary>Horizontal threshold line at a fixed Y value.</summary>
    /// <remarks>Spans the full plot width at <c>Y = Value</c>.</remarks>
    Horizontal = 0,

    /// <summary>Vertical marker line at a fixed X value.</summary>
    /// <remarks>Spans the full plot height at <c>X = Value</c>.</remarks>
    Vertical = 1
}
