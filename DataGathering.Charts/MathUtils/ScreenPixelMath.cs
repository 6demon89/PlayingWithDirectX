// ScreenPixelMath.cs: Coordinate converter between chart data values and WPF screen pixels, plus fast O(log N)
// binary-search helpers over sorted X-coordinate arrays.
// Think of it like a dual-purpose translator and phonebook lookup: it translates real-world sensor numbers
// (like seconds and temperature) into screen pixel positions (and back when you move the mouse), and jumps straight
// to the visible window of a 500,000-point array without scanning every item one by one.
// Fits in DataGathering.Charts.MathUtils and is used by `SeriesGpuBuffer.SelectVisibleRange` for culling and by
// chart controls for mouse hit-testing, crosshairs, and tooltips.
// C# keywords used: `public`, `sealed` (non-inheritable `class`), `static` (type-level helper methods),
// `out` (output parameters), and value tuple `(double RelX, float Y)`.

using System.Numerics;
using System.Windows;

namespace DataGathering.Charts.MathUtils;

/// <summary>
/// Utility class for mapping between chart data coordinates and WPF screen pixel coordinates,
/// plus fast binary-search helpers over sorted X-coordinate arrays.
/// </summary>
/// <remarks>
/// <c>sealed</c> prevents subclassing. Instance methods convert points using a plot rectangle, while
/// <c>static</c> binary-search methods locate visible ranges and nearest points in O(log N) time.
/// </remarks>
public sealed class ScreenPixelMath
{
    /// <summary>
    /// Converts a chart data point (<paramref name="relX"/>, <paramref name="y"/>) into a WPF screen pixel coordinate
    /// inside <paramref name="plotRect"/>.
    /// </summary>
    /// <param name="relX">X coordinate relative to the chart's X origin (in <see cref="float"/> precision space).</param>
    /// <param name="y">Y coordinate in data units.</param>
    /// <param name="viewMin">Minimum visible (X, Y) data values at the bottom-left of the plot.</param>
    /// <param name="viewMax">Maximum visible (X, Y) data values at the top-right of the plot.</param>
    /// <param name="plotRect">Pixel rectangle of the plot area on screen (where Y grows downward).</param>
    /// <returns>The corresponding screen-space <see cref="Point"/> in device-independent pixels (DIPs).</returns>
    public Point DataToPixel(double relX, float y, Vector2 viewMin, Vector2 viewMax, Rect plotRect)
    {
        // Guard against zero-width or zero-height data spans to avoid dividing by zero.
        double spanX = Math.Max(1e-9, viewMax.X - viewMin.X);
        double spanY = Math.Max(1e-9, viewMax.Y - viewMin.Y);
        // Normalize X to [0..1] across the visible span, then scale and shift by plotRect.Left.
        double px = ((relX - viewMin.X) / spanX) * plotRect.Width + plotRect.Left;
        // Screen Y grows downward while chart Y grows upward, so subtract from plotRect.Bottom.
        double py = plotRect.Bottom - ((y - viewMin.Y) / spanY) * plotRect.Height;
        return new Point(px, py);
    }

    /// <summary>
    /// Inverse of <see cref="DataToPixel"/>: converts a mouse/screen pixel coordinate back into chart data coordinates.
    /// Returns a C# value tuple <c>(double RelX, float Y)</c> so both coordinates can be returned without allocating an object.
    /// </summary>
    /// <param name="pixel">Screen pixel position (for example, mouse cursor location).</param>
    /// <param name="viewMin">Minimum visible (X, Y) data values.</param>
    /// <param name="viewMax">Maximum visible (X, Y) data values.</param>
    /// <param name="plotRect">Pixel rectangle of the plot area.</param>
    /// <returns>A tuple containing the relative X coordinate and Y data value under that pixel.</returns>
    public (double RelX, float Y) PixelToData(Point pixel, Vector2 viewMin, Vector2 viewMax, Rect plotRect)
    {
        // Compute safe non-zero visible data spans.
        double spanX = Math.Max(1e-9, viewMax.X - viewMin.X);
        double spanY = Math.Max(1e-9, viewMax.Y - viewMin.Y);
        // Compute normalized [0..1] fractions along the plot rectangle, guarding against zero-sized rectangles.
        double fx = plotRect.Width > 0 ? (pixel.X - plotRect.Left) / plotRect.Width : 0d;
        double fy = plotRect.Height > 0 ? (pixel.Y - plotRect.Top) / plotRect.Height : 0d;
        // Map normalized X forward from viewMin.X, and normalized Y downward from viewMax.Y.
        double relX = viewMin.X + fx * spanX;
        float y = (float)(viewMax.Y - fy * spanY);
        return (relX, y);
    }

