using System.Numerics;
using System.Windows;

namespace DataGathering.WPF.Services;

public class ScreenPixelMath
{
    public Point DataToPixel(double x, float y, Vector2 min, Vector2 max, Rect chartRect)
    {
        var px = (x - min.X) / (max.X - min.X) * chartRect.Width + chartRect.Left;
        var py = chartRect.Bottom - (y - min.Y) / (max.Y - min.Y) * chartRect.Height;
        return new Point(px, py);
    }
}
