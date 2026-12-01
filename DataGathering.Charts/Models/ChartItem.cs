// ============================================================================
// File: ChartItem.cs
// What it is: Represents a single incoming data sample tagged with its X/Y
//             coordinates, the series name/ID it belongs to, and an optional
//             X-axis label suffix.
// Analogy: Like a single row on a clipboard log sheet: "Time: 10.5s, Value: 42.1,
//          Sensor: Sensor_A, Unit: s".
// Who uses it: Used by SharedChartDataMemory (IPC), D3DChartHost data ingestion,
//              and host applications streaming samples into the chart.
// C# keywords:
//   - readonly struct : Immutable value type stored inline (e.g., in arrays)
//                       with zero per-item garbage-collection overhead.
//   - init : Property accessor that can only be assigned during construction or
//            object initialization, making the sample immutable afterward.
// ============================================================================

namespace DataGathering.Charts.Models;

/// <summary>
/// Represents a single incoming data sample tagged with a series identifier (<see cref="SenderID"/>)
/// and an optional X-label suffix.
/// </summary>
/// <remarks>
/// A <c>readonly struct</c> is an immutable value type stored inline (e.g., inside arrays)
/// with zero per-item garbage-collector overhead.
/// </remarks>
public readonly struct ChartItem
{
    /// <summary>Gets the horizontal coordinate (typically Unix seconds or a sequential sample index) in 64-bit double precision.</summary>
    /// <remarks>Uses <see cref="double"/> so large timestamps (such as Unix epoch seconds) retain precision.</remarks>
    public readonly double XValue { get; init; }

    /// <summary>Gets the vertical measurement value in 32-bit float precision.</summary>
    /// <remarks>Matches the 32-bit <c>float</c> format uploaded directly to GPU vertex buffers.</remarks>
    public readonly float YValue { get; init; }

    /// <summary>Gets the identifier grouping points into a named series (for example, "Sensor_A").</summary>
    /// <remarks>Samples sharing the same <see cref="SenderID"/> are routed to the same <see cref="ChartSeries"/>.</remarks>
    public readonly string SenderID { get; init; }

    /// <summary>Gets an optional text postfix appended after the X value in tooltips or labels.</summary>
    /// <remarks>Defaults to an empty string when no suffix is needed.</remarks>
    public readonly string LabelXPostfix { get; init; }

    /// <summary>
    /// Initializes a new <see cref="ChartItem"/> data sample.
    /// </summary>
    /// <param name="xValue">Horizontal X value.</param>
    /// <param name="yValue">Vertical Y value.</param>
    /// <param name="id">Series identifier string.</param>
    /// <param name="label">Optional suffix appended to formatted X labels.</param>
    /// <remarks>Assigns all four immutable fields in a single constructor call.</remarks>
    public ChartItem(double xValue, float yValue, string id, string label = "")
    {
        // Store the sample coordinates, series key, and optional X-label suffix.
        XValue = xValue;
        YValue = yValue;
        SenderID = id;
        LabelXPostfix = label;
    }
}
