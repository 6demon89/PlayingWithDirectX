// ============================================================================
// File: ChartSeriesChangeKind.cs
// What it is: Three-option tag describing what kind of change just happened
//             inside a ChartSeries (new points Appended, entire dataset Reset,
//             or only visual StyleChanged).
// Analogy: Like a sticky label on a delivery box saying either "Add these few
//          items to the end", "Throw away the old box and replace everything",
//          or "Only the paint color changed — keep the items inside."
// Who uses it: Packed into ChartSeriesChangedEventArgs by ChartSeries and read
//              by SeriesGpuBuffer so the GPU only uploads the minimum bytes needed.
// C# keywords:
//   - public enum : Named set of integer constants (0 = Appended, 1 = Reset,
//                   2 = StyleChanged) representing mutually exclusive change kinds.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Describes what changed inside a <see cref="ChartSeries"/> when <see cref="ChartSeries.DataChanged"/> fires.
/// </summary>
/// <remarks>
/// Allows the GPU buffer uploader (<c>SeriesGpuBuffer</c>) to avoid full re-uploads
/// when points are merely appended or when only visual styling changed.
/// </remarks>
public enum ChartSeriesChangeKind
{
    /// <summary>One or more points were appended to the end; existing points are untouched.</summary>
    /// <remarks>The GPU uploader only copies the newly added slice starting at <c>StartIndex</c>.</remarks>
    Appended,

    /// <summary>Data was replaced or cleared, requiring a full re-upload to the GPU buffer.</summary>
    /// <remarks>Triggered by <see cref="ChartSeries.ReplaceAll"/> or <see cref="ChartSeries.Clear"/>.</remarks>
    Reset,

    /// <summary>Only visual styling properties (color, thickness, visibility, etc.) changed; point data stayed the same.</summary>
    /// <remarks>Triggers a redraw without re-uploading X/Y vertex buffers to the GPU.</remarks>
    StyleChanged
}
