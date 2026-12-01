// ============================================================================
// File: RenderResource.cs
// Role: Central color palette and Light/Dark theme manager for all charts.
//       Provides both WPF Media.Color values (for XAML/legends) and GPU-ready
//       Vector4 RGBA values (0.0..1.0 floats) for Direct3D 11 shaders and overlays.
// Connections: Accessed globally via RenderResource.Instance by LineChartControl,
//       PieChartControl, RadarChartControl, and ChartSeries default colors.
// ============================================================================

using System.Numerics;
using System.Windows.Media;

namespace DataGathering.Charts.Themes;

/// <summary>
/// Singleton theme and palette repository storing Dark and Light mode colors for series lines,
/// chart backgrounds, grids, tooltips, crosshairs, box-zoom selections, and minimaps.
/// </summary>
public sealed class RenderResource
{
    /// <summary>
    /// Gets the global shared <see cref="RenderResource"/> singleton instance used across all chart controls.
    /// </summary>
    public static RenderResource Instance { get; } = new();

    /// <summary>Gets the series color palette as GPU-ready <see cref="Vector4"/> (R, G, B, A in 0..1) values.</summary>
    public Vector4[] LineColors { get; private set; } = Array.Empty<Vector4>();
    /// <summary>Gets the series color palette as WPF <see cref="Color"/> values (0..255 bytes per channel).</summary>
    public Color[] LineMediaColors { get; private set; } = Array.Empty<Color>();
    /// <summary>Gets the subtle RGBA color for background grid lines.</summary>
    public Vector4 GridColor { get; private set; }
    /// <summary>Gets the solid RGBA background clear color of the chart canvas.</summary>
    public Vector4 ClearColor { get; private set; }
    /// <summary>Gets the RGBA color of the rectangular border around the plot area.</summary>
    public Vector4 PlotBorderColor { get; private set; }
    /// <summary>Gets the primary RGBA text color for axis tick labels and titles.</summary>
    public Vector4 AxisTextColor { get; private set; }
    /// <summary>Gets the subdued RGBA color for secondary labels and hints.</summary>
    public Vector4 MutedTextColor { get; private set; }
    /// <summary>Gets the semi-transparent RGBA color of the hover crosshair lines.</summary>
    public Vector4 CrosshairColor { get; private set; }
    /// <summary>Gets the RGBA fill color behind the chart legend overlay.</summary>
    public Vector4 LegendBackgroundColor { get; private set; }
    /// <summary>Gets the RGBA fill color of floating hover tooltip boxes.</summary>
    public Vector4 TooltipFillColor { get; private set; }
    /// <summary>Gets the RGBA text color drawn inside hover tooltips.</summary>
    public Vector4 TooltipTextColor { get; private set; }
    /// <summary>Gets the RGBA fill color of the X/Y coordinate pills shown on the axes during hover.</summary>
    public Vector4 AxisPillFillColor { get; private set; }
    /// <summary>Gets the translucent RGBA interior fill for the BoxZoom selection rectangle.</summary>
    public Vector4 SelectionFillColor { get; private set; }
    /// <summary>Gets the RGBA border outline color for the BoxZoom selection rectangle.</summary>
    public Vector4 SelectionBorderColor { get; private set; }
    /// <summary>Gets the translucent RGBA highlight color used by the interactive measurement tool.</summary>
    public Vector4 MeasureFillColor { get; private set; }
    /// <summary>Gets the RGBA accent color for measurement ruler lines and delta text.</summary>
    public Vector4 MeasureAccentColor { get; private set; }
    /// <summary>Gets the RGBA background color of the overview minimap strip.</summary>
    public Vector4 MinimapBackgroundColor { get; private set; }
    /// <summary>Gets the translucent RGBA fill showing the active viewport window inside the minimap.</summary>
    public Vector4 MinimapWindowColor { get; private set; }
    /// <summary>Gets the RGBA border color around the active viewport box in the minimap.</summary>
    public Vector4 MinimapBorderColor { get; private set; }
    /// <summary>Gets the RGBA background color for floating HUD status overlays.</summary>
    public Vector4 HudBackgroundColor { get; private set; }
    /// <summary>Gets whether the Light theme (<c>true</c>) or Dark theme (<c>false</c>) is currently active.</summary>
    public bool IsLightTheme { get; private set; }

