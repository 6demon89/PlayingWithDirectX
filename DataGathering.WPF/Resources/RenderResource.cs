using System.Numerics;
using System.Windows.Media;

namespace DataGathering.WPF.Resources;

public sealed class RenderResource
{
    public static RenderResource Instance { get; } = new();

    public readonly Vector4[] LineColors;
    public readonly Color[] LineMediaColors;
    public readonly Vector4 GridColor;
    public readonly Vector4 ClearColor;

    public RenderResource()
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

        LineColors = LineMediaColors
            .Select(color => new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, 1f))
            .ToArray();

        ClearColor = new Vector4(0.085f, 0.095f, 0.125f, 1f);
        GridColor = new Vector4(1f, 1f, 1f, 0.10f);
    }

    public Color GetSeriesMediaColor(int index) =>
        LineMediaColors[Math.Abs(index) % LineMediaColors.Length];
}
