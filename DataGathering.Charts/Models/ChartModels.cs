namespace DataGathering.Charts.Models;

public readonly struct ChartItem
{
    public readonly double XValue { get; init; }
    public readonly float YValue { get; init; }
    public readonly string SenderID { get; init; }
    public readonly string LabelXPostfix { get; init; }

    public ChartItem(double xValue, float yValue, string id, string label = "")
    {
        XValue = xValue;
        YValue = yValue;
        SenderID = id;
        LabelXPostfix = label;
    }
}

public readonly struct ChartPoint
{
    public double X { get; }
    public float Y { get; }
    public float YLow { get; }

    public ChartPoint(double x, float y, float yLow = float.NaN)
    {
        X = x;
        Y = y;
        YLow = yLow;
    }
}

public readonly struct Vertex2
{
    public readonly float X;
    public readonly float Y;

    public Vertex2(float x, float y)
    {
        X = x;
        Y = y;
    }
}

public enum ChartSeriesType
{
    Line = 0,
    Area = 1,
    StepLine = 2,
    StepArea = 3,
    Scatter = 4,
    Bar = 5,
    Stem = 6,
    Spline = 7,
    RangeBand = 8
}

public enum MarkerShape
{
    Circle = 0,
    Square = 1,
    Diamond = 2,
    Triangle = 3,
    Cross = 4,
    Ring = 5
}

public enum LineStyle
{
    Solid = 0,
    Dashed = 1,
    Dotted = 2,
    DashDot = 3
}

public enum CrosshairSnapMode
{
    VerticalSliceAllSeries = 0,
    NearestPoint = 1,
    Free = 2
}

public enum ChartInteractionMode
{
    Navigate = 0,
    Measure = 1,
    BoxZoom = 2,
    Annotate = 3
}

public enum ReferenceLineOrientation
{
    Horizontal = 0,
    Vertical = 1
}

public enum BrushesEnum : byte
{
    Text = 0,
    Background = 1,
    TooltipBackground = 2,
    MarkerFill = 3,
    TooltipFill = 4,
    Crosshair = 5,
    AxisPillFill = 6,
    SelectionFill = 7,
    SelectionBorder = 8,
    PlotBorder = 9,
    MarkerHalo = 10,
    TooltipText = 11,
    MeasureFill = 12,
    MeasureAccent = 13,
    MinimapBg = 14,
    MinimapWindow = 15,
    MinimapBorder = 16,
    HudBg = 17,
    AnnotationBg = 18,
    AnnotationAccent = 19,
    MutedText = 20
}

