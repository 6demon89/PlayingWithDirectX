// ============================================================================
// File: ChartInteractionMode.cs
// What it is: Selects what left-mouse dragging/clicking does on the chart
//             canvas: Navigate (pan/zoom), Measure (ruler), BoxZoom (marquee
//             zoom rectangle), or Annotate (place callout pins).
// Analogy: Like the tool palette in an image editor (Hand tool, Ruler tool,
//          Magnifying-glass box tool, or Sticky-note pin tool).
// Who uses it: Set by toolbar buttons or ViewModels on D3DChartHost to switch
//              active mouse interaction behavior.
// C# keywords:
//   - public enum : Named set of integer constants (0..3) representing mouse tool modes.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Controls what dragging with the mouse does on the chart canvas.
/// </summary>
/// <remarks>
/// Switch between modes to give users pan/zoom navigation, two-point delta measurement,
/// marquee box-zooming, or click-to-place annotations.
/// </remarks>
public enum ChartInteractionMode
{
    /// <summary>Default mode: drag to pan, wheel to zoom, hover for crosshair.</summary>
    /// <remarks>Standard exploratory interaction mode.</remarks>
    Navigate = 0,

    /// <summary>Drag between two points to create a delta/slope/percentage measurement ruler.</summary>
    /// <remarks>Produces a <see cref="ChartMeasurement"/> showing DeltaX, DeltaY, Slope, and PercentChange.</remarks>
    Measure = 1,

    /// <summary>Drag a rectangle to zoom tightly into the selected region.</summary>
    /// <remarks>Releasing the mouse button pushes the previous viewport onto undo history and zooms to the box.</remarks>
    BoxZoom = 2,

    /// <summary>Click a point to place a text annotation callout.</summary>
    /// <remarks>Creates a <see cref="ChartAnnotation"/> pinned at the clicked data coordinate.</remarks>
    Annotate = 3
}
