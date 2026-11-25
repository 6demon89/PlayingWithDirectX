using System.Numerics;

namespace DataGathering.Charts.Models;

public sealed class ChartCommandRouter
{
    public event Action? ZoomInRequested;
    public event Action? ZoomOutRequested;
    public event Action? ResetViewRequested;
    public event Action? PanLeftRequested;
    public event Action? PanRightRequested;
    public event Action? PanUpRequested;
    public event Action? PanDownRequested;
    public event Action? FitYToVisibleRequested;
    public event Action? UndoZoomRequested;
    public event Action? RedoZoomRequested;
    public event Action? ClearMeasurementsRequested;
    public event Action? ClearAnnotationsRequested;
    public event Action<string>? ExportPngRequested;

    public void RequestZoomIn() => ZoomInRequested?.Invoke();
    public void RequestZoomOut() => ZoomOutRequested?.Invoke();
    public void RequestResetView() => ResetViewRequested?.Invoke();
    public void RequestPanLeft() => PanLeftRequested?.Invoke();
    public void RequestPanRight() => PanRightRequested?.Invoke();
    public void RequestPanUp() => PanUpRequested?.Invoke();
    public void RequestPanDown() => PanDownRequested?.Invoke();
    public void RequestFitYToVisible() => FitYToVisibleRequested?.Invoke();
    public void RequestUndoZoom() => UndoZoomRequested?.Invoke();
    public void RequestRedoZoom() => RedoZoomRequested?.Invoke();
    public void RequestClearMeasurements() => ClearMeasurementsRequested?.Invoke();
    public void RequestClearAnnotations() => ClearAnnotationsRequested?.Invoke();
    public void RequestExportPng(string filePath) => ExportPngRequested?.Invoke(filePath);
}

public sealed class ChartReferenceLine
{
    public double Value { get; set; }
    public ReferenceLineOrientation Orientation { get; set; } = ReferenceLineOrientation.Horizontal;
    public string Label { get; set; } = string.Empty;
    public Vector4 Color { get; set; } = new(0.95f, 0.35f, 0.35f, 0.9f);
    public float Thickness { get; set; } = 1.5f;
    public bool Dashed { get; set; } = true;

    public ChartReferenceLine() { }

    public ChartReferenceLine(
        double value,
        string label = "",
        ReferenceLineOrientation orientation = ReferenceLineOrientation.Horizontal,
        Vector4? color = null,
        float thickness = 1.5f,
        bool dashed = true)
    {
        Value = value;
        Label = label;
        Orientation = orientation;
        Color = color ?? new Vector4(0.95f, 0.35f, 0.35f, 0.9f);
        Thickness = thickness;
        Dashed = dashed;
    }
}

public sealed class ChartAnnotation
{
    public double X { get; set; }
    public float Y { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string? SeriesKey { get; set; }
    public Vector4 Color { get; set; } = new(0.98f, 0.72f, 0.16f, 1f);

    public ChartAnnotation() { }

    public ChartAnnotation(double x, float y, string title, string subtitle = "", string? seriesKey = null, Vector4? color = null)
    {
        X = x;
        Y = y;
        Title = title;
        Subtitle = subtitle;
        SeriesKey = seriesKey;
        Color = color ?? new Vector4(0.98f, 0.72f, 0.16f, 1f);
    }
}

public readonly record struct ChartViewportState(
    float ZoomX,
    float ZoomY,
    Vector2? Center);

public readonly record struct ChartPointHit(
    string SeriesKey,
    int PointIndex,
    double X,
    float Y,
    Vector4 SeriesColor,
    double DistancePixels);

public sealed class ChartPointEventArgs : EventArgs
{
    public ChartPointHit Hit { get; }
    public bool IsDoubleClick { get; }
    public bool CtrlPressed { get; }

    public ChartPointEventArgs(ChartPointHit hit, bool isDoubleClick = false, bool ctrlPressed = false)
    {
        Hit = hit;
        IsDoubleClick = isDoubleClick;
        CtrlPressed = ctrlPressed;
    }
}

public sealed class ChartViewportChangedEventArgs : EventArgs
{
    public double MinX { get; }
    public double MaxX { get; }
    public double MinY { get; }
    public double MaxY { get; }
    public float ZoomX { get; }
    public float ZoomY { get; }

    public ChartViewportChangedEventArgs(double minX, double maxX, double minY, double maxY, float zoomX, float zoomY)
    {
        MinX = minX;
        MaxX = maxX;
        MinY = minY;
        MaxY = maxY;
        ZoomX = zoomX;
        ZoomY = zoomY;
    }
}

public readonly record struct ChartMeasurement(
    double StartX,
    float StartY,
    double EndX,
    float EndY)
{
    public double DeltaX => EndX - StartX;
    public double DeltaY => EndY - StartY;
    public double Slope => Math.Abs(DeltaX) > 1e-12 ? DeltaY / DeltaX : 0d;
    public double PercentChange => Math.Abs(StartY) > 1e-6f ? (DeltaY / Math.Abs(StartY)) * 100d : 0d;
}

public sealed class PieSlice
{
    public string Label { get; set; } = string.Empty;
    public double Value { get; set; }
    public Vector4? Color { get; set; }

    public PieSlice() { }

    public PieSlice(string label, double value, Vector4? color = null)
    {
        Label = label;
        Value = value;
        Color = color;
    }
}

public sealed class RadarSeries
{
    public string Name { get; set; } = string.Empty;
    public double[] Values { get; set; } = Array.Empty<double>();
    public Vector4? Color { get; set; }
    public bool IsVisible { get; set; } = true;

    public RadarSeries() { }

    public RadarSeries(string name, double[] values, Vector4? color = null)
    {
        Name = name;
        Values = values;
        Color = color;
    }
}