    /// <summary>
    /// Raised after <see cref="ApplyTheme"/> or <see cref="SetCustomPalette"/> updates colors (when <c>notify</c> is <c>true</c>),
    /// prompting subscribed charts to rebuild brushes and redraw.
    /// </summary>
    public event Action? ThemeChanged;

    /// <summary>
    /// Initializes a new <see cref="RenderResource"/> defaulted to the Dark theme without firing <see cref="ThemeChanged"/>.
    /// </summary>
    public RenderResource()
    {
        ApplyTheme(isLightTheme: false, notify: false);
    }

    /// <summary>
    /// Switches all palette and UI surface colors between Light mode and Dark mode.
    /// </summary>
    /// <param name="isLightTheme"><c>true</c> to apply the bright Light palette; <c>false</c> for the Dark palette.</param>
    /// <param name="notify">Whether to invoke <see cref="ThemeChanged"/> so live chart controls repaint immediately.</param>
    public void ApplyTheme(bool isLightTheme, bool notify = true)
    {
        IsLightTheme = isLightTheme;

        if (isLightTheme)
        {
            // High-contrast saturated colors designed to remain crisp on a light canvas.
            LineMediaColors =
            [
                Color.FromRgb(0x02, 0x84, 0xC7), // Deep Sky Blue
                Color.FromRgb(0xEA, 0x58, 0x0C), // Deep Orange
                Color.FromRgb(0x05, 0x96, 0x69), // Deep Emerald
                Color.FromRgb(0x7C, 0x3A, 0xED), // Deep Violet
                Color.FromRgb(0xCA, 0x8A, 0x04), // Deep Gold
                Color.FromRgb(0xDB, 0x27, 0x77), // Deep Pink
                Color.FromRgb(0x08, 0x91, 0xB2), // Deep Cyan
                Color.FromRgb(0xDC, 0x26, 0x26), // Deep Red
                Color.FromRgb(0x65, 0xA3, 0x0D), // Deep Lime
                Color.FromRgb(0x25, 0x63, 0xEB), // Royal Blue
            ];

            // Light-mode surfaces, dark ink text, and subtle dark-alpha grid lines.
            ClearColor = new Vector4(0.972f, 0.976f, 0.984f, 1f);
            GridColor = new Vector4(0.08f, 0.10f, 0.14f, 0.11f);
            PlotBorderColor = new Vector4(0.08f, 0.10f, 0.14f, 0.24f);
            AxisTextColor = new Vector4(0.18f, 0.21f, 0.26f, 1f);
            MutedTextColor = new Vector4(0.40f, 0.44f, 0.50f, 1f);
            CrosshairColor = new Vector4(0.20f, 0.26f, 0.36f, 0.45f);
            LegendBackgroundColor = new Vector4(0.99f, 0.99f, 1.00f, 0.92f);
            TooltipFillColor = new Vector4(0.99f, 0.99f, 1.00f, 0.96f);
            TooltipTextColor = new Vector4(0.10f, 0.12f, 0.16f, 1f);
            AxisPillFillColor = new Vector4(0.08f, 0.42f, 0.72f, 0.95f);
            SelectionFillColor = new Vector4(0.02f, 0.52f, 0.78f, 0.15f);
            SelectionBorderColor = new Vector4(0.02f, 0.52f, 0.78f, 0.85f);
            MeasureFillColor = new Vector4(0.88f, 0.46f, 0.04f, 0.14f);
            MeasureAccentColor = new Vector4(0.85f, 0.38f, 0.02f, 0.95f);
            MinimapBackgroundColor = new Vector4(0.92f, 0.93f, 0.95f, 0.92f);
            MinimapWindowColor = new Vector4(0.02f, 0.52f, 0.78f, 0.22f);
            MinimapBorderColor = new Vector4(0.02f, 0.52f, 0.78f, 0.75f);
            HudBackgroundColor = new Vector4(0.99f, 0.99f, 1.00f, 0.88f);
        }
        else
        {
            // Bright luminous colors designed to pop cleanly against a dark slate canvas.
            LineMediaColors =
            [
                Color.FromRgb(0x38, 0xBD, 0xF8), // Sky Blue
                Color.FromRgb(0xFB, 0x92, 0x3C), // Amber Orange
                Color.FromRgb(0x34, 0xD3, 0x99), // Emerald
                Color.FromRgb(0xA7, 0x8B, 0xFA), // Violet
                Color.FromRgb(0xFB, 0xBF, 0x24), // Gold
                Color.FromRgb(0xF4, 0x72, 0xB6), // Pink
                Color.FromRgb(0x22, 0xD3, 0xEE), // Cyan
                Color.FromRgb(0xF8, 0x71, 0x71), // Coral Red
                Color.FromRgb(0xA3, 0xE6, 0x35), // Lime
                Color.FromRgb(0x60, 0xA5, 0xFA), // Cornflower
            ];

            // Dark-mode slate background, light text, and soft translucent white grid lines.
            ClearColor = new Vector4(0.085f, 0.095f, 0.125f, 1f);
            GridColor = new Vector4(1f, 1f, 1f, 0.10f);
            PlotBorderColor = new Vector4(1f, 1f, 1f, 0.22f);
            AxisTextColor = new Vector4(0.84f, 0.87f, 0.92f, 1f);
            MutedTextColor = new Vector4(0.56f, 0.60f, 0.67f, 1f);
            CrosshairColor = new Vector4(0.75f, 0.82f, 0.95f, 0.45f);
            LegendBackgroundColor = new Vector4(0.11f, 0.13f, 0.17f, 0.88f);
            TooltipFillColor = new Vector4(0.08f, 0.10f, 0.14f, 0.95f);
            TooltipTextColor = new Vector4(0.96f, 0.97f, 0.99f, 1f);
            AxisPillFillColor = new Vector4(0.18f, 0.36f, 0.56f, 0.95f);
            SelectionFillColor = new Vector4(0.22f, 0.74f, 0.97f, 0.18f);
            SelectionBorderColor = new Vector4(0.22f, 0.74f, 0.97f, 0.90f);
            MeasureFillColor = new Vector4(0.98f, 0.72f, 0.16f, 0.16f);
            MeasureAccentColor = new Vector4(0.98f, 0.72f, 0.16f, 0.95f);
            MinimapBackgroundColor = new Vector4(0.12f, 0.14f, 0.19f, 0.90f);
            MinimapWindowColor = new Vector4(0.22f, 0.74f, 0.97f, 0.22f);
            MinimapBorderColor = new Vector4(0.22f, 0.74f, 0.97f, 0.80f);
            HudBackgroundColor = new Vector4(0.07f, 0.09f, 0.13f, 0.86f);
        }

        // Normalize 0..255 byte RGB channels into 0.0..1.0 floats for Direct3D GPU shaders.
        LineColors = LineMediaColors
            .Select(color => new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, 1f))
            .ToArray();

