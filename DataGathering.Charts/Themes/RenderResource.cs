using System.Numerics;
using System.Windows.Media;

namespace DataGathering.Charts.Themes;

public sealed class RenderResource
{
    public static RenderResource Instance { get; } = new();

    public Vector4[] LineColors { get; private set; } = Array.Empty<Vector4>();
    public Color[] LineMediaColors { get; private set; } = Array.Empty<Color>();
    public Vector4 GridColor { get; private set; }
    public Vector4 ClearColor { get; private set; }
    public Vector4 PlotBorderColor { get; private set; }
    public Vector4 AxisTextColor { get; private set; }
    public Vector4 MutedTextColor { get; private set; }
    public Vector4 CrosshairColor { get; private set; }
    public Vector4 LegendBackgroundColor { get; private set; }
    public Vector4 TooltipFillColor { get; private set; }
    public Vector4 TooltipTextColor { get; private set; }
    public Vector4 AxisPillFillColor { get; private set; }
    public Vector4 SelectionFillColor { get; private set; }
    public Vector4 SelectionBorderColor { get; private set; }
    public Vector4 MeasureFillColor { get; private set; }
    public Vector4 MeasureAccentColor { get; private set; }
    public Vector4 MinimapBackgroundColor { get; private set; }
    public Vector4 MinimapWindowColor { get; private set; }
    public Vector4 MinimapBorderColor { get; private set; }
    public Vector4 HudBackgroundColor { get; private set; }
    public bool IsLightTheme { get; private set; }

    public event Action? ThemeChanged;

    public RenderResource()
    {
        ApplyTheme(isLightTheme: false, notify: false);
    }

    public void ApplyTheme(bool isLightTheme, bool notify = true)
    {
        IsLightTheme = isLightTheme;

        if (isLightTheme)
        {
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

        LineColors = LineMediaColors
            .Select(color => new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, 1f))
            .ToArray();

        if (notify)
            ThemeChanged?.Invoke();
    }

    public void SetCustomPalette(Color[] seriesColors, bool notify = true)
    {
        if (seriesColors is null || seriesColors.Length == 0)
            throw new ArgumentException("Palette must contain at least one color.", nameof(seriesColors));

        LineMediaColors = (Color[])seriesColors.Clone();
        LineColors = LineMediaColors
            .Select(color => new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, 1f))
            .ToArray();

        if (notify)
            ThemeChanged?.Invoke();
    }

    public Color GetSeriesMediaColor(int index) =>
        LineMediaColors[Math.Abs(index) % LineMediaColors.Length];

    public Vector4 GetSeriesVectorColor(int index) =>
        LineColors[Math.Abs(index) % LineColors.Length];
}

