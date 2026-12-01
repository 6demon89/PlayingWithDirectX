// ============================================================================
// File: ChartViewportState.cs
// What it is: A tiny, immutable snapshot of where the chart camera is looking
//             (horizontal zoom, vertical zoom, and optional center position).
// Analogy: Like a camera bookmark or browser "Back/Forward" history entry that
//          remembers exactly how zoomed-in and centered the view was at a moment.
// Who uses it: Stored on undo/redo stacks inside D3DChartHost so users can step
//              backward and forward through zoom/pan changes.
// C# keywords:
//   - readonly record struct : Immutable value type with automatic value equality
//                              and concise positional constructor parameters.
//   - Vector2? : Nullable 2D float vector from System.Numerics.
// ============================================================================

using System.Numerics;

namespace DataGathering.Charts.Models;

/// <summary>
/// Snapshot of the chart's zoom factors and center coordinate used for the undo/redo zoom history stack.
/// </summary>
/// <param name="ZoomX">Horizontal zoom multiplier (1.0 = full data width).</param>
/// <param name="ZoomY">Vertical zoom multiplier (1.0 = full data height).</param>
/// <param name="Center">Optional relative center point of the viewport, or <c>null</c> when uninitialized.</param>
/// <remarks>
/// Declared as a <c>readonly record struct</c> so snapshots are stack-allocated, immutable,
/// and compared by value without heap allocations.
/// </remarks>
public readonly record struct ChartViewportState(
    float ZoomX,
    float ZoomY,
    Vector2? Center);
