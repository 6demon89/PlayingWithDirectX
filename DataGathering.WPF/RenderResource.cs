using System.Numerics;
using System.Windows;

namespace DataGathering.WPF;

public class RenderResource
{
    public static RenderResource Instance { get; } = new RenderResource();

    public readonly Vector4[] LineColors;
    public readonly Vector4 GridColor;
    public readonly Vector4 ClearColor;

    public RenderResource()
    {
        LineColors = new Vector4[10];

        LineColors[0] = new Vector4(System.Windows.SystemColors.AccentColor.R,
                        System.Windows.SystemColors.AccentColor.G,
                        System.Windows.SystemColors.AccentColor.B, 1f);
        LineColors[1] = new Vector4(System.Windows.Media.Colors.Orange.R,
                        System.Windows.Media.Colors.Orange.G,
                        System.Windows.Media.Colors.Orange.B, 1f);
        LineColors[2] = new Vector4(
            System.Windows.Media.Colors.Green.R,
            System.Windows.Media.Colors.Green.G,
            System.Windows.Media.Colors.Green.B, 1f);
        LineColors[3] = new Vector4(
            System.Windows.Media.Colors.Violet.R,
            System.Windows.Media.Colors.Violet.G,
            System.Windows.Media.Colors.Violet.B, 1f);
        LineColors[4] = new Vector4(
            System.Windows.Media.Colors.Gold.R,
            System.Windows.Media.Colors.Gold.G,
            System.Windows.Media.Colors.Gold.B, 1f);
        LineColors[5] = new Vector4(
            System.Windows.Media.Colors.CadetBlue.R,
            System.Windows.Media.Colors.CadetBlue.G,
            System.Windows.Media.Colors.CadetBlue.B, 1f);
        LineColors[6] = new Vector4(
            System.Windows.Media.Colors.Coral.R,
            System.Windows.Media.Colors.Coral.G,
            System.Windows.Media.Colors.Coral.B, 1f);
        LineColors[7] = new Vector4(
            System.Windows.Media.Colors.Crimson.R,
            System.Windows.Media.Colors.Crimson.G,
            System.Windows.Media.Colors.Crimson.B, 1f);
        LineColors[8] = new Vector4(
            System.Windows.Media.Colors.DarkBlue.R,
            System.Windows.Media.Colors.DarkBlue.G,
            System.Windows.Media.Colors.DarkBlue.B, 1f);
        LineColors[9] = new Vector4(
            System.Windows.Media.Colors.DarkSlateGray.R,
            System.Windows.Media.Colors.DarkSlateGray.G,
            System.Windows.Media.Colors.DarkSlateGray.B, 1f);

        var t = App.Current.ThemeMode == ThemeMode.Dark ?
        System.Windows.Media.Colors.Black :
        System.Windows.Media.Colors.White;
        GridColor = new Vector4(t.R, t.G, t.B, 1f);
    }
}
