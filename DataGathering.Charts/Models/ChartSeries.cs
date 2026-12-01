// ============================================================================
// File: ChartSeries.cs
// What it is: High-performance Structure-of-Arrays (SoA) data series container
//             that stores X, Y, and optional YLow values in separate parallel
//             primitive arrays (double[] and float[]) so 500,000+ raw points
//             can be appended and uploaded to the GPU with zero per-point object
//             allocations or garbage-collector pressure.
// Analogy: Instead of storing 500,000 separate "index cards" (each holding an X
//          and a Y object), it keeps one long tray of X numbers and one matching
//          tray of Y numbers side-by-side so the graphics card can copy them in bulk.
// Who uses it: Populated by host applications/data streams, observed by
//              D3DChartHost via DataChanged, and uploaded to GPU buffers by
//              SeriesGpuBuffer (Rendering\SeriesGpuBuffer.cs).
// C# keywords:
//   - sealed class : Reference type that cannot be inherited/subclassed.
//   - ReadOnlySpan<T> : Zero-copy read-only window directly over backing arrays.
//   - event EventHandler<T>? : Standard .NET typed event for notifying subscribers.
// ============================================================================

using System.Numerics;

namespace DataGathering.Charts.Models;

/// <summary>
/// High-performance Structure-of-Arrays (SoA) series container designed for 500,000+ raw points
/// without boxing, per-point string allocations, or aggregation.
/// </summary>
/// <remarks>
/// Instead of an array of objects, X, Y, and optional YLow live in separate contiguous primitive arrays
/// (<c>double[]</c> and <c>float[]</c>) exposed cheaply via <see cref="ReadOnlySpan{T}"/>.
/// </remarks>
public sealed class ChartSeries
{
    /// <summary>Contiguous backing array of horizontal X coordinates in 64-bit precision.</summary>
    /// <remarks>Only indices <c>0 .. _count - 1</c> hold active points.</remarks>
    private double[] _x;

    /// <summary>Contiguous backing array of vertical Y values in 32-bit float precision.</summary>
    /// <remarks>Kept at the exact same allocated length as <see cref="_x"/>.</remarks>
    private float[] _y;

    /// <summary>Lazily allocated lower-bound Y array used only when plotting RangeBand series (<c>null</c> otherwise).</summary>
    /// <remarks>Allocated on demand by <see cref="EnsureLowArray"/> to avoid wasting memory on standard series.</remarks>
    private float[]? _yLow;

    /// <summary>Number of active points currently stored in <see cref="_x"/> and <see cref="_y"/>.</summary>
    /// <remarks>Always satisfies <c>0 &lt;= _count &lt;= _x.Length</c>.</remarks>
    private int _count;

    /// <summary>Backing field for <see cref="ChartType"/> (<c>null</c> means inherit the chart's default type).</summary>
    private ChartSeriesType? _chartType;
    /// <summary>Backing field for <see cref="Color"/> (<c>null</c> means use the next palette color).</summary>
    private Vector4? _color;
    /// <summary>Backing field for <see cref="LineThickness"/> (<c>null</c> means inherit chart default).</summary>
    private float? _lineThickness;
    /// <summary>Backing field for <see cref="LineStyle"/>.</summary>
    private LineStyle _lineStyle = LineStyle.Solid;
    /// <summary>Backing field for <see cref="MarkerShape"/>.</summary>
    private MarkerShape _markerShape = MarkerShape.Circle;
    /// <summary>Backing field for <see cref="MarkerSize"/> (<c>null</c> means inherit chart default).</summary>
    private float? _markerSize;
    /// <summary>Backing field for <see cref="FillOpacity"/> (<c>null</c> means inherit chart default).</summary>
    private float? _fillOpacity;
    /// <summary>Backing field for <see cref="IsVisible"/>.</summary>
    private bool _isVisible = true;
    /// <summary>Backing field for <see cref="ShowMarkers"/>.</summary>
    private bool _showMarkers;

    /// <summary>Gets the unique identifier key for this series.</summary>
    /// <remarks>Immutable after construction; used to look up the series in collections and hit-test results.</remarks>
    public string Key { get; }

    /// <summary>Gets or sets the human-readable name shown in legends and tooltips.</summary>
    /// <remarks>Defaults to <see cref="Key"/> when not explicitly supplied.</remarks>
    public string DisplayName { get; set; }

    /// <summary>Gets the number of points currently in the series.</summary>
    /// <remarks>May be smaller than the underlying backing array length due to geometric capacity growth.</remarks>
    public int Count => _count;

