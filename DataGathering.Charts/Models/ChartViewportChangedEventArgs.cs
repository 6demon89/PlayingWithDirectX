// ============================================================================
// File: ChartViewportChangedEventArgs.cs
// What it is: Event payload emitted whenever the chart's visible X/Y range or
//             zoom multipliers change (from panning, zooming, or resetting).
// Analogy: Like a GPS "current map bounds" report saying "you are currently
//          looking from X=10 to X=50, Y=0 to Y=100, zoomed 4x horizontally."
// Who uses it: Raised by D3DChartHost (ViewportChanged) so synchronized charts,
//              status bars, or external UI controls can stay aligned.
// C# keywords:
//   - sealed class : Reference type that cannot be inherited/subclassed.
//   - : EventArgs : Standard .NET base class for event notification payloads.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Event arguments emitted whenever the chart's visible X/Y data window or zoom factors change.
/// </summary>
/// <remarks>
/// Reports both the exact data-space bounds (<see cref="MinX"/>.. <see cref="MaxX"/>,
/// <see cref="MinY"/>.. <see cref="MaxY"/>) and the current zoom multipliers (<see cref="ZoomX"/>, <see cref="ZoomY"/>).
/// </remarks>
public sealed class ChartViewportChangedEventArgs : EventArgs
{
    /// <summary>Gets the minimum visible X coordinate in absolute data units.</summary>
    /// <remarks>Represents the left edge of the visible plot area.</remarks>
    public double MinX { get; }

    /// <summary>Gets the maximum visible X coordinate in absolute data units.</summary>
    /// <remarks>Represents the right edge of the visible plot area.</remarks>
    public double MaxX { get; }

    /// <summary>Gets the minimum visible Y coordinate in data units.</summary>
    /// <remarks>Represents the bottom edge of the visible plot area.</remarks>
    public double MinY { get; }

    /// <summary>Gets the maximum visible Y coordinate in data units.</summary>
    /// <remarks>Represents the top edge of the visible plot area.</remarks>
    public double MaxY { get; }

    /// <summary>Gets the current horizontal zoom multiplier.</summary>
    /// <remarks><c>1.0f</c> means unzoomed (full X data range visible).</remarks>
    public float ZoomX { get; }

    /// <summary>Gets the current vertical zoom multiplier.</summary>
    /// <remarks><c>1.0f</c> means unzoomed (full Y data range visible).</remarks>
    public float ZoomY { get; }

    /// <summary>
    /// Initializes a new <see cref="ChartViewportChangedEventArgs"/> describing the visible viewport bounds.
    /// </summary>
    /// <param name="minX">Minimum visible X value.</param>
    /// <param name="maxX">Maximum visible X value.</param>
    /// <param name="minY">Minimum visible Y value.</param>
    /// <param name="maxY">Maximum visible Y value.</param>
    /// <param name="zoomX">Horizontal zoom multiplier.</param>
    /// <param name="zoomY">Vertical zoom multiplier.</param>
    /// <remarks>All bounds are captured in absolute data units at the time the viewport updated.</remarks>
    public ChartViewportChangedEventArgs(double minX, double maxX, double minY, double maxY, float zoomX, float zoomY)
    {
        // Copy visible X and Y axis boundaries.
        MinX = minX;
        MaxX = maxX;
        MinY = minY;
        MaxY = maxY;
        // Copy horizontal and vertical zoom factors.
        ZoomX = zoomX;
        ZoomY = zoomY;
    }
}