        // Notify listening charts to refresh their colors if requested.
        if (notify)
            ThemeChanged?.Invoke();
    }

    /// <summary>
    /// Replaces the series color palette with a custom set of WPF colors while keeping the rest of the theme intact.
    /// </summary>
    /// <param name="seriesColors">Non-empty array of colors to cycle through for series.</param>
    /// <param name="notify">Whether to raise <see cref="ThemeChanged"/> immediately.</param>
    public void SetCustomPalette(Color[] seriesColors, bool notify = true)
    {
        // Guard clause: palette must contain at least one color so modulo indexing never divides by zero.
        if (seriesColors is null || seriesColors.Length == 0)
            throw new ArgumentException("Palette must contain at least one color.", nameof(seriesColors));

        // Clone the input array so external mutations cannot alter internal theme state.
        LineMediaColors = (Color[])seriesColors.Clone();
        // Convert byte RGB colors into normalized float Vector4 RGBA colors for the GPU.
        LineColors = LineMediaColors
            .Select(color => new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, 1f))
            .ToArray();

        if (notify)
            ThemeChanged?.Invoke();
    }

    /// <summary>
    /// Returns the WPF <see cref="Color"/> for series number <paramref name="index"/>, wrapping around the palette.
    /// </summary>
    /// <param name="index">Zero-based series index.</param>
    /// <returns>The corresponding <see cref="Color"/> from <see cref="LineMediaColors"/>.</returns>
    public Color GetSeriesMediaColor(int index) =>
        LineMediaColors[Math.Abs(index) % LineMediaColors.Length];

    /// <summary>
    /// Returns the GPU-ready <see cref="Vector4"/> RGBA color for series number <paramref name="index"/>, wrapping around the palette.
    /// </summary>
    /// <param name="index">Zero-based series index.</param>
    /// <returns>The corresponding normalized RGBA <see cref="Vector4"/> from <see cref="LineColors"/>.</returns>
    public Vector4 GetSeriesVectorColor(int index) =>
        LineColors[Math.Abs(index) % LineColors.Length];
}

