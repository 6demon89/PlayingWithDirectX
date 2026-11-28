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
/// </summary>
public partial class D3DChartHost : D3DHost, IChartViewportSyncTarget
{
    private const int VertexStrideBytes = sizeof(float) * 2;
    private const float MaxZoomLevel = 10_000f;
    private const int MaxZoomHistory = 64;

    private static readonly BitmapProperties1 TargetBitmapProperties = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
        dpiX: 96,
        dpiY: 96,
        BitmapOptions.Target | BitmapOptions.CannotDraw);

    private readonly ScreenPixelMath _screenPixelMath = new();
    private readonly Dictionary<string, SeriesGpuBuffer> _seriesGpuData = new(StringComparer.Ordinal);
    private readonly List<string> _seriesDrawOrder = new();
    private readonly Dictionary<string, List<ChartItem>> _pendingChartAppends = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ChartItem>> _groupingScratch = new(StringComparer.Ordinal);
    private readonly HashSet<string> _chartLabelSet = new(StringComparer.Ordinal);
    private readonly HashSet<string> _interactiveHiddenSeries = new(StringComparer.Ordinal);
    private readonly List<ChartReferenceLine> _referenceLines = new();
    private readonly List<ChartAnnotation> _annotations = new();
    private readonly List<ChartPointHit> _activeSliceHits = new();
    private readonly List<(string Key, RawRectF Bounds)> _legendHitRects = new();

    private readonly Stack<ChartViewportState> _zoomUndoStack = new();
    private readonly Stack<ChartViewportState> _zoomRedoStack = new();

    private readonly ID3D11Buffer[] _singleVertexBuffer = new ID3D11Buffer[1];
    private readonly uint[] _singleStride = [VertexStrideBytes];
    private readonly uint[] _singleOffset = [0u];
    private readonly ID3D11Buffer[] _singleConstBuffer = new ID3D11Buffer[1];
    private readonly ID3D11ShaderResourceView[] _singleSrv = new ID3D11ShaderResourceView[1];
    private readonly ID3D11ShaderResourceView[] _dualSrvs = new ID3D11ShaderResourceView[2];
    private readonly Vortice.Mathematics.Viewport[] _singleViewport = new Vortice.Mathematics.Viewport[1];
    private readonly RawRect[] _singleScissorRect = new RawRect[1];

    private bool _chartDataNeedsFullUpload = true;
    private bool _hasCachedBounds;
    private Vector2 _cachedDataMin = Vector2.Zero;
    private Vector2 _cachedDataMax = Vector2.One;
    protected double _chartXOrigin;

    private ObservableCollection<ChartItem>? _subscribedCollection;
    private ObservableCollection<ChartSeries>? _subscribedSeriesCollection;
    private ChartCommandRouter? _attachedRouter;
    private SharedChartDataReader? _sharedChartDataReader;
    private string? _registeredSyncGroup;
    private bool _isApplyingSyncedViewport;
    private bool _renderLoopAttached;

    private Thickness _chartPadding = new(72, 18, 22, 38);
    private readonly int _gridLines = 10;

    // Viewport state + optional smooth interpolation targets
    private float _zoomX = 1.0f;
    private float _zoomY = 1.0f;
    private Vector2? _zoomCenter;

    private float _targetZoomX = 1.0f;
    private float _targetZoomY = 1.0f;
    private Vector2? _targetZoomCenter;
    private bool _isAnimatingViewport;

    // Performance telemetry
    private readonly Stopwatch _frameTimer = Stopwatch.StartNew();
    private readonly Stopwatch _fpsWindowTimer = Stopwatch.StartNew();
    private int _fpsFrameCount;
    public double CurrentFps { get; private set; }
    public double LastFrameTimeMs { get; private set; }
    public int LastRenderedPointCount { get; private set; }

    #region Public Events
    public event EventHandler<ChartPointEventArgs>? PointClicked;
    public event EventHandler<ChartPointHit?>? PointHovered;
    public event EventHandler<ChartViewportChangedEventArgs>? ViewportChanged;
    public event EventHandler<ChartMeasurement?>? MeasurementChanged;
    #endregion

    #region DependencyProperties
    public ObservableCollection<ChartItem>? ChartItemCollection
    {
        get => (ObservableCollection<ChartItem>?)GetValue(ChartItemCollectionProperty);
        set => SetValue(ChartItemCollectionProperty, value);
    }

    public static readonly DependencyProperty ChartItemCollectionProperty =
        DependencyProperty.Register(
            nameof(ChartItemCollection),
            typeof(ObservableCollection<ChartItem>),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnChartItemsChanged));

    public ObservableCollection<ChartSeries>? SeriesCollection
    {
        get => (ObservableCollection<ChartSeries>?)GetValue(SeriesCollectionProperty);
        set => SetValue(SeriesCollectionProperty, value);
    }

    public static readonly DependencyProperty SeriesCollectionProperty =
        DependencyProperty.Register(
            nameof(SeriesCollection),
            typeof(ObservableCollection<ChartSeries>),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSeriesCollectionChanged));

    public ChartSeriesType ChartType
    {
        get => (ChartSeriesType)GetValue(ChartTypeProperty);
        set => SetValue(ChartTypeProperty, value);
    }

    public static readonly DependencyProperty ChartTypeProperty =
        DependencyProperty.Register(
            nameof(ChartType),
            typeof(ChartSeriesType),
            typeof(D3DChartHost),
            new PropertyMetadata(ChartSeriesType.Line, OnSceneOptionChanged));

    public float LineThickness
    {
        get => (float)GetValue(LineThicknessProperty);
        set => SetValue(LineThicknessProperty, value);
    }

    public static readonly DependencyProperty LineThicknessProperty =
        DependencyProperty.Register(
            nameof(LineThickness),
            typeof(float),
            typeof(D3DChartHost),
            new PropertyMetadata(2f, OnSceneOptionChanged),
            value => value is float thickness && float.IsFinite(thickness) && thickness > 0f && thickness <= 64f);

    public LineStyle LineStyle
    {
        get => (LineStyle)GetValue(LineStyleProperty);
        set => SetValue(LineStyleProperty, value);
    }

    public static readonly DependencyProperty LineStyleProperty =
        DependencyProperty.Register(
            nameof(LineStyle),
            typeof(LineStyle),
            typeof(D3DChartHost),
            new PropertyMetadata(LineStyle.Solid, OnSceneOptionChanged));

    public MarkerShape MarkerShape
    {
        get => (MarkerShape)GetValue(MarkerShapeProperty);
        set => SetValue(MarkerShapeProperty, value);
    }

    public static readonly DependencyProperty MarkerShapeProperty =
        DependencyProperty.Register(
            nameof(MarkerShape),
            typeof(MarkerShape),
            typeof(D3DChartHost),
            new PropertyMetadata(MarkerShape.Circle, OnSceneOptionChanged));

    public float MarkerSize
    {
        get => (float)GetValue(MarkerSizeProperty);
        set => SetValue(MarkerSizeProperty, value);
    }

    public static readonly DependencyProperty MarkerSizeProperty =
        DependencyProperty.Register(
            nameof(MarkerSize),
            typeof(float),
            typeof(D3DChartHost),
            new PropertyMetadata(4.5f, OnSceneOptionChanged));

    public float FillOpacity
    {
        get => (float)GetValue(FillOpacityProperty);
        set => SetValue(FillOpacityProperty, value);
    }

    public static readonly DependencyProperty FillOpacityProperty =
        DependencyProperty.Register(
            nameof(FillOpacity),
            typeof(float),
            typeof(D3DChartHost),
            new PropertyMetadata(0.38f, OnSceneOptionChanged));

    public float BarWidthFraction
    {
        get => (float)GetValue(BarWidthFractionProperty);
        set => SetValue(BarWidthFractionProperty, value);
    }

    public static readonly DependencyProperty BarWidthFractionProperty =
        DependencyProperty.Register(
            nameof(BarWidthFraction),
            typeof(float),
            typeof(D3DChartHost),
            new PropertyMetadata(0.72f, OnSceneOptionChanged));

    public float? BaselineY
    {
        get => (float?)GetValue(BaselineYProperty);
        set => SetValue(BaselineYProperty, value);
    }

    public static readonly DependencyProperty BaselineYProperty =
        DependencyProperty.Register(
            nameof(BaselineY),
            typeof(float?),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSceneOptionChanged));

    public string? SharedMemoryName
    {
        get => (string?)GetValue(SharedMemoryNameProperty);
        set => SetValue(SharedMemoryNameProperty, value);
    }

    public static readonly DependencyProperty SharedMemoryNameProperty =
        DependencyProperty.Register(
            nameof(SharedMemoryName),
            typeof(string),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSharedMemoryNameChanged));

    public bool RenderIndependantlyFromDataFlow
    {
        get => (bool)GetValue(RenderIndependantlyFromDataFlowProperty);
        set => SetValue(RenderIndependantlyFromDataFlowProperty, value);
    }

    public static readonly DependencyProperty RenderIndependantlyFromDataFlowProperty =
        DependencyProperty.Register(
            nameof(RenderIndependantlyFromDataFlow),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, (o, e) =>
            {
                if (o is D3DChartHost host)
                {
                    host._ignoreDirty = (bool)e.NewValue;
                    host._overlayDirty = true;
                }
            }));

    public IAxisPreprocessor? XValueDisplayFormat
    {
        get => (IAxisPreprocessor?)GetValue(XValueDisplayFormatProperty);
        set => SetValue(XValueDisplayFormatProperty, value);
    }

    public static readonly DependencyProperty XValueDisplayFormatProperty =
        DependencyProperty.Register(
            nameof(XValueDisplayFormat),
            typeof(IAxisPreprocessor),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnOverlayOptionChanged));

    public IAxisPreprocessor? YValueDisplayFormat
    {
        get => (IAxisPreprocessor?)GetValue(YValueDisplayFormatProperty);
        set => SetValue(YValueDisplayFormatProperty, value);
    }

    public static readonly DependencyProperty YValueDisplayFormatProperty =
        DependencyProperty.Register(
            nameof(YValueDisplayFormat),
            typeof(IAxisPreprocessor),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnOverlayOptionChanged));

    public bool ShowGrid
    {
        get => (bool)GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    public static readonly DependencyProperty ShowGridProperty =
        DependencyProperty.Register(
            nameof(ShowGrid),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(true, OnSceneOptionChanged));

    public bool ShowCrosshair
    {
        get => (bool)GetValue(ShowCrosshairProperty);
        set => SetValue(ShowCrosshairProperty, value);
    }

    public static readonly DependencyProperty ShowCrosshairProperty =
        DependencyProperty.Register(
            nameof(ShowCrosshair),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(true, OnOverlayOptionChanged));

    public CrosshairSnapMode CrosshairSnapMode
    {
        get => (CrosshairSnapMode)GetValue(CrosshairSnapModeProperty);
        set => SetValue(CrosshairSnapModeProperty, value);
    }

    public static readonly DependencyProperty CrosshairSnapModeProperty =
        DependencyProperty.Register(
            nameof(CrosshairSnapMode),
            typeof(CrosshairSnapMode),
            typeof(D3DChartHost),
            new PropertyMetadata(CrosshairSnapMode.VerticalSliceAllSeries, OnOverlayOptionChanged));

    public ChartInteractionMode InteractionMode
    {
        get => (ChartInteractionMode)GetValue(InteractionModeProperty);
        set => SetValue(InteractionModeProperty, value);
    }

    public static readonly DependencyProperty InteractionModeProperty =
        DependencyProperty.Register(
            nameof(InteractionMode),
            typeof(ChartInteractionMode),
            typeof(D3DChartHost),
            new PropertyMetadata(ChartInteractionMode.Navigate, OnOverlayOptionChanged));

    public bool ShowLegend
    {
        get => (bool)GetValue(ShowLegendProperty);
        set => SetValue(ShowLegendProperty, value);
    }

    public static readonly DependencyProperty ShowLegendProperty =
        DependencyProperty.Register(
            nameof(ShowLegend),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, OnOverlayOptionChanged));

    public bool ShowMinimap
    {
        get => (bool)GetValue(ShowMinimapProperty);
        set => SetValue(ShowMinimapProperty, value);
    }

    public static readonly DependencyProperty ShowMinimapProperty =
        DependencyProperty.Register(
            nameof(ShowMinimap),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, OnLayoutOptionChanged));

    public bool ShowPerformanceOverlay
    {
        get => (bool)GetValue(ShowPerformanceOverlayProperty);
        set => SetValue(ShowPerformanceOverlayProperty, value);
    }

    public static readonly DependencyProperty ShowPerformanceOverlayProperty =
        DependencyProperty.Register(
            nameof(ShowPerformanceOverlay),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, OnOverlayOptionChanged));

    public bool EnableSmoothTransitions
    {
        get => (bool)GetValue(EnableSmoothTransitionsProperty);
        set => SetValue(EnableSmoothTransitionsProperty, value);
    }

    public static readonly DependencyProperty EnableSmoothTransitionsProperty =
        DependencyProperty.Register(
            nameof(EnableSmoothTransitions),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(true));

    public bool AutoFitYOnZoom
    {
        get => (bool)GetValue(AutoFitYOnZoomProperty);
        set => SetValue(AutoFitYOnZoomProperty, value);
    }

    public static readonly DependencyProperty AutoFitYOnZoomProperty =
        DependencyProperty.Register(
            nameof(AutoFitYOnZoom),
            typeof(bool),
            typeof(D3DChartHost),
            new PropertyMetadata(false, (d, e) =>
            {
                if (d is D3DChartHost host && (bool)e.NewValue)
                    host.FitYToVisible();
            }));

    public string? SyncGroup
    {
        get => (string?)GetValue(SyncGroupProperty);
        set => SetValue(SyncGroupProperty, value);
    }

    public static readonly DependencyProperty SyncGroupProperty =
        DependencyProperty.Register(
            nameof(SyncGroup),
            typeof(string),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSyncGroupChanged));

    public IReadOnlySet<string>? HiddenSeriesKeys
    {
        get => (IReadOnlySet<string>?)GetValue(HiddenSeriesKeysProperty);
        set => SetValue(HiddenSeriesKeysProperty, value);
    }

    public static readonly DependencyProperty HiddenSeriesKeysProperty =
        DependencyProperty.Register(
            nameof(HiddenSeriesKeys),
            typeof(IReadOnlySet<string>),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnSceneOptionChanged));

    public int SeriesFilterVersion
    {
        get => (int)GetValue(SeriesFilterVersionProperty);
        set => SetValue(SeriesFilterVersionProperty, value);
    }

    public static readonly DependencyProperty SeriesFilterVersionProperty =
        DependencyProperty.Register(
            nameof(SeriesFilterVersion),
            typeof(int),
            typeof(D3DChartHost),
            new PropertyMetadata(0, OnSceneOptionChanged));

    public ChartCommandRouter? CommandRouter
    {
        get => (ChartCommandRouter?)GetValue(CommandRouterProperty);
        set => SetValue(CommandRouterProperty, value);
    }

    public static readonly DependencyProperty CommandRouterProperty =
        DependencyProperty.Register(
            nameof(CommandRouter),
            typeof(ChartCommandRouter),
            typeof(D3DChartHost),
            new PropertyMetadata(null, OnCommandRouterChanged));

    public string ZoomLevelDisplay
    {
        get => (string)GetValue(ZoomLevelDisplayProperty);
        set => SetValue(ZoomLevelDisplayProperty, value);
    }

    public static readonly DependencyProperty ZoomLevelDisplayProperty =
        DependencyProperty.Register(
            nameof(ZoomLevelDisplay),
            typeof(string),
            typeof(D3DChartHost),
            new FrameworkPropertyMetadata("1.0×", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    private static void OnChartItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DChartHost host)
            host.AttachCollection(e.NewValue as ObservableCollection<ChartItem>);
    }

    private static void OnSeriesCollectionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DChartHost host)
            host.AttachSeriesCollection(e.NewValue as ObservableCollection<ChartSeries>);
    }

    private static void OnSharedMemoryNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DChartHost host)
            host.AttachSharedMemory();
    }

    private static void OnSyncGroupChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DChartHost host)
            host.UpdateSyncGroupRegistration(e.NewValue as string);
    }

    private static void OnSceneOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DChartHost host)
        {
            host._sceneDirty = true;
            host._overlayDirty = true;
        }
    }

    private static void OnLayoutOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DChartHost host)
        {
            host._gridDirty = true;
            host._sceneDirty = true;
            host._overlayDirty = true;
        }
    }

    private static void OnOverlayOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DChartHost host)
            host._overlayDirty = true;
    }

    private static void OnCommandRouterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DChartHost host)
            host.AttachRouter(e.NewValue as ChartCommandRouter);
    }
    #endregion

    public D3DChartHost()
    {
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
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
        PaintRequested += () => _overlayDirty = true;
        RenderResource.Instance.ThemeChanged += HandleThemeChanged;

        WindowReady += () =>
        {
            InitializeD3D(_hwndHost);
            ResizeSwapChain();
            AttachSharedMemory();
            _chartDataNeedsFullUpload = true;
            _hasCachedBounds = false;
            _chartDirty = true;
            _gridDirty = true;
            _sceneDirty = true;
            _overlayDirty = true;
            AttachRenderLoop();
        };
    }

    private void AttachRenderLoop()
    {
        if (_renderLoopAttached)
            return;
        _renderLoopAttached = true;
        CompositionTarget.Rendering += OnCompositionTargetRendering;
    }

    private void DetachRenderLoop()
    {
        if (!_renderLoopAttached)
            return;
        _renderLoopAttached = false;
        CompositionTarget.Rendering -= OnCompositionTargetRendering;
    }

    private void OnCompositionTargetRendering(object? sender, EventArgs e) => RenderFrame();

    private void AttachSharedMemory()
    {
        _sharedChartDataReader?.Dispose();
        _sharedChartDataReader = null;

        if (!string.IsNullOrWhiteSpace(SharedMemoryName))
        {
            try
            {
                _sharedChartDataReader = SharedChartDataReader.Open(SharedMemoryName);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Shared chart memory '{SharedMemoryName}' not ready yet: {ex.Message}");
            }
        }
    }

    private void UpdateSyncGroupRegistration(string? group)
    {
        if (!string.IsNullOrWhiteSpace(_registeredSyncGroup))
            ChartSyncBus.Unregister(_registeredSyncGroup, this);

        _registeredSyncGroup = group;
        if (!string.IsNullOrWhiteSpace(_registeredSyncGroup))
            ChartSyncBus.Register(_registeredSyncGroup, this);
    }

    protected Rect GetPlotRect()
    {
        double topExtra = ShowMinimap ? 36d : 0d;
        double left = _chartPadding.Left;
        double top = _chartPadding.Top + topExtra;
        double width = Math.Max(1d, _backbufferWidth - _chartPadding.Left - _chartPadding.Right);
        double height = Math.Max(1d, _backbufferHeight - top - _chartPadding.Bottom);
        return new Rect(left, top, width, height);
    }

    protected Rect GetMinimapRect()
    {
        double left = _chartPadding.Left;
        double top = 8d;
        double width = Math.Max(1d, _backbufferWidth - _chartPadding.Left - _chartPadding.Right);
        return new Rect(left, top, width, 24d);
    }

    #region Public Reference Lines, Annotations & Export API
    public void AddReferenceLine(ChartReferenceLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        _referenceLines.Add(line);
        _overlayDirty = true;
    }

    public void ClearReferenceLines()
    {
        if (_referenceLines.Count == 0) return;
        _referenceLines.Clear();
        _overlayDirty = true;
    }

    public void AddAnnotation(ChartAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        _annotations.Add(annotation);
        _overlayDirty = true;
    }

    public void ClearAnnotations()
    {
        if (_annotations.Count == 0) return;
        _annotations.Clear();
        _overlayDirty = true;
    }

    public bool ExportToPng(string filePath) => ExportBackBufferToPng(filePath, _backBufferTexture);
    #endregion

    #region Data Collection Attachment & GPU Upload
    private void AttachRouter(ChartCommandRouter? router)
    {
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
            _attachedRouter.ExportPngRequested -= OnExportPngRequested;
        }

        _attachedRouter = router;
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
            _attachedRouter.ExportPngRequested += OnExportPngRequested;
        }
    }

    private void OnExportPngRequested(string path) => ExportToPng(path);

    private void AttachCollection(ObservableCollection<ChartItem>? newCollection)
    {
        DetachCollection();
        _chartLabelSet.Clear();

        if (newCollection is not null)
        {
            _subscribedCollection = newCollection;
            if (newCollection is BatchObservableCollection<ChartItem> batch)
                batch.BatchChanged += OnBatchCollectionChanged;
            else
                newCollection.CollectionChanged += OnCollectionChanged;

            for (int i = 0; i < newCollection.Count; i++)
                _chartLabelSet.Add(newCollection[i].SenderID ?? string.Empty);
        }

        _hoveredHit = null;
        _pendingChartAppends.Clear();
        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    private void DetachCollection()
    {
        if (_subscribedCollection is null)
            return;

        if (_subscribedCollection is BatchObservableCollection<ChartItem> batch)
            batch.BatchChanged -= OnBatchCollectionChanged;
        else
            _subscribedCollection.CollectionChanged -= OnCollectionChanged;

        _subscribedCollection = null;
    }

    private void AttachSeriesCollection(ObservableCollection<ChartSeries>? newSeries)
    {
        DetachSeriesCollection();
        if (newSeries is not null)
        {
            _subscribedSeriesCollection = newSeries;
            newSeries.CollectionChanged += OnSeriesCollectionChangedEvent;
            for (int i = 0; i < newSeries.Count; i++)
                newSeries[i].DataChanged += OnIndividualSeriesChanged;
        }

        _hoveredHit = null;
        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    private void DetachSeriesCollection()
    {
        if (_subscribedSeriesCollection is null)
            return;

        _subscribedSeriesCollection.CollectionChanged -= OnSeriesCollectionChangedEvent;
        for (int i = 0; i < _subscribedSeriesCollection.Count; i++)
            _subscribedSeriesCollection[i].DataChanged -= OnIndividualSeriesChanged;

        _subscribedSeriesCollection = null;
    }

    private void OnSeriesCollectionChangedEvent(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (ChartSeries s in e.OldItems)
                s.DataChanged -= OnIndividualSeriesChanged;
        }
        if (e.NewItems is not null)
        {
            foreach (ChartSeries s in e.NewItems)
                s.DataChanged += OnIndividualSeriesChanged;
        }

        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    private void OnIndividualSeriesChanged(object? sender, ChartSeriesChangedEventArgs e)
    {
        if (e.Kind == ChartSeriesChangeKind.StyleChanged)
        {
            _sceneDirty = true;
            _overlayDirty = true;
            return;
        }

        if (e.Kind == ChartSeriesChangeKind.Appended && sender is ChartSeries series
            && !_chartDataNeedsFullUpload && _hasCachedBounds && _device is not null && _context is not null
            && _seriesGpuData.TryGetValue(series.Key, out var gpuBuf)
            && e.StartIndex == gpuBuf.Count)
        {
            var xs = series.XSpan.Slice(e.StartIndex, e.Count);
            var ys = series.YSpan.Slice(e.StartIndex, e.Count);
            var yLows = series.HasLowValues ? series.YLowSpan.Slice(e.StartIndex, e.Count) : ReadOnlySpan<float>.Empty;

            bool needsOriginShift = false;
            Vector2 min = _cachedDataMin;
            Vector2 max = _cachedDataMax;
            for (int i = 0; i < xs.Length; i++)
            {
                if (xs[i] < _chartXOrigin)
                {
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
                gpuBuf.AppendSpans(_device, _context, xs, ys, yLows, _chartXOrigin);
                if (min.X == max.X) max.X = min.X + 1f;
                if (min.Y == max.Y) max.Y = min.Y + 1f;
                _cachedDataMin = min;
                _cachedDataMax = max;
                _sceneDirty = true;
                _overlayDirty = true;
                return;
            }
        }

        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    private void OnBatchCollectionChanged(object? sender, BatchCollectionChangedEventArgs<ChartItem> e)
    {
        if (e.Kind == BatchCollectionChangeKind.Appended && e.AddedItems.Count > 0)
            HandleItemsAppended(e.AddedItems);
        else
            HandleCollectionReset();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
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

    private void HandleItemsAppended(IReadOnlyList<ChartItem> addedItems)
    {
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;

        for (int i = 0; i < addedItems.Count; i++)
        {
            ChartItem item = addedItems[i];
            string senderId = item.SenderID ?? string.Empty;
            _chartLabelSet.Add(senderId);

            if (!_hasCachedBounds || item.XValue < _chartXOrigin)
            {
                _chartDataNeedsFullUpload = true;
                _hasCachedBounds = false;
                _pendingChartAppends.Clear();
            }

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

    protected bool IsSeriesHidden(string seriesKey)
    {
        if (_interactiveHiddenSeries.Contains(seriesKey))
            return true;

        if (_seriesGpuData.TryGetValue(seriesKey, out var gpu) && gpu.BoundSeries is { IsVisible: false })
            return true;

        var hidden = HiddenSeriesKeys;
        return hidden is not null && hidden.Count > 0 && hidden.Contains(seriesKey);
    }

    private void EnsureGpuBuffers()
    {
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
        if (_gridDirty)
        {
            UploadGridToVb();
            _gridDirty = false;
            _sceneDirty = true;
        }
    }

    private void UploadAllSeriesToGpu()
    {
        if (_context is null || _device is null)
            return;

        foreach (var series in _seriesGpuData.Values)
            series.Dispose();
        _seriesGpuData.Clear();
        _seriesDrawOrder.Clear();

        var seriesCol = SeriesCollection;
        if (seriesCol is not null && seriesCol.Count > 0)
        {
            UploadSeriesCollectionToGpu(seriesCol);
            return;
        }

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

        double minAbsX = double.MaxValue;
        double maxAbsX = double.MinValue;
        float minY = float.MaxValue;
        float maxY = float.MinValue;

        foreach (var list in _groupingScratch.Values)
            list.Clear();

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

        double oldOrigin = _chartXOrigin;
        _chartXOrigin = minAbsX;
        OnChartXOriginChanged(oldOrigin, _chartXOrigin);

        float relMaxX = (float)(maxAbsX - _chartXOrigin);
        _cachedDataMin = new Vector2(0f, minY);
        _cachedDataMax = new Vector2(relMaxX == 0f ? 1f : relMaxX, minY == maxY ? minY + 1f : maxY);
        _hasCachedBounds = true;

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

    private void UploadSeriesCollectionToGpu(ObservableCollection<ChartSeries> seriesCol)
    {
        double minAbsX = double.MaxValue;
        double maxAbsX = double.MinValue;
        float minY = float.MaxValue;
        float maxY = float.MinValue;
        bool anyPoints = false;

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

        double oldOrigin = _chartXOrigin;
        _chartXOrigin = minAbsX;
        OnChartXOriginChanged(oldOrigin, _chartXOrigin);

        float relMaxX = (float)(maxAbsX - _chartXOrigin);
        _cachedDataMin = new Vector2(0f, minY);
        _cachedDataMax = new Vector2(relMaxX == 0f ? 1f : relMaxX, minY == maxY ? minY + 1f : maxY);
        _hasCachedBounds = true;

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

    private void UploadChartItemAppends()
    {
        if (_context is null || _device is null)
            return;

        Vector2 min = _cachedDataMin;
        Vector2 max = _cachedDataMax;

        foreach (var (senderId, appendedItems) in _pendingChartAppends)
        {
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

        if (min.X == max.X) max.X = min.X + 1f;
        if (min.Y == max.Y) max.Y = min.Y + 1f;
        _cachedDataMin = min;
        _cachedDataMax = max;
        _hasCachedBounds = true;
    }

    protected virtual void OnChartXOriginChanged(double oldOrigin, double newOrigin)
    {
        double shift = oldOrigin - newOrigin;
        if (_zoomCenter is Vector2 center)
            _zoomCenter = new Vector2((float)(center.X + shift), center.Y);
        if (_targetZoomCenter is Vector2 targetCenter)
            _targetZoomCenter = new Vector2((float)(targetCenter.X + shift), targetCenter.Y);
    }

    protected void GetDataBounds(out Vector2 min, out Vector2 max)
    {
        if (_hasCachedBounds)
        {
            min = _cachedDataMin;
            max = _cachedDataMax;
            return;
        }

        min = Vector2.Zero;
        max = Vector2.One;
    }

    protected virtual Vector2 GetZoomCenter(Vector2 dataMin, Vector2 dataMax)
    {
        if (_zoomCenter is not Vector2 center)
            return (dataMin + dataMax) * 0.5f;

        return ClampZoomCenter(center, dataMin, dataMax, _zoomX, _zoomY);
    }

    private static Vector2 ClampZoomCenter(Vector2 center, Vector2 dataMin, Vector2 dataMax, float zoomX, float zoomY)
    {
        float halfX = (dataMax.X - dataMin.X) * (0.5f / zoomX);
        float halfY = (dataMax.Y - dataMin.Y) * (0.5f / zoomY);
        return new Vector2(
            Math.Clamp(center.X, dataMin.X + halfX, dataMax.X - halfX),
            Math.Clamp(center.Y, dataMin.Y + halfY, dataMax.Y - halfY));
    }

    protected void GetViewBounds(Vector2 dataMin, Vector2 dataMax, out Vector2 viewMin, out Vector2 viewMax)
    {
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        float halfX = (dataMax.X - dataMin.X) * (0.5f / _zoomX);
        float halfY = (dataMax.Y - dataMin.Y) * (0.5f / _zoomY);
        viewMin = new Vector2(center.X - halfX, center.Y - halfY);
        viewMax = new Vector2(center.X + halfX, center.Y + halfY);
    }
    #endregion

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DetachRenderLoop();
        base.DestroyWindowCore(hwnd);
    }

    protected override void Dispose(bool disposing)
    {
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
