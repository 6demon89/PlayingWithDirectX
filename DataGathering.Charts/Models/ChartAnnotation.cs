// ============================================================================
// File: ChartAnnotation.cs
// What it is: Represents a sticky-note / callout pin anchored to a specific
//             (X, Y) data point on a chart, with a title, optional subtitle,
//             and accent color.
// Analogy: Like placing a pushpin with a small sticky note onto an exact spot on
//          a wall map ("Peak Pressure", "Valve opened at 14:02").
// Who uses it: Created programmatically by host code or interactively when the
//              user clicks in Annotate mode, and drawn by D3DChartHost.
// C# keywords:
//   - sealed class : Reference type that cannot be inherited/subclassed.
//   - Vector4 : 4-float RGBA color vector from System.Numerics (channels 0.0 to 1.0).
//   - string? : Nullable string reference (may be null when not linked to a series).
// ============================================================================

using System.Numerics;

namespace DataGathering.Charts.Models;

/// <summary>
/// Represents a callout pin/note attached to a specific (X, Y) data location on the chart.
/// </summary>
/// <remarks>
/// Annotations track data coordinates rather than screen pixels, so they move naturally
/// as the user pans or zooms the chart.
/// </remarks>
public sealed class ChartAnnotation
{
    /// <summary>Gets or sets the X data coordinate of the annotated point.</summary>
    /// <remarks>Stored in 64-bit <see cref="double"/> precision to support large timestamps or sample indices.</remarks>
    public double X { get; set; }

    /// <summary>Gets or sets the Y data coordinate of the annotated point.</summary>
    /// <remarks>Stored in 32-bit <see cref="float"/> precision matching series Y values.</remarks>
    public float Y { get; set; }

    /// <summary>Gets or sets the main heading text shown inside the annotation badge.</summary>
    /// <remarks>Defaults to an empty string.</remarks>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets optional secondary text shown beneath <see cref="Title"/>.</summary>
    /// <remarks>Defaults to an empty string when no secondary detail is provided.</remarks>
    public string Subtitle { get; set; } = string.Empty;

    /// <summary>Gets or sets the optional key of the series this annotation is associated with (<c>null</c> if unlinked).</summary>
    /// <remarks>Can be used to hide or color-match annotations with a specific <see cref="ChartSeries"/>.</remarks>
    public string? SeriesKey { get; set; }

    /// <summary>Gets or sets the RGBA accent color of the annotation marker and badge (defaults to amber gold).</summary>
    /// <remarks>Order of components in <see cref="Vector4"/> is (Red, Green, Blue, Alpha).</remarks>
    public Vector4 Color { get; set; } = new(0.98f, 0.72f, 0.16f, 1f);

    /// <summary>Initializes an empty <see cref="ChartAnnotation"/> with default styling.</summary>
    /// <remarks>Required for XAML markup or deserializers that construct an object and set properties afterward.</remarks>
    public ChartAnnotation() { }

    /// <summary>
    /// Initializes a <see cref="ChartAnnotation"/> pinned to (<paramref name="x"/>, <paramref name="y"/>).
    /// </summary>
    /// <param name="x">X data coordinate.</param>
    /// <param name="y">Y data coordinate.</param>
    /// <param name="title">Primary badge title.</param>
    /// <param name="subtitle">Optional secondary detail line.</param>
    /// <param name="seriesKey">Optional key identifying the parent series.</param>
    /// <param name="color">Optional RGBA accent color; <c>null</c> uses default gold.</param>
    /// <remarks>Convenient constructor for creating fully populated annotations in code.</remarks>
    public ChartAnnotation(double x, float y, string title, string subtitle = "", string? seriesKey = null, Vector4? color = null)
    {
        // Store the data-space anchor coordinates.
        X = x;
        Y = y;
        // Store the primary and optional secondary badge text.
        Title = title;
        Subtitle = subtitle;
        // Store the optional parent series key and apply amber gold if no custom color was provided.
        SeriesKey = seriesKey;
        Color = color ?? new Vector4(0.98f, 0.72f, 0.16f, 1f);
    }
}
