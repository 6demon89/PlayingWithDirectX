// ============================================================================
// File: LineStyle.cs
// What it is: Lists the 4 stroke patterns (Solid, Dashed, Dotted, DashDot)
//             available when drawing line, step-line, or spline curves.
// Analogy: Like choosing pen stroke styles on a drafting map: solid line for
//          highways, dashed for trails, dotted for borders, dash-dot for rails.
// Who uses it: Set on ChartSeries.LineStyle and packed into bits 8..11 of
//              ChartConstantBuffer.StyleFlags for Lines.hlsl.
// C# keywords:
//   - public enum : Named set of integer constants (0..3) packed into GPU shader flags.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Selects the dash pattern rendered by <c>Lines.hlsl</c>.
/// The integer value (0..3) is packed into bits 8..11 of <c>ChartConstantBuffer.StyleFlags</c>.
/// </summary>
/// <remarks>
/// Used by <see cref="ChartSeries.LineStyle"/> and evaluated per-pixel in the line pixel shader.
/// </remarks>
public enum LineStyle
{
    /// <summary>Continuous unbroken line (shader style 0).</summary>
    /// <remarks>Default solid stroke with no gaps.</remarks>
    Solid = 0,

    /// <summary>Regular dashes and gaps (shader style 1).</summary>
    /// <remarks>Evenly spaced dashes for secondary or reference curves.</remarks>
    Dashed = 1,

    /// <summary>Small repeating dots (shader style 2).</summary>
    /// <remarks>Fine dotted pattern for subtle guide or baseline series.</remarks>
    Dotted = 2,

    /// <summary>Alternating long dash and short dot pattern (shader style 3).</summary>
    /// <remarks>Distinct centerline-style stroke useful when multiple dashed series overlap.</remarks>
    DashDot = 3
}