    /// <summary>Gets a zero-copy read-only memory slice (<see cref="ReadOnlySpan{T}"/>) over all active X values.</summary>
    /// <remarks>Do not hold references across calls that mutate the series, as array resizing allocates a new array.</remarks>
    public ReadOnlySpan<double> XSpan => _x.AsSpan(0, _count);

    /// <summary>Gets a zero-copy read-only memory slice (<see cref="ReadOnlySpan{T}"/>) over all active Y values.</summary>
    /// <remarks>Matches <see cref="XSpan"/> element-for-element by index.</remarks>
    public ReadOnlySpan<float> YSpan => _y.AsSpan(0, _count);

    /// <summary>Gets a read-only slice of lower Y bounds, or <see cref="ReadOnlySpan{T}.Empty"/> if none were provided.</summary>
    /// <remarks>When non-empty, its length equals <see cref="Count"/>.</remarks>
    public ReadOnlySpan<float> YLowSpan => _yLow is not null ? _yLow.AsSpan(0, _count) : ReadOnlySpan<float>.Empty;

    /// <summary>Gets whether this series has a populated lower-bound array for RangeBand rendering.</summary>
    /// <remarks>Returns <c>true</c> once any point with a non-NaN <c>yLow</c> has been appended or replaced.</remarks>
    public bool HasLowValues => _yLow is not null;

