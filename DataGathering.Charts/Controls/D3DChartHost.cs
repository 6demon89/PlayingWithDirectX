// ============================================================================
// File: D3DChartHost.cs
// Purpose: Core partial class file for the D3DChartHost WPF chart control.
//   This file handles:
//   - WPF DependencyProperties (bindable settings like ChartType, LineThickness,
//     ShowGrid, ShowCrosshair, SyncGroup, and data source collections).
//   - Internal state fields, GPU buffer caches, and performance telemetry.
//   - Public events (PointClicked, PointHovered, ViewportChanged, MeasurementChanged)
//     and public APIs for reference lines, annotations, and PNG export.
//   - Lifecycle wiring (constructor event subscriptions, render loop hookup,
//     IPC shared memory attachment, and Dispose cleanup).
//   - Data collection subscription (ObservableCollection / ChartSeries) and
//     uploading/appending data points into GPU vertex buffers, plus X-origin
//     shifting and viewport/data bounds math.
// Note on C# "partial class": A single class can be split across multiple .cs
//   files using the "partial" keyword so large controls stay organized by topic
//   (e.g., D3DChartHost.Interaction.cs handles mouse/keyboard/zoom, while
//   rendering lives in another partial file).
// ============================================================================
using DataGathering.Charts.Ipc;
using DataGathering.Charts.MathUtils;
using DataGathering.Charts.Models;
using DataGathering.Charts.Rendering;
using DataGathering.Charts.Themes;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Unified hardware-accelerated Direct3D 11 + Direct2D WPF XY Chart control.
/// Supports Line, Area, StepLine, StepArea, Scatter, Bar, Stem, Spline, and RangeBand charts
/// (including mixed multi-series rendering) with zero data aggregation and 60+ FPS performance
/// at 500,000+ raw datapoints.
/// <para>
/// C# syntax guide:
/// <c>public</c> means accessible anywhere; <c>partial</c> means this class's code is split
/// across multiple files; <c>: D3DHost, IChartViewportSyncTarget, IChartTelemetrySource</c> means it inherits
/// base Direct3D hosting behavior from <c>D3DHost</c>, implements <c>IChartViewportSyncTarget</c> for
/// multi-chart X-axis pan/zoom sync, and exposes read-only performance metrics via <c>IChartTelemetrySource</c>.
/// </para>
/// </summary>
public partial class D3DChartHost : D3DHost, IChartViewportSyncTarget, IChartTelemetrySource
{
    /// <summary>
    /// Compile-time constant (<c>private const</c>) group defining chart limits and GPU vertex layout:
    /// <list type="bullet">
    /// <item><description><c>VertexStrideBytes</c>: Byte size of one 2D vertex (2 floats = 8 bytes).</description></item>
    /// <item><description><c>MaxZoomLevel</c>: Maximum allowed zoom multiplier (10,000x).</description></item>
    /// <item><description><c>MaxZoomHistory</c>: Maximum undo/redo zoom snapshots kept in memory (64).</description></item>
    /// </list>
    /// </summary>
    private const int VertexStrideBytes = sizeof(float) * 2;
    private const float MaxZoomLevel = 10_000f;
    private const int MaxZoomHistory = 64;