    /// <summary>
    /// Uses O(log N) binary search on a sorted X-coordinate array to find the inclusive range of indices
    /// needed to draw the visible window [<paramref name="viewMinX"/>, <paramref name="viewMaxX"/>],
    /// including one neighbor point outside each edge so connecting line segments do not clip prematurely.
    /// </summary>
    /// <param name="sortedX">Array of X values sorted in ascending order.</param>
    /// <param name="count">Number of valid elements in <paramref name="sortedX"/>.</param>
    /// <param name="viewMinX">Left edge of the visible X range.</param>
    /// <param name="viewMaxX">Right edge of the visible X range.</param>
    /// <param name="startIndex">Outputs the inclusive first index to render.</param>
    /// <param name="endIndex">Outputs the inclusive last index to render (<c>-1</c> when <paramref name="count"/> &lt;= 0).</param>
    public static void FindVisibleIndexWindow(
        float[] sortedX,
        int count,
        float viewMinX,
        float viewMaxX,
        out int startIndex,
        out int endIndex)
    {
        // Guard clause: empty series produces an empty range (endIndex < startIndex).
        if (count <= 0)
        {
            startIndex = 0;
            endIndex = -1;
            return;
        }

        // First binary search (lower bound): find the first index where sortedX[mid] >= viewMinX.
        int lo = 0;
        int hi = count;
        while (lo < hi)
        {
            // (hi - lo) >> 1 divides by 2 safely without integer overflow.
            int mid = lo + ((hi - lo) >> 1);
            if (sortedX[mid] < viewMinX)
                lo = mid + 1;
            else
                hi = mid;
        }
        // Step one index left (clamped at 0) so a line entering from off-screen left is still drawn.
        startIndex = Math.Max(0, lo - 1);

        // Second binary search (upper bound): find the first index where sortedX[mid] > viewMaxX.
        lo = startIndex;
        hi = count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sortedX[mid] <= viewMaxX)
                lo = mid + 1;
            else
                hi = mid;
        }
        // Include that first point past viewMaxX (clamped at count - 1) so lines exiting to the right are drawn.
        endIndex = Math.Min(count - 1, lo);
        // Ensure endIndex is never smaller than startIndex.
        if (endIndex < startIndex)
            endIndex = startIndex;
    }

    /// <summary>
    /// Finds the index of the point in <paramref name="sortedX"/> whose X coordinate is closest to <paramref name="targetX"/>
    /// in O(log N) time (used for mouse hover snapping and crosshair readouts).
    /// </summary>
    /// <param name="sortedX">Array of X values sorted in ascending order.</param>
    /// <param name="count">Number of valid elements in <paramref name="sortedX"/>.</param>
    /// <param name="targetX">The target X coordinate (for example, mouse X in data space).</param>
    /// <returns>The nearest point index, or <c>-1</c> if <paramref name="count"/> &lt;= 0.</returns>
    public static int FindNearestIndexSorted(float[] sortedX, int count, float targetX)
    {
        // Guard clause: return -1 when there are no points.
        if (count <= 0)
            return -1;

        // Binary search for the first element >= targetX.
        int lo = 0;
        int hi = count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sortedX[mid] < targetX)
                lo = mid + 1;
            else
                hi = mid;
        }

        // If targetX is at or before the first point, index 0 is closest.
        if (lo <= 0) return 0;
        // If targetX is beyond the last point, the final index is closest.
        if (lo >= count) return count - 1;

        // Otherwise targetX sits between sortedX[lo - 1] and sortedX[lo]; pick whichever is closer.
        float dLeft = MathF.Abs(targetX - sortedX[lo - 1]);
        float dRight = MathF.Abs(sortedX[lo] - targetX);
        return dLeft <= dRight ? lo - 1 : lo;
    }
}

