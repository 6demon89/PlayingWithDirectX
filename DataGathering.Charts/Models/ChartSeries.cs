using System.Numerics;

namespace DataGathering.Charts.Models;

public enum ChartSeriesChangeKind
{
    Appended,
    Reset,
    StyleChanged
}

public readonly record struct ChartSeriesChangedEventArgs(
    ChartSeriesChangeKind Kind,
    int StartIndex,
    int Count);

/// <summary>
/// High-performance Structure-of-Arrays (SoA) series container designed for 500,000+ raw points
/// without boxing, per-point string allocations, or aggregation.
/// </summary>
public sealed class ChartSeries
{
    private double[] _x;
    private float[] _y;
    private float[]? _yLow;
    private int _count;

    private ChartSeriesType? _chartType;
    private Vector4? _color;
    private float? _lineThickness;
    private LineStyle _lineStyle = LineStyle.Solid;
    private MarkerShape _markerShape = MarkerShape.Circle;
    private float? _markerSize;
    private float? _fillOpacity;
    private bool _isVisible = true;
    private bool _showMarkers;

    public string Key { get; }
    public string DisplayName { get; set; }

    public int Count => _count;
    public ReadOnlySpan<double> XSpan => _x.AsSpan(0, _count);
    public ReadOnlySpan<float> YSpan => _y.AsSpan(0, _count);
    public ReadOnlySpan<float> YLowSpan => _yLow is not null ? _yLow.AsSpan(0, _count) : ReadOnlySpan<float>.Empty;
    public bool HasLowValues => _yLow is not null;

    public ChartSeriesType? ChartType
    {
        get => _chartType;
        set { if (_chartType != value) { _chartType = value; NotifyStyleChanged(); } }
    }

    public Vector4? Color
    {
        get => _color;
        set { if (_color != value) { _color = value; NotifyStyleChanged(); } }
    }

    public float? LineThickness
    {
        get => _lineThickness;
        set { if (_lineThickness != value) { _lineThickness = value; NotifyStyleChanged(); } }
    }

    public LineStyle LineStyle
    {
        get => _lineStyle;
        set { if (_lineStyle != value) { _lineStyle = value; NotifyStyleChanged(); } }
    }

    public MarkerShape MarkerShape
    {
        get => _markerShape;
        set { if (_markerShape != value) { _markerShape = value; NotifyStyleChanged(); } }
    }

    public float? MarkerSize
    {
        get => _markerSize;
        set { if (_markerSize != value) { _markerSize = value; NotifyStyleChanged(); } }
    }

    public float? FillOpacity
    {
        get => _fillOpacity;
        set { if (_fillOpacity != value) { _fillOpacity = value; NotifyStyleChanged(); } }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set { if (_isVisible != value) { _isVisible = value; NotifyStyleChanged(); } }
    }

    public bool ShowMarkers
    {
        get => _showMarkers;
        set { if (_showMarkers != value) { _showMarkers = value; NotifyStyleChanged(); } }
    }

    public event EventHandler<ChartSeriesChangedEventArgs>? DataChanged;

    public ChartSeries(string key, string? displayName = null, int initialCapacity = 1024)
    {
        Key = key ?? string.Empty;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? Key : displayName;
        int cap = Math.Max(16, initialCapacity);
        _x = new double[cap];
        _y = new float[cap];
    }

    public void Append(double x, float y, float yLow = float.NaN)
    {
        EnsureCapacity(_count + 1);
        int idx = _count;
        _x[idx] = x;
        _y[idx] = y;
        if (!float.IsNaN(yLow) || _yLow is not null)
        {
            EnsureLowArray();
            _yLow![idx] = float.IsNaN(yLow) ? y : yLow;
        }
        _count++;
        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.Appended, idx, 1));
    }

    public void AppendRange(ReadOnlySpan<double> xs, ReadOnlySpan<float> ys, ReadOnlySpan<float> yLows = default)
    {
        if (xs.Length != ys.Length)
            throw new ArgumentException("X and Y spans must have equal length.");
        if (!yLows.IsEmpty && yLows.Length != xs.Length)
            throw new ArgumentException("YLow span must match X/Y length when provided.");
        if (xs.Length == 0)
            return;

        int start = _count;
        EnsureCapacity(_count + xs.Length);
        xs.CopyTo(_x.AsSpan(start));
        ys.CopyTo(_y.AsSpan(start));

        if (!yLows.IsEmpty)
        {
            EnsureLowArray();
            yLows.CopyTo(_yLow!.AsSpan(start));
        }
        else if (_yLow is not null)
        {
            ys.CopyTo(_yLow.AsSpan(start));
        }

        _count += xs.Length;
        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.Appended, start, xs.Length));
    }

    public void ReplaceAll(ReadOnlySpan<double> xs, ReadOnlySpan<float> ys, ReadOnlySpan<float> yLows = default)
    {
        if (xs.Length != ys.Length)
            throw new ArgumentException("X and Y spans must have equal length.");
        if (!yLows.IsEmpty && yLows.Length != xs.Length)
            throw new ArgumentException("YLow span must match X/Y length when provided.");

        _count = 0;
        if (xs.Length > 0)
        {
            EnsureCapacity(xs.Length);
            xs.CopyTo(_x);
            ys.CopyTo(_y);
            if (!yLows.IsEmpty)
            {
                EnsureLowArray();
                yLows.CopyTo(_yLow!);
            }
            else
            {
                _yLow = null;
            }
            _count = xs.Length;
        }
        else
        {
            _yLow = null;
        }

        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.Reset, 0, _count));
    }

    public void Clear()
    {
        _count = 0;
        _yLow = null;
        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.Reset, 0, 0));
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _x.Length)
            return;

        int next = _x.Length;
        while (next < required)
            next = next > int.MaxValue / 2 ? required : next * 2;

        Array.Resize(ref _x, next);
        Array.Resize(ref _y, next);
        if (_yLow is not null)
            Array.Resize(ref _yLow, next);
    }

    private void EnsureLowArray()
    {
        if (_yLow is not null)
            return;

        _yLow = new float[_x.Length];
        if (_count > 0)
            Array.Copy(_y, _yLow, _count);
    }

    private void NotifyStyleChanged() =>
        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.StyleChanged, 0, _count));
}