    /// <summary>
    /// Shared Direct2D bitmap configuration (<c>static readonly</c> = created once for the whole class
    /// and never reassigned) used when wrapping the Direct3D backbuffer as a 96-DPI B8G8R8A8 render target.
    /// </summary>
    private static readonly BitmapProperties1 TargetBitmapProperties = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
        dpiX: 96,
        dpiY: 96,
        BitmapOptions.Target | BitmapOptions.CannotDraw);

    /// <summary>
    /// Helper for converting between chart data coordinates and screen pixel coordinates.
    /// <c>readonly</c> means the field reference cannot be reassigned after initialization.
    /// </summary>
    private readonly ScreenPixelMath _screenPixelMath = new();

    /// <summary>
    /// Maps each series key (case-sensitive ordinal string) to its GPU vertex/shader-resource buffers.
    /// </summary>
    private readonly Dictionary<string, SeriesGpuBuffer> _seriesGpuData = new(StringComparer.Ordinal);

    /// <summary>
    /// Ordered list of series keys controlling the order in which series are drawn and listed in the legend.
    /// </summary>
    private readonly List<string> _seriesDrawOrder = new();

    /// <summary>
    /// Staging dictionary holding newly appended <see cref="ChartItem"/> points per series until the next GPU upload.
    /// </summary>
    private readonly Dictionary<string, List<ChartItem>> _pendingChartAppends = new(StringComparer.Ordinal);

    /// <summary>
    /// Reusable temporary dictionary used to group flat <see cref="ChartItem"/> lists by <c>SenderID</c> without extra allocations.
    /// </summary>
    private readonly Dictionary<string, List<ChartItem>> _groupingScratch = new(StringComparer.Ordinal);

    /// <summary>
    /// Tracks the distinct series label (<c>SenderID</c>) strings seen in the current <see cref="ChartItemCollection"/>.
    /// </summary>
    private readonly HashSet<string> _chartLabelSet = new(StringComparer.Ordinal);

    /// <summary>
    /// Series keys toggled off interactively by the user clicking items in the floating legend.
    /// </summary>
    private readonly HashSet<string> _interactiveHiddenSeries = new(StringComparer.Ordinal);

    /// <summary>
    /// Horizontal/vertical reference lines added via <see cref="AddReferenceLine"/>.
    /// </summary>
    private readonly List<ChartReferenceLine> _referenceLines = new();

    /// <summary>
    /// Pinned callout annotations added by the user or via <see cref="AddAnnotation"/>.
    /// </summary>
    private readonly List<ChartAnnotation> _annotations = new();

    /// <summary>
    /// Nearest data-point hits along the current vertical crosshair slice, sorted by pixel distance.
    /// </summary>
    private readonly List<ChartPointHit> _activeSliceHits = new();

    /// <summary>
    /// Cached screen-space bounding rectangles for legend rows so mouse clicks/hovers can hit-test them.
    /// Uses a C# value tuple <c>(string Key, RawRectF Bounds)</c>.
    /// </summary>
    private readonly List<(string Key, RawRectF Bounds)> _legendHitRects = new();

    /// <summary>
    /// LIFO (last-in, first-out) stack of past viewport zoom/pan states for Undo Zoom.
    /// </summary>
    private readonly Stack<ChartViewportState> _zoomUndoStack = new();

    /// <summary>
    /// LIFO stack of undone viewport states for Redo Zoom.
    /// </summary>
    private readonly Stack<ChartViewportState> _zoomRedoStack = new();

    /// <summary>
    /// Pre-allocated 1-element and 2-element arrays passed to Direct3D 11 draw calls every frame
    /// to avoid per-frame garbage collection allocations.
    /// </summary>
    private readonly ID3D11Buffer[] _singleVertexBuffer = new ID3D11Buffer[1];
    private readonly uint[] _singleStride = [VertexStrideBytes];
    private readonly uint[] _singleOffset = [0u];
    private readonly ID3D11Buffer[] _singleConstBuffer = new ID3D11Buffer[1];
    private readonly ID3D11ShaderResourceView[] _singleSrv = new ID3D11ShaderResourceView[1];
    private readonly ID3D11ShaderResourceView[] _dualSrvs = new ID3D11ShaderResourceView[2];
    private readonly Vortice.Mathematics.Viewport[] _singleViewport = new Vortice.Mathematics.Viewport[1];
    private readonly RawRect[] _singleScissorRect = new RawRect[1];

    /// <summary>
    /// When <c>true</c>, all series data must be rebuilt and re-uploaded from scratch on the next frame.
    /// </summary>
    private bool _chartDataNeedsFullUpload = true;

    /// <summary>
    /// Tracks whether <see cref="_cachedDataMin"/> and <see cref="_cachedDataMax"/> hold valid bounds from actual data.
    /// </summary>
    private bool _hasCachedBounds;

    /// <summary>
    /// Minimum relative (X - _chartXOrigin, Y) corner across all loaded data points.
    /// </summary>
    private Vector2 _cachedDataMin = Vector2.Zero;

    /// <summary>
    /// Maximum relative (X - _chartXOrigin, Y) corner across all loaded data points.
    /// </summary>
    private Vector2 _cachedDataMax = Vector2.One;

    /// <summary>
    /// Double-precision X baseline subtracted from raw X values before converting to 32-bit GPU floats,
    /// preserving precision for large timestamps or coordinates. <c>protected</c> allows derived/partial access.
    /// </summary>
    protected double _chartXOrigin;

    /// <summary>
    /// Currently attached item collection (nullable <c>?</c> means it may be <c>null</c> when unbound).
    /// </summary>
    private ObservableCollection<ChartItem>? _subscribedCollection;

    /// <summary>
    /// Currently attached typed multi-series collection (nullable <c>?</c> means it may be <c>null</c>).
    /// </summary>
    private ObservableCollection<ChartSeries>? _subscribedSeriesCollection;

    /// <summary>
    /// Currently attached MVVM command router used to trigger zoom/pan/export actions from external UI buttons.
    /// </summary>
    private ChartCommandRouter? _attachedRouter;

    /// <summary>
    /// IPC (inter-process communication) memory-mapped file reader for streaming chart data from another process.
    /// </summary>
    private SharedChartDataReader? _sharedChartDataReader;

    /// <summary>
    /// Name of the <see cref="ChartSyncBus"/> group this chart is currently registered with, or <c>null</c>.
    /// </summary>
    private string? _registeredSyncGroup;

    /// <summary>
    /// Re-entrancy guard flag set to <c>true</c> while applying an incoming synced X-range from another chart
    /// so we do not rebroadcast the same change in an infinite loop.
    /// </summary>
    private bool _isApplyingSyncedViewport;

    /// <summary>
    /// Tracks whether this control is currently subscribed to WPF's per-frame <see cref="CompositionTarget.Rendering"/> event.
    /// </summary>
    private bool _renderLoopAttached;

    /// <summary>
    /// Margins (Left, Top, Right, Bottom) in pixels reserved around the plot area for axis ticks and labels.
    /// </summary>
    private Thickness _chartPadding = new(72, 18, 22, 38);

    /// <summary>
    /// Number of background grid divisions along each axis.
    /// </summary>
    private readonly int _gridLines = 10;

    // Viewport state + optional smooth interpolation targets
    /// <summary>
    /// Current horizontal zoom multiplier (1.0 = full data width visible).
    /// </summary>
    private float _zoomX = 1.0f;

    /// <summary>
    /// Current vertical zoom multiplier (1.0 = full data height visible).
    /// </summary>
    private float _zoomY = 1.0f;

    /// <summary>
    /// Current viewport center in relative data coordinates, or <c>null</c> when centered at 1x zoom.
    /// </summary>
    private Vector2? _zoomCenter;

    /// <summary>
    /// Target horizontal zoom used when smoothly animating transitions.
    /// </summary>
    private float _targetZoomX = 1.0f;

    /// <summary>
    /// Target vertical zoom used when smoothly animating transitions.
    /// </summary>
    private float _targetZoomY = 1.0f;

    /// <summary>
    /// Target viewport center in relative data coordinates during smooth zoom/pan animations.
    /// </summary>
    private Vector2? _targetZoomCenter;

    /// <summary>
    /// True while the viewport is smoothly interpolating toward <see cref="_targetZoomX"/>/<see cref="_targetZoomY"/>.
    /// </summary>
    private bool _isAnimatingViewport;

    // Performance telemetry
    /// <summary>
    /// High-resolution stopwatch measuring how long each individual frame takes to render.
    /// </summary>
    private readonly Stopwatch _frameTimer = Stopwatch.StartNew();

    /// <summary>
    /// Stopwatch measuring rolling 1-second windows for FPS (frames per second) calculation.
    /// </summary>
    private readonly Stopwatch _fpsWindowTimer = Stopwatch.StartNew();

    /// <summary>
    /// Frame counter accumulated inside the current FPS measurement window.
    /// </summary>
    private int _fpsFrameCount;

    /// <summary>
    /// Gets the most recently measured rendering rate in frames per second.
    /// <c>private set</c> means external callers can read it, while only this class can update it.
    /// </summary>
    public double CurrentFps { get; private set; }

    /// <summary>
    /// Gets the duration in milliseconds of the last rendered frame.
    /// </summary>
    public double LastFrameTimeMs { get; private set; }

    /// <summary>
    /// Gets the total number of raw data points drawn in the last rendered frame.
    /// </summary>
    public int LastRenderedPointCount { get; private set; }

    #region Public Events
    /// <summary>
    /// Raised when the user clicks or double-clicks a hovered data point on the chart.
    /// Subscribers attach with <c>+=</c> to receive <see cref="ChartPointEventArgs"/>.
    /// </summary>
    public event EventHandler<ChartPointEventArgs>? PointClicked;

    /// <summary>
    /// Raised when the hovered data point changes (or becomes <c>null</c> when the mouse moves away).
    /// </summary>
    public event EventHandler<ChartPointHit?>? PointHovered;

    /// <summary>
    /// Raised whenever the visible X/Y viewport bounds or zoom factors change.
    /// </summary>
    public event EventHandler<ChartViewportChangedEventArgs>? ViewportChanged;

    /// <summary>
    /// Raised when the interactive distance/delta measurement ruler is updated or cleared (<c>null</c>).
    /// </summary>
    public event EventHandler<ChartMeasurement?>? MeasurementChanged;
    #endregion

    #region DependencyProperties
    /// <summary>
    /// Gets or sets the flat collection of <see cref="ChartItem"/> points bound from XAML or ViewModel.
    /// <para>
    /// WPF DependencyProperty note: A DependencyProperty has two parts—this normal C# property wrapper
    /// (calling <c>GetValue</c>/<c>SetValue</c>) and a matching <c>static readonly DependencyProperty</c> field
    /// so WPF data binding, styles, and animations can target it.
    /// </para>
    /// </summary>
    public ObservableCollection<ChartItem>? ChartItemCollection
    {
        get => (ObservableCollection<ChartItem>?)GetValue(ChartItemCollectionProperty);
        set => SetValue(ChartItemCollectionProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="ChartItemCollection"/> WPF DependencyProperty.
    /// Registers <see cref="OnChartItemsChanged"/> to run whenever a new collection is assigned.
    /// </summary>
    public static readonly DependencyProperty ChartItemCollectionProperty =
        DependencyProperty.Register(
            nameof(ChartItemCollection),
            typeof(ObservableCollection<ChartItem>),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnChartItemsChanged));

    /// <summary>
    /// Gets or sets a collection of typed <see cref="ChartSeries"/> objects for multi-series
    /// and mixed-chart-type rendering (for example, Line + Bar + RangeBand on the same plot).
    /// </summary>
    public ObservableCollection<ChartSeries>? SeriesCollection
    {
        get => (ObservableCollection<ChartSeries>?)GetValue(SeriesCollectionProperty);
        set => SetValue(SeriesCollectionProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="SeriesCollection"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty SeriesCollectionProperty =
        DependencyProperty.Register(
            nameof(SeriesCollection),
            typeof(ObservableCollection<ChartSeries>),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSeriesCollectionChanged));

    /// <summary>
    /// Gets or sets the default chart rendering style (Line, Area, Scatter, Bar, etc.)
    /// used when rendering <see cref="ChartItemCollection"/> or series without an explicit override.
    /// </summary>
    public ChartSeriesType ChartType
    {
        get => (ChartSeriesType)GetValue(ChartTypeProperty);
        set => SetValue(ChartTypeProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="ChartType"/> WPF DependencyProperty (defaults to <see cref="ChartSeriesType.Line"/>).
    /// </summary>
    public static readonly DependencyProperty ChartTypeProperty =
        DependencyProperty.Register(
            nameof(ChartType),
            typeof(ChartSeriesType),
            typeof(D3DChartHost),
            new PropertyMetadata(ChartSeriesType.Line, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets the stroke thickness in pixels for line-based series (valid range: greater than 0 up to 64).
    /// </summary>
    public float LineThickness
    {
        get => (float)GetValue(LineThicknessProperty);
        set => SetValue(LineThicknessProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="LineThickness"/> WPF DependencyProperty with a validation callback
    /// ensuring the thickness is a finite number between 0 (exclusive) and 64 (inclusive).
    /// </summary>
    public static readonly DependencyProperty LineThicknessProperty =
        DependencyProperty.Register(
            nameof(LineThickness),
            typeof(float),
            typeof(D3DChartHost),
            new PropertyMetadata(2f, OnSceneOptionChanged),
            value => value is float thickness && float.IsFinite(thickness) && thickness > 0f && thickness <= 64f);

    /// <summary>
    /// Gets or sets the line dash pattern (Solid, Dashed, Dotted, etc.) for line series.
    /// </summary>
    public LineStyle LineStyle
    {
        get => (LineStyle)GetValue(LineStyleProperty);
        set => SetValue(LineStyleProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="LineStyle"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty LineStyleProperty =
        DependencyProperty.Register(
            nameof(LineStyle),
            typeof(LineStyle),
            typeof(D3DChartHost),
            new PropertyMetadata(LineStyle.Solid, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets the point marker geometry (Circle, Square, Diamond, etc.) for scatter/marker series.
    /// </summary>
    public MarkerShape MarkerShape
    {
        get => (MarkerShape)GetValue(MarkerShapeProperty);
        set => SetValue(MarkerShapeProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="MarkerShape"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty MarkerShapeProperty =
        DependencyProperty.Register(
            nameof(MarkerShape),
            typeof(MarkerShape),
            typeof(D3DChartHost),
            new PropertyMetadata(MarkerShape.Circle, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets the marker radius/size in pixels.
    /// </summary>
    public float MarkerSize
    {
        get => (float)GetValue(MarkerSizeProperty);
        set => SetValue(MarkerSizeProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="MarkerSize"/> WPF DependencyProperty (defaults to 4.5 px).
    /// </summary>
    public static readonly DependencyProperty MarkerSizeProperty =
        DependencyProperty.Register(
            nameof(MarkerSize),
            typeof(float),
            typeof(D3DChartHost),
            new PropertyMetadata(4.5f, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets the alpha opacity (0.0 to 1.0) used for shaded Area, StepArea, Bar, and RangeBand fills.
    /// </summary>
    public float FillOpacity
    {
        get => (float)GetValue(FillOpacityProperty);
        set => SetValue(FillOpacityProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="FillOpacity"/> WPF DependencyProperty (defaults to 0.38).
    /// </summary>
    public static readonly DependencyProperty FillOpacityProperty =
        DependencyProperty.Register(
            nameof(FillOpacity),
            typeof(float),
            typeof(D3DChartHost),
            new PropertyMetadata(0.38f, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets the fraction of each X-spacing slot occupied by a bar in Bar charts (defaults to 0.72).
    /// </summary>
    public float BarWidthFraction
    {
        get => (float)GetValue(BarWidthFractionProperty);
        set => SetValue(BarWidthFractionProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="BarWidthFraction"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty BarWidthFractionProperty =
        DependencyProperty.Register(
            nameof(BarWidthFraction),
            typeof(float),
            typeof(D3DChartHost),
            new PropertyMetadata(0.72f, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets an optional Y-axis baseline where Area, Bar, and Stem fills start;
    /// <c>null</c> (<c>float?</c> = nullable float) lets the chart choose a default baseline automatically.
    /// </summary>
    public float? BaselineY
    {
        get => (float?)GetValue(BaselineYProperty);
        set => SetValue(BaselineYProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="BaselineY"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty BaselineYProperty =
        DependencyProperty.Register(
            nameof(BaselineY),
            typeof(float?),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets the Windows shared-memory (IPC) mapping name used to poll high-frequency chart data
    /// produced by an external process.
    /// </summary>
    public string? SharedMemoryName
    {
        get => (string?)GetValue(SharedMemoryNameProperty);
        set => SetValue(SharedMemoryNameProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="SharedMemoryName"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty SharedMemoryNameProperty =
        DependencyProperty.Register(
            nameof(SharedMemoryName),
            typeof(string),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSharedMemoryNameChanged));

    /// <summary>
    /// Gets or sets whether the chart redraws continuously on every frame regardless of dirty flags.
    /// </summary>
    public bool RenderIndependantlyFromDataFlow
    {
        get => (bool)GetValue(RenderIndependantlyFromDataFlowProperty);
        set => SetValue(RenderIndependantlyFromDataFlowProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="RenderIndependantlyFromDataFlow"/> WPF DependencyProperty.
    /// The inline lambda callback (<c>(o, e) =&gt; ...</c>) forwards the new boolean into <c>_ignoreDirty</c>.
    /// </summary>
    public static readonly DependencyProperty RenderIndependantlyFromDataFlowProperty =
        DependencyProperty.Register(
            nameof(RenderIndependantlyFromDataFlow),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, (o, e) =>
            {
                // Pattern-match the DependencyObject to D3DChartHost before updating render flags.
                if (o is D3DChartHost host)
                {
                    host._ignoreDirty = (bool)e.NewValue;
                    host._overlayDirty = true;
                }
            }));

    /// <summary>
    /// Gets or sets an optional formatter converting numeric X values into custom axis/tooltip strings (such as timestamps).
    /// </summary>
    public IAxisPreprocessor? XValueDisplayFormat
    {
        get => (IAxisPreprocessor?)GetValue(XValueDisplayFormatProperty);
        set => SetValue(XValueDisplayFormatProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="XValueDisplayFormat"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty XValueDisplayFormatProperty =
        DependencyProperty.Register(
            nameof(XValueDisplayFormat),
            typeof(IAxisPreprocessor),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnOverlayOptionChanged));

    /// <summary>
    /// Gets or sets an optional formatter converting numeric Y values into custom axis/tooltip strings (such as units).
    /// </summary>
    public IAxisPreprocessor? YValueDisplayFormat
    {
        get => (IAxisPreprocessor?)GetValue(YValueDisplayFormatProperty);
        set => SetValue(YValueDisplayFormatProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="YValueDisplayFormat"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty YValueDisplayFormatProperty =
        DependencyProperty.Register(
            nameof(YValueDisplayFormat),
            typeof(IAxisPreprocessor),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnOverlayOptionChanged));

    /// <summary>
    /// Gets or sets whether the background coordinate grid lines are drawn.
    /// </summary>
    public bool ShowGrid
    {
        get => (bool)GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="ShowGrid"/> WPF DependencyProperty (defaults to <c>true</c>).
    /// </summary>
    public static readonly DependencyProperty ShowGridProperty =
        DependencyProperty.Register(
            nameof(ShowGrid),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(true, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets whether the interactive hover crosshair and snap tooltip are drawn when the mouse is inside the plot.
    /// </summary>
    public bool ShowCrosshair
    {
        get => (bool)GetValue(ShowCrosshairProperty);
        set => SetValue(ShowCrosshairProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="ShowCrosshair"/> WPF DependencyProperty (defaults to <c>true</c>).
    /// </summary>
    public static readonly DependencyProperty ShowCrosshairProperty =
        DependencyProperty.Register(
            nameof(ShowCrosshair),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(true, OnOverlayOptionChanged));

    /// <summary>
    /// Gets or sets how the crosshair snaps to data points (e.g. vertical slice across all series vs. single nearest point).
    /// </summary>
    public CrosshairSnapMode CrosshairSnapMode
    {
        get => (CrosshairSnapMode)GetValue(CrosshairSnapModeProperty);
        set => SetValue(CrosshairSnapModeProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="CrosshairSnapMode"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty CrosshairSnapModeProperty =
        DependencyProperty.Register(
            nameof(CrosshairSnapMode),
            typeof(CrosshairSnapMode),
            typeof(D3DChartHost),
            new PropertyMetadata(CrosshairSnapMode.VerticalSliceAllSeries, OnOverlayOptionChanged));

    /// <summary>
    /// Gets or sets what left-click dragging inside the plot performs (Navigate/Pan, BoxZoom, Measure, or Annotate).
    /// </summary>
    public ChartInteractionMode InteractionMode
    {
        get => (ChartInteractionMode)GetValue(InteractionModeProperty);
        set => SetValue(InteractionModeProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="InteractionMode"/> WPF DependencyProperty (defaults to <see cref="ChartInteractionMode.Navigate"/>).
    /// </summary>
    public static readonly DependencyProperty InteractionModeProperty =
        DependencyProperty.Register(
            nameof(InteractionMode),
            typeof(ChartInteractionMode),
            typeof(D3DChartHost),
            new PropertyMetadata(ChartInteractionMode.Navigate, OnOverlayOptionChanged));

    /// <summary>
    /// Gets or sets whether the interactive floating series legend is rendered on the chart overlay.
    /// </summary>
    public bool ShowLegend
    {
        get => (bool)GetValue(ShowLegendProperty);
        set => SetValue(ShowLegendProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="ShowLegend"/> WPF DependencyProperty (defaults to <c>false</c>).
    /// </summary>
    public static readonly DependencyProperty ShowLegendProperty =
        DependencyProperty.Register(
            nameof(ShowLegend),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, OnOverlayOptionChanged));

    /// <summary>
    /// Gets or sets whether the top overview minimap scrubber bar is displayed above the main plot area.
    /// </summary>
    public bool ShowMinimap
    {
        get => (bool)GetValue(ShowMinimapProperty);
        set => SetValue(ShowMinimapProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="ShowMinimap"/> WPF DependencyProperty (triggers full layout recalculation when toggled).
    /// </summary>
    public static readonly DependencyProperty ShowMinimapProperty =
        DependencyProperty.Register(
            nameof(ShowMinimap),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, OnLayoutOptionChanged));

    /// <summary>
    /// Gets or sets whether the real-time FPS, frame time, and rendered point-count HUD is shown.
    /// </summary>
    public bool ShowPerformanceOverlay
    {
        get => (bool)GetValue(ShowPerformanceOverlayProperty);
        set => SetValue(ShowPerformanceOverlayProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="ShowPerformanceOverlay"/> WPF DependencyProperty (defaults to <c>false</c>).
    /// </summary>
    public static readonly DependencyProperty ShowPerformanceOverlayProperty =
        DependencyProperty.Register(
            nameof(ShowPerformanceOverlay),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, OnOverlayOptionChanged));

    /// <summary>
    /// Gets or sets whether button/keyboard zoom and pan changes interpolate smoothly across frames.
    /// </summary>
    public bool EnableSmoothTransitions
    {
        get => (bool)GetValue(EnableSmoothTransitionsProperty);
        set => SetValue(EnableSmoothTransitionsProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="EnableSmoothTransitions"/> WPF DependencyProperty (defaults to <c>true</c>).
    /// </summary>
    public static readonly DependencyProperty EnableSmoothTransitionsProperty =
        DependencyProperty.Register(
            nameof(EnableSmoothTransitions),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(true));

    /// <summary>
    /// Gets or sets whether zooming along X automatically fits the Y-axis range to the currently visible data points.
    /// </summary>
    public bool AutoFitYOnZoom
    {
        get => (bool)GetValue(AutoFitYOnZoomProperty);
        set => SetValue(AutoFitYOnZoomProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="AutoFitYOnZoom"/> WPF DependencyProperty.
    /// Enabling it immediately calls <see cref="FitYToVisible"/> on the host control.
    /// </summary>
    public static readonly DependencyProperty AutoFitYOnZoomProperty =
        DependencyProperty.Register(
            nameof(AutoFitYOnZoom),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, (d, e) =>
            {
                // When AutoFitYOnZoom is turned on, immediately fit the vertical range to visible data.
                if (d is D3DChartHost host && (bool)e.NewValue)
                    host.FitYToVisible();
            }));

    /// <summary>
    /// Gets or sets the optional synchronization group name. Charts sharing the same <c>SyncGroup</c>
    /// mirror each other's visible X-axis range via <see cref="ChartSyncBus"/>.
    /// </summary>
    public string? SyncGroup
    {
        get => (string?)GetValue(SyncGroupProperty);
        set => SetValue(SyncGroupProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="SyncGroup"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty SyncGroupProperty =
        DependencyProperty.Register(
            nameof(SyncGroup),
            typeof(string),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSyncGroupChanged));

    /// <summary>
    /// Gets or sets an external read-only set of series keys that should remain hidden from rendering.
    /// </summary>
    public IReadOnlySet<string>? HiddenSeriesKeys
    {
        get => (IReadOnlySet<string>?)GetValue(HiddenSeriesKeysProperty);
        set => SetValue(HiddenSeriesKeysProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="HiddenSeriesKeys"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty HiddenSeriesKeysProperty =
        DependencyProperty.Register(
            nameof(HiddenSeriesKeys),
            typeof(IReadOnlySet<string>),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets a monotonically bumped integer version counter used by ViewModels to notify the chart
    /// when the contents of <see cref="HiddenSeriesKeys"/> have mutated in place.
    /// </summary>
    public int SeriesFilterVersion
    {
        get => (int)GetValue(SeriesFilterVersionProperty);
        set => SetValue(SeriesFilterVersionProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="SeriesFilterVersion"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty SeriesFilterVersionProperty =
        DependencyProperty.Register(
            nameof(SeriesFilterVersion),
            typeof(int),
            typeof(D3DChartHost),
            new PropertyMetadata(0, OnSceneOptionChanged));

    /// <summary>
    /// Gets or sets an optional <see cref="ChartCommandRouter"/> linking toolbar buttons/commands to this chart.
    /// </summary>
    public ChartCommandRouter? CommandRouter
    {
        get => (ChartCommandRouter?)GetValue(CommandRouterProperty);
        set => SetValue(CommandRouterProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="CommandRouter"/> WPF DependencyProperty.
    /// </summary>
    public static readonly DependencyProperty CommandRouterProperty =
        DependencyProperty.Register(
            nameof(CommandRouter),
            typeof(ChartCommandRouter),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnCommandRouterChanged));

    /// <summary>
    /// Gets or sets the formatted zoom level string (e.g. <c>"1.0×"</c>) bound two-way to UI status badges.
    /// </summary>
    public string ZoomLevelDisplay
    {
        get => (string)GetValue(ZoomLevelDisplayProperty);
        set => SetValue(ZoomLevelDisplayProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="ZoomLevelDisplay"/> WPF DependencyProperty configured with
    /// <see cref="FrameworkPropertyMetadataOptions.BindsTwoWayByDefault"/> so XAML bindings update automatically.
    /// </summary>
    public static readonly DependencyProperty ZoomLevelDisplayProperty =
        DependencyProperty.Register(
            nameof(ZoomLevelDisplay),
            typeof(string),
            typeof(D3DChartHost),
            new FrameworkPropertyMetadata("1.0×", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>
    /// WPF property-changed callback invoked when <see cref="ChartItemCollection"/> changes.
    /// </summary>
    /// <param name="d">The <see cref="D3DChartHost"/> instance whose property changed.</param>
    /// <param name="e">Event arguments carrying the old and new collection references.</param>
    private static void OnChartItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Safely cast d to D3DChartHost and subscribe to the new ObservableCollection (or null).
        if (d is D3DChartHost host)
            host.AttachCollection(e.NewValue as ObservableCollection<ChartItem>);
    }

    /// <summary>
    /// WPF property-changed callback invoked when <see cref="SeriesCollection"/> changes.
    /// </summary>
    /// <param name="d">The <see cref="D3DChartHost"/> instance whose property changed.</param>
    /// <param name="e">Event arguments carrying the old and new series collections.</param>
    private static void OnSeriesCollectionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Safely cast d to D3DChartHost and subscribe to the new typed series collection.
        if (d is D3DChartHost host)
            host.AttachSeriesCollection(e.NewValue as ObservableCollection<ChartSeries>);
    }

    /// <summary>
    /// WPF property-changed callback invoked when <see cref="SharedMemoryName"/> changes.
    /// </summary>
    /// <param name="d">The <see cref="D3DChartHost"/> instance whose property changed.</param>
    /// <param name="e">Event arguments describing the property change.</param>
    private static void OnSharedMemoryNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Re-open (or close) the IPC shared-memory reader for the updated mapping name.
        if (d is D3DChartHost host)
            host.AttachSharedMemory();
    }

    /// <summary>
    /// WPF property-changed callback invoked when <see cref="SyncGroup"/> changes.
    /// </summary>
    /// <param name="d">The <see cref="D3DChartHost"/> instance whose property changed.</param>
    /// <param name="e">Event arguments carrying the new sync group name.</param>
    private static void OnSyncGroupChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Unregister from the previous ChartSyncBus group and register with the new one.
        if (d is D3DChartHost host)
            host.UpdateSyncGroupRegistration(e.NewValue as string);
    }

    /// <summary>
    /// Shared WPF callback for properties that alter how data geometry or the grid is drawn.
    /// Marks both the Direct3D scene and Direct2D overlay dirty so they redraw on the next frame.
    /// </summary>
    /// <param name="d">The <see cref="D3DChartHost"/> instance whose property changed.</param>
    /// <param name="e">Event arguments describing the property change.</param>
    private static void OnSceneOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Request a redraw of the Direct3D scene layer and the Direct2D overlay layer.
        if (d is D3DChartHost host)
        {
            host._sceneDirty = true;
            host._overlayDirty = true;
        }
    }

    /// <summary>
    /// Shared WPF callback for properties that alter plot layout geometry (e.g., toggling the minimap).
    /// Marks the grid, scene, and overlay dirty so everything re-measures and redraws.
    /// </summary>
    /// <param name="d">The <see cref="D3DChartHost"/> instance whose property changed.</param>
    /// <param name="e">Event arguments describing the property change.</param>
    private static void OnLayoutOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Rebuilding the grid vertex buffer also forces the scene and overlay to refresh.
        if (d is D3DChartHost host)
        {
            host._gridDirty = true;
            host._sceneDirty = true;
            host._overlayDirty = true;
        }
    }

    /// <summary>
    /// Shared WPF callback for overlay-only visual options (crosshair, legend, axis labels, HUD).
    /// </summary>
    /// <param name="d">The <see cref="D3DChartHost"/> instance whose property changed.</param>
    /// <param name="e">Event arguments describing the property change.</param>
    private static void OnOverlayOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Only the 2D overlay texture needs to be repainted; the 3D scene remains valid.
        if (d is D3DChartHost host)
            host._overlayDirty = true;
    }

    /// <summary>
    /// WPF property-changed callback invoked when <see cref="CommandRouter"/> changes.
    /// </summary>
    /// <param name="d">The <see cref="D3DChartHost"/> instance whose property changed.</param>
    /// <param name="e">Event arguments carrying the new <see cref="ChartCommandRouter"/>.</param>
    private static void OnCommandRouterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Unhook events from the previous router and hook up the new router.
        if (d is D3DChartHost host)
            host.AttachRouter(e.NewValue as ChartCommandRouter);
    }
    #endregion

    /// <summary>
    /// Initializes a new <see cref="D3DChartHost"/> control, wiring up WPF layout/input events,
    /// theme change notifications, and the <c>WindowReady</c> callback that initializes Direct3D.
    /// </summary>
    public D3DChartHost()
    {
        // Defer swap-chain resizing onto the WPF dispatcher when the control size changes.
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
        // Subscribe to mouse, wheel, and keyboard events forwarded from the native HWND host.
        MouseMove += HandleMouseMove;
        MouseLeaveHost += HandleMouseLeave;
        MouseLeftButtonDownWithModifiers += HandleLeftButtonDown;
        MouseLeftButtonUpAt += HandleLeftButtonUp;
        MouseDoubleClickAt += HandleDoubleClick;
        MouseRightButtonDownAt += HandleRightButtonDown;
        MouseRightButtonUpAt += HandleRightButtonUp;
        MouseMiddleButtonDownAt += HandleMiddleButtonDown;
        MouseMiddleButtonUpAt += HandleMiddleButtonUp;
        MouseXButtonDown += HandleXButtonDown;
        MouseWheelWithModifiers += HandleMouseWheelZoom;
        KeyPressedWithModifiers += HandleKeyPressed;
        // Mark the 2D overlay dirty whenever Windows requests a WM_PAINT repaint.
        PaintRequested += () => _overlayDirty = true;
        // Re-render when the application theme (light/dark colors) changes.
        RenderResource.Instance.ThemeChanged += HandleThemeChanged;

        // Wait until the underlying Win32 child window handle (_hwndHost) is created before starting Direct3D.
        WindowReady += () =>
        {
            // Initialize Direct3D 11 device, context, and swap chain against the child HWND.
            InitializeD3D(_hwndHost);
            // Size the GPU backbuffer to match the current control dimensions.
            ResizeSwapChain();
            // Open any configured IPC shared-memory stream.
            AttachSharedMemory();
            // Force a full upload of data, grid, scene, and overlay on the very first frame.
            _chartDataNeedsFullUpload = true;
            _hasCachedBounds = false;
            _chartDirty = true;
            _gridDirty = true;
            _sceneDirty = true;
            _overlayDirty = true;
            // Start ticking on every WPF display-refresh frame.
            AttachRenderLoop();
        };
    }

    /// <summary>
    /// Subscribes <see cref="OnCompositionTargetRendering"/> to WPF's display-refresh render loop
    /// if it is not already attached.
    /// </summary>
    private void AttachRenderLoop()
    {
        // Guard against subscribing twice (which would render every frame twice).
        if (_renderLoopAttached)
            return;
        _renderLoopAttached = true;
        CompositionTarget.Rendering += OnCompositionTargetRendering;
    }

    /// <summary>
    /// Unsubscribes <see cref="OnCompositionTargetRendering"/> from WPF's render loop
    /// so the control stops rendering when destroyed or disposed.
    /// </summary>
    private void DetachRenderLoop()
    {
        // Nothing to detach if we are not currently subscribed.
        if (!_renderLoopAttached)
            return;
        _renderLoopAttached = false;
        CompositionTarget.Rendering -= OnCompositionTargetRendering;
    }

    /// <summary>
    /// WPF <see cref="CompositionTarget.Rendering"/> callback invoked once per display VSync frame.
    /// The <c>=&gt;</c> lambda expression forwards straight to <c>RenderFrame()</c>.
    /// </summary>
    /// <param name="sender">The rendering event source (unused).</param>
    /// <param name="e">Rendering frame event arguments (unused).</param>
    private void OnCompositionTargetRendering(object? sender, EventArgs e) => RenderFrame();

    /// <summary>
    /// Disposes any existing IPC shared-memory reader and, if <see cref="SharedMemoryName"/> is set,
    /// attempts to open the named memory-mapped chart data buffer.
    /// </summary>
    private void AttachSharedMemory()
    {
        // Safely dispose the previous reader if one is open (?. skips Dispose when null).
        _sharedChartDataReader?.Dispose();
        _sharedChartDataReader = null;

        // Only open shared memory when a non-empty mapping name has been configured.
        if (!string.IsNullOrWhiteSpace(SharedMemoryName))
        {
            try
            {
                _sharedChartDataReader = SharedChartDataReader.Open(SharedMemoryName);
            }
            catch (Exception ex)
            {
                // The producer process may not have created the shared-memory segment yet; log and continue.
                Debug.WriteLine($"Shared chart memory '{SharedMemoryName}' not ready yet: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Updates registration on the global <see cref="ChartSyncBus"/> when <see cref="SyncGroup"/> changes.
    /// </summary>
    /// <param name="group">The new sync group name, or <c>null</c>/whitespace to opt out of syncing.</param>
    private void UpdateSyncGroupRegistration(string? group)
    {
        // Leave the old sync group first so stale chart references do not remain registered.
        if (!string.IsNullOrWhiteSpace(_registeredSyncGroup))
            ChartSyncBus.Unregister(_registeredSyncGroup, this);

        // Remember and join the new sync group if one was provided.
        _registeredSyncGroup = group;
        if (!string.IsNullOrWhiteSpace(_registeredSyncGroup))
            ChartSyncBus.Register(_registeredSyncGroup, this);
    }

    /// <summary>
    /// Computes the pixel rectangle inside the backbuffer where chart data curves and grid lines are drawn,
    /// accounting for axis margins and optional top minimap height.
    /// </summary>
    /// <returns>A <see cref="Rect"/> in physical backbuffer pixels (minimum 1x1).</returns>
    protected Rect GetPlotRect()
    {
        // Reserve 36 extra pixels at the top when the overview minimap bar is enabled.
        double topExtra = ShowMinimap ? 36d : 0d;
        double left = _chartPadding.Left;
        double top = _chartPadding.Top + topExtra;
        // Clamp width and height to at least 1 pixel so coordinate math never divides by zero.
        double width = Math.Max(1d, _backbufferWidth - _chartPadding.Left - _chartPadding.Right);
        double height = Math.Max(1d, _backbufferHeight - top - _chartPadding.Bottom);
        return new Rect(left, top, width, height);
    }

    /// <summary>
    /// Computes the pixel rectangle for the 24-pixel-tall overview minimap scrubber bar above the plot.
    /// </summary>
    /// <returns>A <see cref="Rect"/> in physical backbuffer pixels.</returns>
    protected Rect GetMinimapRect()
    {
        double left = _chartPadding.Left;
        double top = 8d;
        double width = Math.Max(1d, _backbufferWidth - _chartPadding.Left - _chartPadding.Right);
        return new Rect(left, top, width, 24d);
    }

    #region Public Reference Lines, Annotations & Export API
    /// <summary>
    /// Adds a horizontal or vertical reference threshold line to the chart overlay.
    /// </summary>
    /// <param name="line">The reference line definition to add (must not be <c>null</c>).</param>
    public void AddReferenceLine(ChartReferenceLine line)
    {
        // Validate non-null input early using .NET's built-in guard helper.
        ArgumentNullException.ThrowIfNull(line);
        _referenceLines.Add(line);
        _overlayDirty = true;
    }

    /// <summary>
    /// Removes all reference lines from the chart and triggers an overlay redraw.
    /// </summary>
    public void ClearReferenceLines()
    {
        // Skip marking dirty if there are already no reference lines.
        if (_referenceLines.Count == 0) return;
        _referenceLines.Clear();
        _overlayDirty = true;
    }

    /// <summary>
    /// Adds a pinned text callout annotation at a data coordinate on the chart.
    /// </summary>
    /// <param name="annotation">The annotation to add (must not be <c>null</c>).</param>
    public void AddAnnotation(ChartAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        _annotations.Add(annotation);
        _overlayDirty = true;
    }

    /// <summary>
    /// Removes all pinned annotations from the chart and triggers an overlay redraw.
    /// </summary>
    public void ClearAnnotations()
    {
        // Avoid unnecessary overlay repaints when the list is already empty.
        if (_annotations.Count == 0) return;
        _annotations.Clear();
        _overlayDirty = true;
    }

    /// <summary>
    /// Saves the current Direct3D backbuffer image to a PNG file on disk.
    /// </summary>
    /// <param name="filePath">Destination file path for the exported PNG image.</param>
    /// <returns><c>true</c> if the export succeeded; otherwise <c>false</c>.</returns>
    public bool ExportToPng(string filePath) => ExportBackBufferToPng(filePath, _backBufferTexture);
    #endregion

    #region Data Collection Attachment & GPU Upload
    /// <summary>
    /// Detaches event handlers from any previous <see cref="ChartCommandRouter"/> and attaches
    /// handlers to the new router so toolbar/menu commands drive this chart's navigation and export actions.
    /// </summary>
    /// <param name="router">The new command router, or <c>null</c> to disconnect.</param>
    private void AttachRouter(ChartCommandRouter? router)
    {
        // Unsubscribe from the old router first to avoid memory leaks and duplicate callbacks.
        if (_attachedRouter is not null)
        {
            _attachedRouter.ZoomInRequested -= ZoomIn;
            _attachedRouter.ZoomOutRequested -= ZoomOut;
            _attachedRouter.ResetViewRequested -= ResetView;
            _attachedRouter.PanLeftRequested -= PanLeft;
            _attachedRouter.PanRightRequested -= PanRight;
            _attachedRouter.PanUpRequested -= PanUp;
            _attachedRouter.PanDownRequested -= PanDown;
            _attachedRouter.FitYToVisibleRequested -= FitYToVisible;
            _attachedRouter.UndoZoomRequested -= UndoZoom;
            _attachedRouter.RedoZoomRequested -= RedoZoom;
            _attachedRouter.ClearMeasurementsRequested -= ClearMeasurement;
            _attachedRouter.ClearAnnotationsRequested -= ClearAnnotations;
            _attachedRouter.AddReferenceLineRequested -= AddReferenceLine;
            _attachedRouter.ClearReferenceLinesRequested -= ClearReferenceLines;
            _attachedRouter.AddAnnotationRequested -= AddAnnotation;
            _attachedRouter.ExportPngRequested -= OnExportPngRequested;
            _attachedRouter.ExportPngWithResultRequested -= ExportToPng;
        }

        _attachedRouter = router;
        // Subscribe to all navigation, measurement, overlay, and export requests on the new router.
        if (_attachedRouter is not null)
        {
            _attachedRouter.ZoomInRequested += ZoomIn;
            _attachedRouter.ZoomOutRequested += ZoomOut;
            _attachedRouter.ResetViewRequested += ResetView;
            _attachedRouter.PanLeftRequested += PanLeft;
            _attachedRouter.PanRightRequested += PanRight;
            _attachedRouter.PanUpRequested += PanUp;
            _attachedRouter.PanDownRequested += PanDown;
            _attachedRouter.FitYToVisibleRequested += FitYToVisible;
            _attachedRouter.UndoZoomRequested += UndoZoom;
            _attachedRouter.RedoZoomRequested += RedoZoom;
            _attachedRouter.ClearMeasurementsRequested += ClearMeasurement;
            _attachedRouter.ClearAnnotationsRequested += ClearAnnotations;
            _attachedRouter.AddReferenceLineRequested += AddReferenceLine;
            _attachedRouter.ClearReferenceLinesRequested += ClearReferenceLines;
            _attachedRouter.AddAnnotationRequested += AddAnnotation;
            _attachedRouter.ExportPngRequested += OnExportPngRequested;
            _attachedRouter.ExportPngWithResultRequested += ExportToPng;
        }
    }

    /// <summary>
    /// Adapter method matching <see cref="Action{T}"/> (&lt;string&gt;) for <see cref="ChartCommandRouter.ExportPngRequested"/>,
    /// discarding the <c>bool</c> return value of <see cref="ExportToPng"/>.
    /// </summary>
    /// <param name="path">Target PNG file path.</param>
    private void OnExportPngRequested(string path) => ExportToPng(path);

    /// <summary>
    /// Subscribes to a new <see cref="ObservableCollection{T}"/> of <see cref="ChartItem"/> points,
    /// supporting both <see cref="BatchObservableCollection{T}"/> (fast batched notifications)
    /// and standard WPF <see cref="ObservableCollection{T}"/>.
    /// </summary>
    /// <param name="newCollection">The new item collection to observe, or <c>null</c> to clear.</param>
    private void AttachCollection(ObservableCollection<ChartItem>? newCollection)
    {
        // Unhook any previously bound collection before switching.
        DetachCollection();
        _chartLabelSet.Clear();

        if (newCollection is not null)
        {
            _subscribedCollection = newCollection;
            // Prefer BatchChanged when available so bulk appends trigger one event instead of thousands.
            if (newCollection is BatchObservableCollection<ChartItem> batch)
                batch.BatchChanged += OnBatchCollectionChanged;
            else
                newCollection.CollectionChanged += OnCollectionChanged;

            // Record every existing series label (SenderID), defaulting null to empty string via ??.
            for (int i = 0; i < newCollection.Count; i++)
                _chartLabelSet.Add(newCollection[i].SenderID ?? string.Empty);
        }

        // Reset hover state, incremental queue, and bounds so the new data uploads completely.
        _hoveredHit = null;
        _pendingChartAppends.Clear();
        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    /// <summary>
    /// Unsubscribes change notifications from the currently attached <see cref="ChartItem"/> collection.
    /// </summary>
    private void DetachCollection()
    {
        // Nothing to detach if no collection is currently subscribed.
        if (_subscribedCollection is null)
            return;

        // Match the exact event type we subscribed to in AttachCollection.
        if (_subscribedCollection is BatchObservableCollection<ChartItem> batch)
            batch.BatchChanged -= OnBatchCollectionChanged;
        else
            _subscribedCollection.CollectionChanged -= OnCollectionChanged;

        _subscribedCollection = null;
    }

    /// <summary>
    /// Subscribes to a new collection of typed <see cref="ChartSeries"/> objects and listens to
    /// each individual series' <see cref="ChartSeries.DataChanged"/> event.
    /// </summary>
    /// <param name="newSeries">The new series collection, or <c>null</c> to detach.</param>
    private void AttachSeriesCollection(ObservableCollection<ChartSeries>? newSeries)
    {
        // Cleanly unhook all handlers from any prior series collection first.
        DetachSeriesCollection();
        if (newSeries is not null)
        {
            _subscribedSeriesCollection = newSeries;
            newSeries.CollectionChanged += OnSeriesCollectionChangedEvent;
            // Listen to point appends and style changes on each initial series.
            for (int i = 0; i < newSeries.Count; i++)
                newSeries[i].DataChanged += OnIndividualSeriesChanged;
        }

        // Invalidate cached bounds and force a full GPU re-upload on the next frame.
        _hoveredHit = null;
        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    /// <summary>
    /// Unsubscribes collection and per-series <c>DataChanged</c> listeners from the current <see cref="SeriesCollection"/>.
    /// </summary>
    private void DetachSeriesCollection()
    {
        if (_subscribedSeriesCollection is null)
            return;

        _subscribedSeriesCollection.CollectionChanged -= OnSeriesCollectionChangedEvent;
        for (int i = 0; i < _subscribedSeriesCollection.Count; i++)
            _subscribedSeriesCollection[i].DataChanged -= OnIndividualSeriesChanged;

        _subscribedSeriesCollection = null;
    }

    /// <summary>
    /// Handles series being added, removed, or replaced inside <see cref="SeriesCollection"/>.
    /// <see cref="NotifyCollectionChangedEventArgs"/> describes which items entered (<c>NewItems</c>)
    /// or left (<c>OldItems</c>) the collection.
    /// </summary>
    /// <param name="sender">The source collection.</param>
    /// <param name="e">Details of the collection modification.</param>
    private void OnSeriesCollectionChangedEvent(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Unsubscribe from any removed series so they can be garbage collected.
        if (e.OldItems is not null)
        {
            foreach (ChartSeries s in e.OldItems)
                s.DataChanged -= OnIndividualSeriesChanged;
        }
        // Subscribe to any newly inserted series.
        if (e.NewItems is not null)
        {
            foreach (ChartSeries s in e.NewItems)
                s.DataChanged += OnIndividualSeriesChanged;
        }

        // Rebuild GPU buffers and bounds since the set of series changed.
        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    /// <summary>
    /// Handles data or visual style changes on a single <see cref="ChartSeries"/>.
    /// When points are strictly appended and do not shift the X origin, uploads only the new slice
    /// directly to the existing GPU buffer for maximum streaming speed.
    /// </summary>
    /// <param name="sender">The <see cref="ChartSeries"/> that changed.</param>
    /// <param name="e">Describes whether style changed, points appended, or data reset.</param>
    private void OnIndividualSeriesChanged(object? sender, ChartSeriesChangedEventArgs e)
    {
        // Fast path 1: only visual properties (color, thickness, visibility) changed—no GPU data upload needed.
        if (e.Kind == ChartSeriesChangeKind.StyleChanged)
        {
            _sceneDirty = true;
            _overlayDirty = true;
            return;
        }

        // Fast path 2: points were appended contiguously onto an already-uploaded series buffer.
        if (e.Kind == ChartSeriesChangeKind.Appended && sender is ChartSeries series
            && !_chartDataNeedsFullUpload && _hasCachedBounds && _device is not null && _context is not null
            && _seriesGpuData.TryGetValue(series.Key, out var gpuBuf)
            && e.StartIndex == gpuBuf.Count)
        {
            // Grab zero-copy ReadOnlySpan views of only the newly appended X, Y, and optional YLow values.
            var xs = series.XSpan.Slice(e.StartIndex, e.Count);
            var ys = series.YSpan.Slice(e.StartIndex, e.Count);
            var yLows = series.HasLowValues ? series.YLowSpan.Slice(e.StartIndex, e.Count) : ReadOnlySpan<float>.Empty;

            bool needsOriginShift = false;
            Vector2 min = _cachedDataMin;
            Vector2 max = _cachedDataMax;
            // Expand cached min/max bounds and verify no new X coordinate falls earlier than _chartXOrigin.
            for (int i = 0; i < xs.Length; i++)
            {
                if (xs[i] < _chartXOrigin)
                {
                    // An X smaller than _chartXOrigin invalidates existing relative float offsets; fall back to full upload.
                    needsOriginShift = true;
                    break;
                }
                float rx = (float)(xs[i] - _chartXOrigin);
                float y = ys[i];
                if (rx < min.X) min.X = rx;
                if (rx > max.X) max.X = rx;
                if (y < min.Y) min.Y = y;
                if (y > max.Y) max.Y = y;
                if (!yLows.IsEmpty)
                {
                    float yl = yLows[i];
                    if (yl < min.Y) min.Y = yl;
                    if (yl > max.Y) max.Y = yl;
                }
            }

            if (!needsOriginShift)
            {
                // Append only the new slice to the GPU buffer and update bounds without rebuilding everything.
                gpuBuf.AppendSpans(_device, _context, xs, ys, yLows, _chartXOrigin);
                // Prevent degenerate zero-width or zero-height bounding boxes.
                if (min.X == max.X) max.X = min.X + 1f;
                if (min.Y == max.Y) max.Y = min.Y + 1f;
                _cachedDataMin = min;
                _cachedDataMax = max;
                _sceneDirty = true;
                _overlayDirty = true;
                return;
            }
        }

        // Fallback path: data was cleared, inserted mid-stream, or shifted the X origin—schedule a full re-upload.
        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    /// <summary>
    /// Handles batched change events from a <see cref="BatchObservableCollection{T}"/> (&lt;ChartItem&gt;).
    /// </summary>
    /// <param name="sender">The source batch collection.</param>
    /// <param name="e">Batch change details (Appended vs. Reset).</param>
    private void OnBatchCollectionChanged(object? sender, BatchCollectionChangedEventArgs<ChartItem> e)
    {
        // Route pure appends to the incremental append queue; anything else triggers a full reset.
        if (e.Kind == BatchCollectionChangeKind.Appended && e.AddedItems.Count > 0)
            HandleItemsAppended(e.AddedItems);
        else
            HandleCollectionReset();
    }

    /// <summary>
    /// Handles standard WPF <see cref="ObservableCollection{T}.CollectionChanged"/> events for <see cref="ChartItemCollection"/>.
    /// </summary>
    /// <param name="sender">The source collection.</param>
    /// <param name="e">Standard <see cref="NotifyCollectionChangedEventArgs"/> describing Add/Remove/Reset.</param>
    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Convert Add notifications into an incremental append batch; Remove/Replace/Reset force a full rebuild.
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null && e.NewItems.Count > 0)
        {
            var added = new List<ChartItem>(e.NewItems.Count);
            foreach (ChartItem item in e.NewItems)
                added.Add(item);
            HandleItemsAppended(added);
        }
        else
        {
            HandleCollectionReset();
        }
    }

    /// <summary>
    /// Queues newly appended <see cref="ChartItem"/> entries per series for incremental GPU upload,
    /// or escalates to a full upload if bounds are not yet initialized or an X value precedes <see cref="_chartXOrigin"/>.
    /// </summary>
    /// <param name="addedItems">Read-only list of newly appended items.</param>
    private void HandleItemsAppended(IReadOnlyList<ChartItem> addedItems)
    {
        // Mark chart geometry, scene, and overlay dirty so the next frame picks up the new data.
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;

        for (int i = 0; i < addedItems.Count; i++)
        {
            ChartItem item = addedItems[i];
            string senderId = item.SenderID ?? string.Empty;
            _chartLabelSet.Add(senderId);

            // If we have no baseline origin yet or an item arrives with an earlier X, a full upload is required.
            if (!_hasCachedBounds || item.XValue < _chartXOrigin)
            {
                _chartDataNeedsFullUpload = true;
                _hasCachedBounds = false;
                _pendingChartAppends.Clear();
            }

            // Otherwise stage the item under its series key for incremental GPU appending.
            if (!_chartDataNeedsFullUpload)
            {
                if (!_pendingChartAppends.TryGetValue(senderId, out var pending))
                {
                    pending = new List<ChartItem>();
                    _pendingChartAppends.Add(senderId, pending);
                }
                pending.Add(item);
            }
        }
    }

    /// <summary>
    /// Resets cached labels, hover hits, pending appends, and bounds after a collection clear, remove, or replace.
    /// </summary>
    private void HandleCollectionReset()
    {
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
        _chartLabelSet.Clear();
        _hoveredHit = null;
        _pendingChartAppends.Clear();
        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
    }

    /// <summary>
    /// Returns <c>true</c> if the specified series should be skipped during rendering and hit-testing
    /// because it was hidden via legend click, <see cref="ChartSeries.IsVisible"/>, or <see cref="HiddenSeriesKeys"/>.
    /// </summary>
    /// <param name="seriesKey">The unique series key to check.</param>
    /// <returns><c>true</c> if hidden; otherwise <c>false</c>.</returns>
    protected bool IsSeriesHidden(string seriesKey)
    {
        // 1. Check interactive legend toggle state.
        if (_interactiveHiddenSeries.Contains(seriesKey))
            return true;

        // 2. Check the series model's own IsVisible flag (using pattern matching { IsVisible: false }).
        if (_seriesGpuData.TryGetValue(seriesKey, out var gpu) && gpu.BoundSeries is { IsVisible: false })
            return true;

        // 3. Check external ViewModel filter set if provided.
        var hidden = HiddenSeriesKeys;
        return hidden is not null && hidden.Count > 0 && hidden.Contains(seriesKey);
    }

    /// <summary>
    /// Synchronizes CPU-side data changes and grid layout changes into Direct3D GPU buffers
    /// before drawing a frame.
    /// </summary>
    private void EnsureGpuBuffers()
    {
        // Upload full or incremental series data when _chartDirty is set.
        if (_chartDirty)
        {
            if (_chartDataNeedsFullUpload)
            {
                UploadAllSeriesToGpu();
                _chartDataNeedsFullUpload = false;
                _pendingChartAppends.Clear();
            }
            else if (_pendingChartAppends.Count > 0)
            {
                UploadChartItemAppends();
                _pendingChartAppends.Clear();
            }
            _chartDirty = false;
            _sceneDirty = true;
        }
        // Rebuild background grid vertex buffer if plot layout or padding changed.
        if (_gridDirty)
        {
            UploadGridToVb();
            _gridDirty = false;
            _sceneDirty = true;
        }
    }

    /// <summary>
    /// Disposes all existing GPU series buffers and performs a full rebuild and upload from either
    /// <see cref="SeriesCollection"/> (preferred when populated) or <see cref="ChartItemCollection"/>.
    /// </summary>
    private void UploadAllSeriesToGpu()
    {
        // Guard against running before Direct3D device/context initialization completes.
        if (_context is null || _device is null)
            return;

        // Release GPU memory held by all previous series buffers.
        foreach (var series in _seriesGpuData.Values)
            series.Dispose();
        _seriesGpuData.Clear();
        _seriesDrawOrder.Clear();

        // If typed ChartSeries are bound, upload them via the dedicated multi-series path.
        var seriesCol = SeriesCollection;
        if (seriesCol is not null && seriesCol.Count > 0)
        {
            UploadSeriesCollectionToGpu(seriesCol);
            return;
        }

        // Otherwise inspect the flat ChartItemCollection; if empty, reset origin and default [0..1] bounds.
        var collection = ChartItemCollection;
        if (collection is null || collection.Count == 0)
        {
            double prevOrigin = _chartXOrigin;
            _chartXOrigin = 0d;
            OnChartXOriginChanged(prevOrigin, 0d);
            _cachedDataMin = Vector2.Zero;
            _cachedDataMax = Vector2.One;
            _hasCachedBounds = true;
            return;
        }

        // Track global min/max across all items so we can establish _chartXOrigin and bounds in one pass.
        double minAbsX = double.MaxValue;
        double maxAbsX = double.MinValue;
        float minY = float.MaxValue;
        float maxY = float.MinValue;

        // Clear any leftover scratch lists while keeping their allocated capacities.
        foreach (var list in _groupingScratch.Values)
            list.Clear();

        // Scan every ChartItem to compute bounds and bucket items by their SenderID series key.
        for (int i = 0; i < collection.Count; i++)
        {
            ChartItem item = collection[i];
            if (item.XValue < minAbsX) minAbsX = item.XValue;
            if (item.XValue > maxAbsX) maxAbsX = item.XValue;
            if (item.YValue < minY) minY = item.YValue;
            if (item.YValue > maxY) maxY = item.YValue;

            string senderId = item.SenderID ?? string.Empty;
            if (!_groupingScratch.TryGetValue(senderId, out var groupList))
            {
                groupList = new List<ChartItem>();
                _groupingScratch.Add(senderId, groupList);
            }
            groupList.Add(item);
        }

        // Shift _chartXOrigin to the minimum X so GPU 32-bit floats stay near zero with maximum precision.
        double oldOrigin = _chartXOrigin;
        _chartXOrigin = minAbsX;
        OnChartXOriginChanged(oldOrigin, _chartXOrigin);

        // Compute relative bounds, guarding against zero-width/zero-height spans.
        float relMaxX = (float)(maxAbsX - _chartXOrigin);
        _cachedDataMin = new Vector2(0f, minY);
        _cachedDataMax = new Vector2(relMaxX == 0f ? 1f : relMaxX, minY == maxY ? minY + 1f : maxY);
        _hasCachedBounds = true;

        // Upload each grouped series into its own GPU buffer and record draw order.
        foreach (var (senderId, items) in _groupingScratch)
        {
            if (items.Count == 0)
                continue;

            var gpuData = SeriesGpuBuffer.CreateFromItems(_device, _context, items, _chartXOrigin);
            _seriesGpuData.Add(senderId, gpuData);
            _seriesDrawOrder.Add(senderId);
            items.Clear();
        }
    }

    /// <summary>
    /// Computes combined bounds across all <see cref="ChartSeries"/> in <paramref name="seriesCol"/>,
    /// sets <see cref="_chartXOrigin"/>, and uploads each non-empty series to a <see cref="SeriesGpuBuffer"/>.
    /// </summary>
    /// <param name="seriesCol">The typed series collection to upload.</param>
    private void UploadSeriesCollectionToGpu(ObservableCollection<ChartSeries> seriesCol)
    {
        double minAbsX = double.MaxValue;
        double maxAbsX = double.MinValue;
        float minY = float.MaxValue;
        float maxY = float.MinValue;
        bool anyPoints = false;

        // First pass: scan all series spans (including optional RangeBand YLow values) for min/max bounds.
        for (int s = 0; s < seriesCol.Count; s++)
        {
            ChartSeries series = seriesCol[s];
            var xs = series.XSpan;
            var ys = series.YSpan;
            var yLows = series.YLowSpan;
            for (int i = 0; i < xs.Length; i++)
            {
                anyPoints = true;
                double x = xs[i];
                float y = ys[i];
                if (x < minAbsX) minAbsX = x;
                if (x > maxAbsX) maxAbsX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
                if (!yLows.IsEmpty)
                {
                    float yl = yLows[i];
                    if (yl < minY) minY = yl;
                    if (yl > maxY) maxY = yl;
                }
            }
        }

        // If every series is empty, reset origin and use default [0..1] placeholder bounds.
        if (!anyPoints)
        {
            double prevOrigin = _chartXOrigin;
            _chartXOrigin = 0d;
            OnChartXOriginChanged(prevOrigin, 0d);
            _cachedDataMin = Vector2.Zero;
            _cachedDataMax = Vector2.One;
            _hasCachedBounds = true;
            return;
        }

        // Anchor _chartXOrigin to minAbsX and shift any existing zoom center accordingly.
        double oldOrigin = _chartXOrigin;
        _chartXOrigin = minAbsX;
        OnChartXOriginChanged(oldOrigin, _chartXOrigin);

        float relMaxX = (float)(maxAbsX - _chartXOrigin);
        _cachedDataMin = new Vector2(0f, minY);
        _cachedDataMax = new Vector2(relMaxX == 0f ? 1f : relMaxX, minY == maxY ? minY + 1f : maxY);
        _hasCachedBounds = true;

        // Second pass: create GPU buffers for each non-empty series and guarantee unique dictionary keys.
        for (int s = 0; s < seriesCol.Count; s++)
        {
            ChartSeries series = seriesCol[s];
            if (series.Count == 0)
                continue;

            var gpuData = SeriesGpuBuffer.CreateFromSeries(_device!, _context!, series, _chartXOrigin);
            string key = string.IsNullOrEmpty(series.Key) ? $"Series {s + 1}" : series.Key;
            if (_seriesGpuData.ContainsKey(key))
                key = $"{key}#{s}";
            _seriesGpuData.Add(key, gpuData);
            _seriesDrawOrder.Add(key);
        }
    }

    /// <summary>
    /// Incrementally uploads queued <see cref="_pendingChartAppends"/> items into existing GPU buffers
    /// (or creates new buffers for brand-new series keys) without re-uploading earlier points.
    /// </summary>
    private void UploadChartItemAppends()
    {
        if (_context is null || _device is null)
            return;

        Vector2 min = _cachedDataMin;
        Vector2 max = _cachedDataMax;

        // Process each series that received newly appended items.
        foreach (var (senderId, appendedItems) in _pendingChartAppends)
        {
            // Expand the cached relative bounds to cover the new items.
            for (int i = 0; i < appendedItems.Count; i++)
            {
                ChartItem item = appendedItems[i];
                float rx = (float)(item.XValue - _chartXOrigin);
                float y = item.YValue;
                if (rx < min.X) min.X = rx;
                if (rx > max.X) max.X = rx;
                if (y < min.Y) min.Y = y;
                if (y > max.Y) max.Y = y;
            }

            // Create a GPU buffer if this is a newly seen series; otherwise append to its existing buffer.
            if (!_seriesGpuData.TryGetValue(senderId, out var series))
            {
                var gpuData = SeriesGpuBuffer.CreateFromItems(_device, _context, appendedItems, _chartXOrigin);
                _seriesGpuData.Add(senderId, gpuData);
                _seriesDrawOrder.Add(senderId);
            }
            else
            {
                series.AppendItems(_device, _context, appendedItems, _chartXOrigin);
            }
        }

        // Prevent zero-span bounds when all points share identical X or Y values.
        if (min.X == max.X) max.X = min.X + 1f;
        if (min.Y == max.Y) max.Y = min.Y + 1f;
        _cachedDataMin = min;
        _cachedDataMax = max;
        _hasCachedBounds = true;
    }

    /// <summary>
    /// Adjusts stored relative zoom center coordinates whenever <see cref="_chartXOrigin"/> moves
    /// so the user's current zoomed view stays locked on the same absolute X location.
    /// </summary>
    /// <param name="oldOrigin">Previous X origin value.</param>
    /// <param name="newOrigin">New X origin value.</param>
    protected virtual void OnChartXOriginChanged(double oldOrigin, double newOrigin)
    {
        // Compute how far the origin shifted and offset both current and animated target zoom centers.
        double shift = oldOrigin - newOrigin;
        if (_zoomCenter is Vector2 center)
            _zoomCenter = new Vector2((float)(center.X + shift), center.Y);
        if (_targetZoomCenter is Vector2 targetCenter)
            _targetZoomCenter = new Vector2((float)(targetCenter.X + shift), targetCenter.Y);
    }

    /// <summary>
    /// Outputs the cached relative data bounding box (<paramref name="min"/> to <paramref name="max"/>),
    /// or default <c>(0,0)..(1,1)</c> bounds if no data has been uploaded yet.
    /// </summary>
    /// <param name="min">Receives the minimum relative (X, Y) data coordinates.</param>
    /// <param name="max">Receives the maximum relative (X, Y) data coordinates.</param>
    protected void GetDataBounds(out Vector2 min, out Vector2 max)
    {
        // Return cached bounds when available; otherwise fall back to safe unit bounds.
        if (_hasCachedBounds)
        {
            min = _cachedDataMin;
            max = _cachedDataMax;
            return;
        }

        min = Vector2.Zero;
        max = Vector2.One;
    }

    /// <summary>
    /// Returns the effective clamped zoom center in relative data coordinates,
    /// defaulting to the data midpoint when <see cref="_zoomCenter"/> is <c>null</c>.
    /// </summary>
    /// <param name="dataMin">Minimum relative data corner.</param>
    /// <param name="dataMax">Maximum relative data corner.</param>
    /// <returns>Clamped center coordinate inside the data bounds.</returns>
    protected virtual Vector2 GetZoomCenter(Vector2 dataMin, Vector2 dataMax)
    {
        // If no custom center is set (e.g., at 1x zoom), return the exact midpoint of the dataset.
        if (_zoomCenter is not Vector2 center)
            return (dataMin + dataMax) * 0.5f;

        return ClampZoomCenter(center, dataMin, dataMax, _zoomX, _zoomY);
    }

    /// <summary>
    /// Clamps a candidate viewport center so the visible zoomed rectangle never pans past the edges of the data bounds.
    /// </summary>
    /// <param name="center">Desired center point in relative data coordinates.</param>
    /// <param name="dataMin">Minimum relative data corner.</param>
    /// <param name="dataMax">Maximum relative data corner.</param>
    /// <param name="zoomX">Horizontal zoom factor (&gt;= 1).</param>
    /// <param name="zoomY">Vertical zoom factor (&gt;= 1).</param>
    /// <returns>The clamped center <see cref="Vector2"/>.</returns>
    private static Vector2 ClampZoomCenter(Vector2 center, Vector2 dataMin, Vector2 dataMax, float zoomX, float zoomY)
    {
        // Compute half the visible width and height at the given zoom levels.
        float halfX = (dataMax.X - dataMin.X) * (0.5f / zoomX);
        float halfY = (dataMax.Y - dataMin.Y) * (0.5f / zoomY);
        // Restrict center so [center - half, center + half] stays within [dataMin, dataMax].
        return new Vector2(
            Math.Clamp(center.X, dataMin.X + halfX, dataMax.X - halfX),
            Math.Clamp(center.Y, dataMin.Y + halfY, dataMax.Y - halfY));
    }

    /// <summary>
    /// Calculates the currently visible data window (<paramref name="viewMin"/> to <paramref name="viewMax"/>)
    /// from the full data bounds and current zoom/pan state.
    /// </summary>
    /// <param name="dataMin">Minimum relative data corner.</param>
    /// <param name="dataMax">Maximum relative data corner.</param>
    /// <param name="viewMin">Receives the bottom-left visible data corner.</param>
    /// <param name="viewMax">Receives the top-right visible data corner.</param>
    protected void GetViewBounds(Vector2 dataMin, Vector2 dataMax, out Vector2 viewMin, out Vector2 viewMax)
    {
        // Start from the clamped viewport center and expand outward by half the zoomed span.
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        float halfX = (dataMax.X - dataMin.X) * (0.5f / _zoomX);
        float halfY = (dataMax.Y - dataMin.Y) * (0.5f / _zoomY);
        viewMin = new Vector2(center.X - halfX, center.Y - halfY);
        viewMax = new Vector2(center.X + halfX, center.Y + halfY);
    }
    #endregion

    /// <summary>
    /// Overrides <see cref="D3DHost.DestroyWindowCore"/> to detach the render loop before the Win32 child window is destroyed.
    /// </summary>
    /// <param name="hwnd">Native handle wrapper for the child HWND being torn down.</param>
    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        // Stop WPF frame callbacks before destroying the native window handle.
        DetachRenderLoop();
        base.DestroyWindowCore(hwnd);
    }

    /// <summary>
    /// Releases managed subscriptions, command router hooks, sync-bus registration, and IPC shared memory
    /// when the control is disposed.
    /// </summary>
    /// <param name="disposing"><c>true</c> when called deterministically from <c>Dispose()</c>; <c>false</c> from finalizer.</param>
    protected override void Dispose(bool disposing)
    {
        // Only touch managed references during deterministic disposal.
        if (disposing)
        {
            DetachRenderLoop();
            RenderResource.Instance.ThemeChanged -= HandleThemeChanged;
            DetachCollection();
            DetachSeriesCollection();
            AttachRouter(null);
            UpdateSyncGroupRegistration(null);
            _sharedChartDataReader?.Dispose();
            _sharedChartDataReader = null;
        }

        base.Dispose(disposing);
    }
}
