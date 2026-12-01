// ============================================================================
// File: ChartPointHit.cs
// What it is: Immutable report describing the single closest data point found
//             underneath the mouse cursor when performing hit-testing.
// Analogy: Like a "who won the nearest-pin contest?" result slip listing which
//          series the point belongs to, its index, its (X, Y) data values, its
//          color, and how many pixels away the mouse cursor was.
// Who uses it: Produced by D3DChartHost hit-testing and delivered inside
//              ChartPointEventArgs and hover tooltip updates.
// C# keywords:
//   - readonly record struct : Immutable value type with compiler-generated
//                              properties, constructor, and value equality.
//   - Vector4 : 4-float RGBA color vector from System.Numerics.
// ============================================================================

using System.Numerics;

namespace DataGathering.Charts.Models;

/// <summary>
/// Describes the nearest data point found beneath the mouse cursor during hit-testing.
/// </summary>
/// <param name="SeriesKey">Unique identifier of the series containing the hit point.</param>
/// <param name="PointIndex">Zero-based index of the hit point within that series.</param>
/// <param name="X">Absolute X data value of the point.</param>
/// <param name="Y">Y data value of the point.</param>
/// <param name="SeriesColor">RGBA color of the matched series.</param>
/// <param name="DistancePixels">Euclidean distance in pixels from the cursor to the point.</param>
/// <remarks>
/// Using a <c>readonly record struct</c> avoids heap allocations during high-frequency
/// mouse-move hit-testing across large charts.
/// </remarks>
public readonly record struct ChartPointHit(
    string SeriesKey,
    int PointIndex,
    double X,
    float Y,
    Vector4 SeriesColor,
    double DistancePixels);
