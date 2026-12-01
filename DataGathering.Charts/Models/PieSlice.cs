// ============================================================================
// File: PieSlice.cs
// What it is: Represents one wedge/slice of a pie or donut chart, holding its
//             category name, numeric value, and optional custom color.
// Analogy: Like one slice of a pizza with a sticky tag ("Rent: $1,200") and an
//          optional custom color; the pie chart adds up all slices to compute
//          each slice's percentage angle.
// Who uses it: Passed to PieChartControl to populate pie and donut charts.
// C# keywords:
//   - sealed class : Reference type that cannot be inherited/subclassed.
//   - Vector4? : Nullable 4-float RGBA color vector (null lets the chart pick a theme color).
// ============================================================================

using System.Numerics;

namespace DataGathering.Charts.Models;

/// <summary>
/// Represents a single slice in a pie or donut chart.
/// </summary>
/// <remarks>
/// When <see cref="Color"/> is <c>null</c>, the pie chart renderer automatically assigns
/// a distinct color from the active theme palette.
/// </remarks>
public sealed class PieSlice
{
    /// <summary>Gets or sets the category name displayed in the legend and slice label.</summary>
    /// <remarks>Defaults to an empty string.</remarks>
    public string Label { get; set; } = string.Empty;

    /// <summary>Gets or sets the numeric magnitude of this slice (converted to a percentage of the total).</summary>
    /// <remarks>Non-positive values contribute zero angle.</remarks>
    public double Value { get; set; }

    /// <summary>Gets or sets an optional custom RGBA color; when <c>null</c>, a palette color is chosen automatically.</summary>
    /// <remarks>Components in <see cref="Vector4"/> are ordered (Red, Green, Blue, Alpha) from <c>0.0</c> to <c>1.0</c>.</remarks>
    public Vector4? Color { get; set; }

    /// <summary>Initializes an empty <see cref="PieSlice"/>.</summary>
    /// <remarks>Parameterless constructor for XAML or object-initializer usage.</remarks>
    public PieSlice() { }

    /// <summary>
    /// Initializes a <see cref="PieSlice"/> with a label, numeric value, and optional custom color.
    /// </summary>
    /// <param name="label">Category name for the slice.</param>
    /// <param name="value">Numeric value determining slice angle.</param>
    /// <param name="color">Optional RGBA color vector.</param>
    /// <remarks>Leave <paramref name="color"/> as <c>null</c> to use automatic palette coloring.</remarks>
    public PieSlice(string label, double value, Vector4? color = null)
    {
        // Store the slice label, numeric value, and optional color override.
        Label = label;
        Value = value;
        Color = color;
    }
}
