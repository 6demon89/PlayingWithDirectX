// ============================================================================
// File: ChartSeriesChangedEventArgs.cs
// What it is: Immutable event message describing a change inside a ChartSeries:
//             what kind of update occurred (Kind), where it started (StartIndex),
//             and how many points were affected (Count).
// Analogy: Like a warehouse update slip saying "Appended 25 new crates starting
//          at shelf slot #10,000" so the forklift doesn't reload the whole warehouse.
// Who uses it: Created by ChartSeries when raising DataChanged and consumed by
//              SeriesGpuBuffer and D3DChartHost.
// C# keywords:
//   - readonly record struct : Immutable value type with positional properties,
//                              constructor, and value equality, incurring zero
//                              heap allocation per event notification.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Event payload describing a data or style update on a <see cref="ChartSeries"/>.
/// </summary>
/// <param name="Kind">Whether points were appended, reset, or only visual style properties changed.</param>
/// <param name="StartIndex">Starting point index affected by an <see cref="ChartSeriesChangeKind.Appended"/> update.</param>
/// <param name="Count">Number of points appended (or total count after a reset/style change).</param>
/// <remarks>
/// Declared as a <c>readonly record struct</c> so high-frequency streaming appends emit notifications
/// with zero garbage-collector heap allocations.
/// </remarks>
public readonly record struct ChartSeriesChangedEventArgs(
    ChartSeriesChangeKind Kind,
    int StartIndex,
    int Count);