    /// <summary>
    /// Gets or sets an optional per-series visual type override (Line, Area, Bar, etc.);
    /// changing it raises <see cref="DataChanged"/> with <see cref="ChartSeriesChangeKind.StyleChanged"/>.
    /// </summary>
    /// <remarks>Set to <c>null</c> to inherit the parent chart control's default series type.</remarks>
    public ChartSeriesType? ChartType
    {
        get => _chartType;
        set
        {
            // Only notify listeners if the visual type actually changed.
            if (_chartType != value)
            {
                _chartType = value;
                NotifyStyleChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets an optional custom RGBA color override; <c>null</c> uses the theme palette.
    /// </summary>
    /// <remarks>Changing this property raises <see cref="DataChanged"/> with <see cref="ChartSeriesChangeKind.StyleChanged"/>.</remarks>
    public Vector4? Color
    {
        get => _color;
        set
        {
            // Only notify listeners if the RGBA color changed.
            if (_color != value)
            {
                _color = value;
                NotifyStyleChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets an optional stroke thickness override in pixels; <c>null</c> inherits the chart default.
    /// </summary>
    /// <remarks>Changing this property raises <see cref="DataChanged"/> with <see cref="ChartSeriesChangeKind.StyleChanged"/>.</remarks>
    public float? LineThickness
    {
        get => _lineThickness;
        set
        {
            // Only notify listeners if the line thickness changed.
            if (_lineThickness != value)
            {
                _lineThickness = value;
                NotifyStyleChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets the dash pattern (Solid, Dashed, Dotted, DashDot) used when rendering lines.
    /// </summary>
    /// <remarks>Defaults to <see cref="Models.LineStyle.Solid"/>.</remarks>
    public LineStyle LineStyle
    {
        get => _lineStyle;
        set
        {
            // Only notify listeners if the dash pattern changed.
            if (_lineStyle != value)
            {
                _lineStyle = value;
                NotifyStyleChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets the SDF marker shape (Circle, Square, Diamond, etc.) used when markers are visible.
    /// </summary>
    /// <remarks>Defaults to <see cref="Models.MarkerShape.Circle"/>.</remarks>
    public MarkerShape MarkerShape
    {
        get => _markerShape;
        set
        {
            // Only notify listeners if the marker shape changed.
            if (_markerShape != value)
            {
                _markerShape = value;
                NotifyStyleChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets an optional marker radius override in pixels; <c>null</c> inherits the chart default.
    /// </summary>
    /// <remarks>Changing this property raises <see cref="DataChanged"/> with <see cref="ChartSeriesChangeKind.StyleChanged"/>.</remarks>
    public float? MarkerSize
    {
        get => _markerSize;
        set
        {
            // Only notify listeners if the marker size changed.
            if (_markerSize != value)
            {
                _markerSize = value;
                NotifyStyleChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets an optional fill opacity override (<c>0.0</c> to <c>1.0</c>) for Area/Bar/RangeBand series.
    /// </summary>
    /// <remarks>Changing this property raises <see cref="DataChanged"/> with <see cref="ChartSeriesChangeKind.StyleChanged"/>.</remarks>
    public float? FillOpacity
    {
        get => _fillOpacity;
        set
        {
            // Only notify listeners if the fill opacity changed.
            if (_fillOpacity != value)
            {
                _fillOpacity = value;
                NotifyStyleChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets whether this series is drawn on the chart (toggled by clicking legend items).
    /// </summary>
    /// <remarks>Defaults to <c>true</c>.</remarks>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            // Only notify listeners if visibility toggled.
            if (_isVisible != value)
            {
                _isVisible = value;
                NotifyStyleChanged();
            }
        }
    }

    /// <summary>
    /// Gets or sets whether scatter markers are overlaid on top of line/spline/stem vertices.
    /// </summary>
    /// <remarks>Defaults to <c>false</c>; useful for highlighting individual sample vertices on sparse lines.</remarks>
    public bool ShowMarkers
    {
        get => _showMarkers;
        set
        {
            // Only notify listeners if the marker-overlay flag changed.
            if (_showMarkers != value)
            {
                _showMarkers = value;
                NotifyStyleChanged();
            }
        }
    }

    /// <summary>
    /// Raised whenever points are appended, replaced/cleared, or a style property changes.
    /// </summary>
    /// <remarks>Listeners inspect <see cref="ChartSeriesChangedEventArgs.Kind"/> to decide between incremental and full updates.</remarks>
    public event EventHandler<ChartSeriesChangedEventArgs>? DataChanged;

    /// <summary>
    /// Creates a new <see cref="ChartSeries"/> with pre-allocated backing arrays.
    /// </summary>
    /// <param name="key">Unique series key (falls back to empty string if <c>null</c>).</param>
    /// <param name="displayName">Optional legend name; defaults to <paramref name="key"/> when omitted or blank.</param>
    /// <param name="initialCapacity">Initial array capacity (clamped to at least 16).</param>
    /// <remarks>Allocates parallel <c>double[]</c> and <c>float[]</c> arrays upfront to minimize early resizing.</remarks>
    public ChartSeries(string key, string? displayName = null, int initialCapacity = 1024)
    {
        // Normalize null keys to an empty string and fall back DisplayName to Key when blank.
        Key = key ?? string.Empty;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? Key : displayName;
        // Allocate at least 16 slots upfront to avoid tiny immediate resizes.
        int cap = Math.Max(16, initialCapacity);
        _x = new double[cap];
        _y = new float[cap];
    }

    /// <summary>
    /// Appends a single data point (and optional lower bound) to the end of the series and notifies listeners.
    /// </summary>
    /// <param name="x">X coordinate.</param>
    /// <param name="y">Y value (or upper bound for a RangeBand).</param>
    /// <param name="yLow">Optional lower bound for RangeBand; pass <see cref="float.NaN"/> for normal series.</param>
    /// <remarks>Runs in amortized O(1) time and fires <see cref="ChartSeriesChangeKind.Appended"/> for the single new index.</remarks>
    public void Append(double x, float y, float yLow = float.NaN)
    {
        // Grow backing arrays geometrically if full.
        EnsureCapacity(_count + 1);
        int idx = _count;
        _x[idx] = x;
        _y[idx] = y;
        // Lazily allocate _yLow only if a valid yLow value is supplied or _yLow already exists.
        if (!float.IsNaN(yLow) || _yLow is not null)
        {
            EnsureLowArray();
            // The null-forgiving operator (!) tells the compiler _yLow is guaranteed non-null after EnsureLowArray().
            _yLow![idx] = float.IsNaN(yLow) ? y : yLow;
        }
        _count++;
        // Notify GPU buffer listeners so only this single new point needs to be uploaded.
        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.Appended, idx, 1));
    }

    /// <summary>
    /// Appends a contiguous batch of points using <see cref="ReadOnlySpan{T}"/> slices in a single notification.
    /// </summary>
    /// <param name="xs">Span of X coordinates to append.</param>
    /// <param name="ys">Span of Y values (must match <paramref name="xs"/> length).</param>
    /// <param name="yLows">Optional span of lower Y bounds; leave <c>default</c> (empty) for standard series.</param>
    /// <remarks>Significantly faster than calling <see cref="Append"/> in a loop when streaming batches of samples.</remarks>
    public void AppendRange(ReadOnlySpan<double> xs, ReadOnlySpan<float> ys, ReadOnlySpan<float> yLows = default)
    {
        // Guard clauses: validate matching span lengths and exit early on empty input.
        if (xs.Length != ys.Length)
            throw new ArgumentException("X and Y spans must have equal length.");
        if (!yLows.IsEmpty && yLows.Length != xs.Length)
            throw new ArgumentException("YLow span must match X/Y length when provided.");
        if (xs.Length == 0)
            return;

        // Reserve space and bulk-copy X and Y spans directly into the backing arrays.
        int start = _count;
        EnsureCapacity(_count + xs.Length);
        xs.CopyTo(_x.AsSpan(start));
        ys.CopyTo(_y.AsSpan(start));

        // If lower bounds were passed, allocate _yLow if needed and copy them.
        if (!yLows.IsEmpty)
        {
            EnsureLowArray();
            yLows.CopyTo(_yLow!.AsSpan(start));
        }
        else if (_yLow is not null)
        {
            // Keep an existing _yLow array synchronized by defaulting omitted low values to y.
            ys.CopyTo(_yLow.AsSpan(start));
        }

        _count += xs.Length;
        // Fire one Appended notification covering the entire new slice.
        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.Appended, start, xs.Length));
    }

    /// <summary>
    /// Replaces all points in the series with new spans and raises a <see cref="ChartSeriesChangeKind.Reset"/> event.
    /// </summary>
    /// <param name="xs">New X coordinates.</param>
    /// <param name="ys">New Y values (must match <paramref name="xs"/> length).</param>
    /// <param name="yLows">Optional new lower Y bounds.</param>
    /// <remarks>Reuses already-allocated backing arrays whenever capacity is sufficient.</remarks>
    public void ReplaceAll(ReadOnlySpan<double> xs, ReadOnlySpan<float> ys, ReadOnlySpan<float> yLows = default)
    {
        // Validate matching lengths before modifying internal state.
        if (xs.Length != ys.Length)
            throw new ArgumentException("X and Y spans must have equal length.");
        if (!yLows.IsEmpty && yLows.Length != xs.Length)
            throw new ArgumentException("YLow span must match X/Y length when provided.");

        // Reset logical count to 0 (keeping allocated backing arrays for reuse when possible).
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
                // Drop _yLow when replacing with a standard series that has no lower bounds.
                _yLow = null;
            }
            _count = xs.Length;
        }
        else
        {
            _yLow = null;
        }

        // Notify subscribers to rebuild the GPU buffer from scratch.
        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.Reset, 0, _count));
    }

    /// <summary>
    /// Removes all points from the series (keeping existing array capacity) and raises a Reset notification.
    /// </summary>
    /// <remarks>Keeps the allocated <see cref="_x"/> and <see cref="_y"/> buffers so subsequent appends avoid re-allocations.</remarks>
    public void Clear()
    {
        // Reset logical point count, drop optional lower-bound buffer, and emit Reset.
        _count = 0;
        _yLow = null;
        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.Reset, 0, 0));
    }

    /// <summary>
    /// Doubles the backing arrays as needed so they can hold at least <paramref name="required"/> elements
    /// with amortized O(1) append cost.
    /// </summary>
    /// <param name="required">Minimum total element capacity required.</param>
    /// <remarks>Resizes <see cref="_x"/>, <see cref="_y"/>, and (when allocated) <see cref="_yLow"/> together.</remarks>
    private void EnsureCapacity(int required)
    {
        // Fast exit if current arrays already fit.
        if (required <= _x.Length)
            return;

        // Double capacity until it meets or exceeds required (guarding against int32 overflow).
        int next = _x.Length;
        while (next < required)
            next = next > int.MaxValue / 2 ? required : next * 2;

        // Resize all parallel SoA arrays to the exact same capacity.
        Array.Resize(ref _x, next);
        Array.Resize(ref _y, next);
        if (_yLow is not null)
            Array.Resize(ref _yLow, next);
    }

    /// <summary>
    /// Lazily allocates <see cref="_yLow"/> matching <see cref="_x"/>'s length and backfills
    /// any previously added points with their Y values so indices stay aligned.
    /// </summary>
    /// <remarks>No-op if <see cref="_yLow"/> has already been allocated.</remarks>
    private void EnsureLowArray()
    {
        // Exit immediately if the lower-bound array already exists.
        if (_yLow is not null)
            return;

        _yLow = new float[_x.Length];
        // Backfill earlier points so RangeBand has valid lower bounds for indices [0 .. _count - 1].
        if (_count > 0)
            Array.Copy(_y, _yLow, _count);
    }

    /// <summary>
    /// Helper that notifies subscribers when only visual styling properties changed.
    /// </summary>
    /// <remarks>Emits <see cref="ChartSeriesChangeKind.StyleChanged"/> with the current point count.</remarks>
    private void NotifyStyleChanged()
    {
        // Raise DataChanged with StyleChanged so the chart redraws without re-uploading point buffers.
        DataChanged?.Invoke(this, new ChartSeriesChangedEventArgs(ChartSeriesChangeKind.StyleChanged, 0, _count));
    }
}

