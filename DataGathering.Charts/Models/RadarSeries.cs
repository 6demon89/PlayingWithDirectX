// ============================================================================
// File: RadarSeries.cs
// What it is: Represents one data polygon on a radar (spider-web) chart, storing
//             a display name, one numeric value per spoke/axis, an optional
//             color, and a visibility toggle.
// Analogy: Like one player's character stat sheet in a video game ("Speed: 80,
//          Power: 65, Defense: 90") drawn as a colored web connecting the spokes.
// Who uses it: Passed to RadarChartControl to render multi-axis spider charts.
// C# keywords:
//   - sealed class : Reference type that cannot be inherited/subclassed.
//   - double[] : Contiguous array of 64-bit floating-point values, one per radar spoke.
//   - Vector4? : Nullable 4-float RGBA color vector from System.Numerics.
// ============================================================================

using System.Numerics;

namespace DataGathering.Charts.Models;

/// <summary>
/// Represents one polygon data series plotted on a radar (spider) chart, with one value per radial spoke/axis.
/// </summary>
/// <remarks>
/// Each element in <see cref="Values"/> corresponds by index to an axis spoke configured on the radar chart.
/// </remarks>
public sealed class RadarSeries
{
    /// <summary>Gets or sets the display name shown in the radar chart legend.</summary>
    /// <remarks>Defaults to an empty string.</remarks>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the array of values corresponding to each spoke/category around the radar.</summary>
    /// <remarks>Defaults to <see cref="Array.Empty{T}"/> to avoid null-reference issues before data is assigned.</remarks>
    public double[] Values { get; set; } = Array.Empty<double>();

    /// <summary>Gets or sets an optional custom RGBA color; <c>null</c> picks a color from the theme palette.</summary>
    /// <remarks>Order of components in <see cref="Vector4"/> is (Red, Green, Blue, Alpha) from <c>0.0</c> to <c>1.0</c>.</remarks>
    public Vector4? Color { get; set; }

    /// <summary>Gets or sets whether this radar series is currently drawn.</summary>
    /// <remarks>Defaults to <c>true</c>; can be toggled off to hide the series without removing it.</remarks>
    public bool IsVisible { get; set; } = true;

    /// <summary>Initializes an empty <see cref="RadarSeries"/>.</summary>
    /// <remarks>Parameterless constructor for XAML or object-initializer usage.</remarks>
    public RadarSeries() { }

    /// <summary>
    /// Initializes a <see cref="RadarSeries"/> with a name, spoke values array, and optional custom color.
    /// </summary>
    /// <param name="name">Display name for the series.</param>
    /// <param name="values">Values for each radar axis spoke.</param>
    /// <param name="color">Optional RGBA color vector.</param>
    /// <remarks><see cref="IsVisible"/> starts as <c>true</c>.</remarks>
    public RadarSeries(string name, double[] values, Vector4? color = null)
    {
        // Store the series legend name, spoke values array, and optional color override.
        Name = name;
        Values = values;
        Color = color;
    }
}
