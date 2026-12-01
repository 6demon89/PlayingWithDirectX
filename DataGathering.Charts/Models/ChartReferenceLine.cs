// ============================================================================
// File: ChartReferenceLine.cs
// What it is: Describes a constant horizontal or vertical guideline drawn across
//             the chart plot area (such as a safety threshold or target marker).
// Analogy: Like drawing a straight line with a ruler and red highlighter across
//          a sheet of graph paper at "80 degrees" to spot when readings cross it.
// Who uses it: Added by host applications to chart reference-line collections and
//              drawn by the chart overlay renderer (D3DChartHost).
// C# keywords:
//   - sealed class : Reference type that cannot be inherited/subclassed.
//   - Vector4 : 4-float RGBA color vector from System.Numerics (channels 0.0 to 1.0).
//   - ?? (null-coalescing) : Falls back to a default color when null is passed.
// ============================================================================

using System.Numerics;

namespace DataGathering.Charts.Models;

/// <summary>
/// Represents a constant horizontal or vertical reference/threshold line drawn across the chart plot
/// (for example, a warning limit at Y = 80°C).
/// </summary>
/// <remarks>
/// Provides both a parameterless constructor (for XAML or serializers) and a convenience
/// parameterized constructor with sensible defaults.
/// </remarks>
public sealed class ChartReferenceLine
{
    /// <summary>Gets or sets the data coordinate where the line is drawn (Y value if Horizontal, X value if Vertical).</summary>
    /// <remarks>Interpreted in the chart's data units rather than screen pixels.</remarks>
    public double Value { get; set; }

    /// <summary>Gets or sets whether the reference line runs horizontally or vertically.</summary>
    /// <remarks>Defaults to <see cref="ReferenceLineOrientation.Horizontal"/>.</remarks>
    public ReferenceLineOrientation Orientation { get; set; } = ReferenceLineOrientation.Horizontal;

    /// <summary>Gets or sets the optional text label rendered next to the reference line.</summary>
    /// <remarks>Defaults to an empty string when no label is needed.</remarks>
    public string Label { get; set; } = string.Empty;

    /// <summary>Gets or sets the RGBA color (components from 0.0 to 1.0) of the line; defaults to semi-transparent red.</summary>
    /// <remarks>Order of components in <see cref="Vector4"/> is (Red, Green, Blue, Alpha).</remarks>
    public Vector4 Color { get; set; } = new(0.95f, 0.35f, 0.35f, 0.9f);

    /// <summary>Gets or sets the stroke thickness in device-independent pixels (DIPs).</summary>
    /// <remarks>Defaults to <c>1.5f</c> DIPs.</remarks>
    public float Thickness { get; set; } = 1.5f;

    /// <summary>Gets or sets whether the line is drawn dashed (<c>true</c>) or solid (<c>false</c>).</summary>
    /// <remarks>Defaults to <c>true</c> (dashed) so reference lines visually stand apart from solid data curves.</remarks>
    public bool Dashed { get; set; } = true;

    /// <summary>Initializes an empty <see cref="ChartReferenceLine"/> with default styling (required for XAML/serialization).</summary>
    /// <remarks>All properties start with their default field initializers.</remarks>
    public ChartReferenceLine() { }

    /// <summary>
    /// Initializes a <see cref="ChartReferenceLine"/> at a specific coordinate with optional label, orientation, color, and stroke style.
    /// </summary>
    /// <param name="value">Data coordinate of the line.</param>
    /// <param name="label">Text label drawn beside the line.</param>
    /// <param name="orientation">Horizontal or Vertical orientation.</param>
    /// <param name="color">Optional RGBA color vector; <c>null</c> uses the default red threshold color.</param>
    /// <param name="thickness">Line thickness in pixels.</param>
    /// <param name="dashed"><c>true</c> for a dashed line, <c>false</c> for solid.</param>
    /// <remarks>Use this constructor for concise one-line creation in C# code.</remarks>
    public ChartReferenceLine(
        double value,
        string label = "",
        ReferenceLineOrientation orientation = ReferenceLineOrientation.Horizontal,
        Vector4? color = null,
        float thickness = 1.5f,
        bool dashed = true)
    {
        // Store the threshold coordinate, text label, and orientation.
        Value = value;
        Label = label;
        Orientation = orientation;
        // Apply the caller's color, or fall back to the default semi-transparent red.
        Color = color ?? new Vector4(0.95f, 0.35f, 0.35f, 0.9f);
        // Apply stroke thickness and dash preference.
        Thickness = thickness;
        Dashed = dashed;
    }
}
