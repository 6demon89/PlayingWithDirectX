// ============================================================================
// File: ChartPoint.cs
// What it is: Lightweight immutable point holding an X coordinate, a primary
//             (or upper) Y coordinate, and an optional lower Y bound (YLow)
//             for shaded range-band charts.
// Analogy: Like a single weather-chart entry storing "Day 5, High: 24°C, Low: 12°C"
//          (or just "High: 24°C, Low: NaN" for a normal single-line chart).
// Who uses it: Used by chart utilities and callers passing individual or
//              range-band data points without allocating heap objects.
// C# keywords:
//   - readonly struct : Immutable value type allocated inline on the stack or
//                       inside arrays with no per-point heap allocation.
//   - float.NaN : "Not a Number" sentinel indicating no lower bound was supplied.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Lightweight point structure supporting an optional lower bound (<see cref="YLow"/>) for range-band plots.
/// </summary>
/// <remarks>
/// Declared as a <c>readonly struct</c> so collections of points incur zero per-element heap allocations.
/// </remarks>
public readonly struct ChartPoint
{
    /// <summary>Gets the X data coordinate.</summary>
    /// <remarks>Stored in 64-bit <see cref="double"/> precision.</remarks>
    public double X { get; }

    /// <summary>Gets the primary (or upper) Y data coordinate.</summary>
    /// <remarks>For <see cref="ChartSeriesType.RangeBand"/> series, this represents the upper band boundary.</remarks>
    public float Y { get; }

    /// <summary>Gets the optional lower Y bound for range bands (<see cref="float.NaN"/> when unused).</summary>
    /// <remarks>Check with <see cref="float.IsNaN(float)"/> before using as a range-band boundary.</remarks>
    public float YLow { get; }

    /// <summary>
    /// Initializes a new <see cref="ChartPoint"/>.
    /// </summary>
    /// <param name="x">X data coordinate.</param>
    /// <param name="y">Primary Y coordinate.</param>
    /// <param name="yLow">Optional lower Y coordinate (defaults to <see cref="float.NaN"/>).</param>
    /// <remarks>Omit <paramref name="yLow"/> for standard single-value series.</remarks>
    public ChartPoint(double x, float y, float yLow = float.NaN)
    {
        // Copy the X, primary Y, and optional lower Y coordinates into read-only properties.
        X = x;
        Y = y;
        YLow = yLow;
    }
}
