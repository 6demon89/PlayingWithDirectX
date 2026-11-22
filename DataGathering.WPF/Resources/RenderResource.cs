using System.Numerics;
using System.Windows;

namespace DataGathering.WPF.Resources;

public class RenderResource
{
    public static RenderResource Instance { get; } = new RenderResource();

    public readonly Vector4[] LineColors;
    public readonly Vector4 GridColor;
    public readonly Vector4 ClearColor;

    public RenderResource()
    {
        System.Windows.Media.Color[] palette =
        [
            SystemColors.AccentColor,
            System.Windows.Media.Colors.Orange,
            System.Windows.Media.Colors.Green,
            System.Windows.Media.Colors.Violet,
            System.Windows.Media.Colors.Gold,
            System.Windows.Media.Colors.CadetBlue,
            System.Windows.Media.Colors.Coral,
            System.Windows.Media.Colors.Crimson,
            System.Windows.Media.Colors.DarkBlue,
            System.Windows.Media.Colors.DarkSlateGray
        ];
        LineColors = palette
            .Select(color => new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f))
            .ToArray();

        var t = Application.Current?.ThemeMode == ThemeMode.Dark ?
        System.Windows.Media.Colors.Black :
        System.Windows.Media.Colors.White;
        GridColor = new Vector4(t.R / 255f, t.G / 255f, t.B / 255f, 1f);
    }
}
