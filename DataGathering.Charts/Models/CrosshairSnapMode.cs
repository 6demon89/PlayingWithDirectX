// ============================================================================
// File: CrosshairSnapMode.cs
// What it is: Controls how the hover crosshair and tooltip track the mouse
//             cursor over the chart (snap to an X slice across all series,
//             snap to the single closest point, or move freely).
// Analogy: Like choosing between "magnetically snap to the nearest column of
//          data", "magnetically snap to the single closest dot", or "freehand".
// Who uses it: Configured on D3DChartHost to customize hover-inspection UX.
// C# keywords:
//   - public enum : Named set of integer constants (0..2) defining snap behavior.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Controls how the hover crosshair snaps to data points under the mouse cursor.
/// </summary>
/// <remarks>
/// Determines both where the crosshair hairlines are drawn and which points appear in the hover tooltip.
/// </remarks>
public enum CrosshairSnapMode
{
    /// <summary>Snaps vertically to the X coordinate under the cursor and shows values for all visible series.</summary>
    /// <remarks>Best for comparing multiple synchronized signals at the exact same timestamp or X position.</remarks>
    VerticalSliceAllSeries = 0,

    /// <summary>Snaps to the single closest point across all visible series.</summary>
    /// <remarks>Best for scatter plots or dense overlapping curves where one specific point is inspected.</remarks>
    NearestPoint = 1,

    /// <summary>Follows the raw mouse position freely without snapping to data points.</summary>
    /// <remarks>Shows exact cursor coordinates in data space regardless of nearby points.</remarks>
    Free = 2
}
