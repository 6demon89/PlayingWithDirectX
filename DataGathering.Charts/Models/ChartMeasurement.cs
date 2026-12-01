// ============================================================================
// File: ChartMeasurement.cs
// What it is: Immutable record of a two-point ruler drawn by the user on a
//             chart, automatically calculating horizontal change (DeltaX),
//             vertical change (DeltaY), slope, and percentage change.
// Analogy: Like stretching a digital tape measure between point A and point B
//          on a graph and having it instantly show rise, run, slope, and % gain.
// Who uses it: Created by D3DChartHost in ChartInteractionMode.Measure and drawn
//              by the Direct2D measurement overlay.
// C# keywords:
//   - readonly record struct : Immutable value type with positional properties
//                              and built-in value equality.
//   - Computed properties (=>) : Values calculated on demand from Start/End.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Stores a two-point ruler measurement drawn by the user in Measure mode, along with
/// computed delta, slope, and percentage-change helper properties.
/// </summary>
/// <param name="StartX">Starting X data coordinate.</param>
/// <param name="StartY">Starting Y data coordinate.</param>
/// <param name="EndX">Ending X data coordinate.</param>
/// <param name="EndY">Ending Y data coordinate.</param>
/// <remarks>
/// Safe against division-by-zero: <see cref="Slope"/> returns <c>0</c> when <see cref="DeltaX"/>
/// is near zero, and <see cref="PercentChange"/> returns <c>0</c> when <see cref="StartY"/> is near zero.
/// </remarks>
public readonly record struct ChartMeasurement(
    double StartX,
    float StartY,
    double EndX,
    float EndY)
{
    /// <summary>Gets the horizontal difference (<c>EndX - StartX</c>).</summary>
    /// <remarks>Positive when dragging left-to-right, negative when dragging right-to-left.</remarks>
    public double DeltaX => EndX - StartX;

    /// <summary>Gets the vertical difference (<c>EndY - StartY</c>).</summary>
    /// <remarks>Positive when <see cref="EndY"/> is higher than <see cref="StartY"/>.</remarks>
    public double DeltaY => EndY - StartY;

    /// <summary>Gets the rate of change (<c>DeltaY / DeltaX</c>), or <c>0</c> when <see cref="DeltaX"/> is effectively zero.</summary>
    /// <remarks>Uses a <c>1e-12</c> epsilon check to prevent division by zero on vertical measurements.</remarks>
    public double Slope => Math.Abs(DeltaX) > 1e-12 ? DeltaY / DeltaX : 0d;

    /// <summary>Gets the percentage change relative to <c>|StartY|</c>, or <c>0</c> if <see cref="StartY"/> is near zero.</summary>
    /// <remarks>Uses a <c>1e-6f</c> epsilon check to prevent division by zero when starting near Y = 0.</remarks>
    public double PercentChange => Math.Abs(StartY) > 1e-6f ? (DeltaY / Math.Abs(StartY)) * 100d : 0d;
}
