using DataGathering.WPF.Models;
using DataGathering.WPF.Resources;
using DataGathering.WPF.Services;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using static Vortice.Direct3D11.D3D11;

namespace DataGathering.WPF.Control;

public class D3DLineChartHost : D3DHost
{
    private const int VertexStrideBytes = sizeof(float) * 2;
    private const float MaxZoomLevel = 1000f;
    private const int MipMinPoints = 16_000;
    private static readonly int[] MipBucketSizes = [8, 32, 128];

    private static readonly BitmapProperties1 TargetBitmapProperties = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
        dpiX: 96,
        dpiY: 96,
        BitmapOptions.Target | BitmapOptions.CannotDraw);

    protected sealed class MipLevelData : IDisposable
    {
        public ID3D11Buffer Buffer { get; }
        public int Count { get; }
        public float[] RelativeX { get; }
        public int BucketSize { get; }

        public MipLevelData(ID3D11Buffer buffer, int count, float[] relativeX, int bucketSize)
        {
            Buffer = buffer;
            Count = count;
            RelativeX = relativeX;
            BucketSize = bucketSize;
        }

        public void Dispose() => Buffer.Dispose();
    }

    protected sealed class SeriesGpuData : IDisposable
    {
        public ID3D11Buffer RawBuffer { get; set; }
        public int RawCount { get; set; }
        public int RawCapacity { get; set; }
        public float[] RawRelativeX { get; set; }
        public bool IsSortedByX { get; set; }
        public MipLevelData[] Mips { get; set; } = Array.Empty<MipLevelData>();

        public SeriesGpuData(ID3D11Buffer buffer, int count, int capacity, float[] relativeX, bool isSortedByX)
        {
            RawBuffer = buffer;
            RawCount = count;
            RawCapacity = capacity;
            RawRelativeX = relativeX;
            IsSortedByX = isSortedByX;
        }

        public void ClearMips()
        {
            for (int i = 0; i < Mips.Length; i++)
                Mips[i].Dispose();
            Mips = Array.Empty<MipLevelData>();
        }

        public void SelectDrawRange(
            float viewMinX,
            float viewMaxX,
            double plotWidth,
            out ID3D11Buffer buffer,
            out int startVertex,
            out int vertexCount)
        {
            if (!IsSortedByX || RawCount <= 2)
            {
                buffer = RawBuffer;
                startVertex = 0;
                vertexCount = RawCount;
                return;
            }

            FindVisibleIndexWindow(RawRelativeX, RawCount, viewMinX, viewMaxX, out int rawStart, out int rawEnd);
            int rawVisible = rawEnd - rawStart + 1;
            int targetMaxVertices = Math.Max(4096, (int)(plotWidth * 6d));

            if (rawVisible <= targetMaxVertices || Mips.Length == 0)
            {
                buffer = RawBuffer;
                startVertex = rawStart;
                vertexCount = rawVisible;
                return;
            }

            // Pick coarsest mip level that still has rich detail (>= targetMaxVertices)
            // or the coarsest available level for very wide views over 300k+ points.
            MipLevelData selected = Mips[^1];
            for (int i = Mips.Length - 1; i >= 0; i--)
            {
                MipLevelData candidate = Mips[i];
                int estimatedMipVertices = (rawVisible / candidate.BucketSize) * 4;
                if (estimatedMipVertices >= targetMaxVertices)
                {
                    selected = candidate;
                    break;
                }
                selected = candidate;
            }

            FindVisibleIndexWindow(selected.RelativeX, selected.Count, viewMinX, viewMaxX, out int mipStart, out int mipEnd);
            buffer = selected.Buffer;
            startVertex = mipStart;
            vertexCount = mipEnd - mipStart + 1;
        }

        public void Dispose()
        {
            ClearMips();
            RawBuffer.Dispose();
        }
    }

    private readonly ScreenPixelMath _screenPixelMath = new();
    private readonly DispatcherTimer _renderTimer;

    private ID3D11VertexShader? _gridVertexShader;
    private ID3D11PixelShader? _gridPixelShader;
    private ID3D11Texture2D? _backBufferTexture;
    private ID3D11Texture2D? _cachedSceneTexture;
    private ID3D11RenderTargetView? _cachedSceneRtv;
    private ID2D1Bitmap1? _d2dTargetBitmap;

    protected readonly Dictionary<string, SeriesGpuData> _seriesGpuData = new(StringComparer.Ordinal);
    protected readonly List<string> _seriesDrawOrder = new();
    private readonly Dictionary<string, List<ChartItem>> _pendingChartAppends = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ChartItem>> _groupingScratch = new(StringComparer.Ordinal);

    protected readonly ID3D11Buffer[] _singleVertexBuffer = new ID3D11Buffer[1];
    protected readonly uint[] _singleStride = [VertexStrideBytes];
    protected readonly uint[] _singleOffset = [0u];
    protected readonly ID3D11Buffer[] _singleConstBuffer = new ID3D11Buffer[1];
    private readonly Vortice.Mathematics.Viewport[] _singleViewport = new Vortice.Mathematics.Viewport[1];
    private readonly RawRect[] _singleScissorRect = new RawRect[1];

    private bool _chartDataNeedsFullUpload = true;
    private bool _hasCachedBounds;
    private bool _collectionSortedByX = true;
    private Vector2 _cachedDataMin = Vector2.Zero;
    private Vector2 _cachedDataMax = Vector2.One;

    protected double _chartXOrigin;
    private string[] _chartLabels = Array.Empty<string>();
    private readonly HashSet<string> _chartLabelSet = new(StringComparer.Ordinal);
    private readonly Dictionary<BrushesEnum, ID2D1SolidColorBrush> _brushesCache = new();
    private ID2D1SolidColorBrush[]? _seriesBrushes;

    private ObservableCollection<ChartItem>? _subscribedCollection;
    private ChartCommandRouter? _attachedRouter;

    private Thickness _chartPadding = new(70, 18, 22, 38);
    private readonly int _gridLines = 10;

    private Point _lastMousePosition;
    private bool _isMouseInsidePlot;
    private int? _hoveredIndex;
    private Point? _panStart;
    private Point? _boxZoomStart;
    private Point? _boxZoomCurrent;

    private float _zoomX = 1.0f;
    private float _zoomY = 1.0f;
    private Vector2? _zoomCenter;

    protected Rect GetPlotRect()
    {
        double left = _chartPadding.Left;
        double top = _chartPadding.Top;
        double width = Math.Max(1d, _backbufferWidth - _chartPadding.Left - _chartPadding.Right);
        double height = Math.Max(1d, _backbufferHeight - _chartPadding.Top - _chartPadding.Bottom);
        return new Rect(left, top, width, height);
    }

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
            typeof(D3DLineChartHost),
            new PropertyMetadata(null, OnChartItemsChanged));

    public bool RenderIndependantlyFromDataFlow
    {
        get => (bool)GetValue(RenderIndependantlyFromDataFlowProperty);
        set => SetValue(RenderIndependantlyFromDataFlowProperty, value);
    }

    public static readonly DependencyProperty RenderIndependantlyFromDataFlowProperty =
        DependencyProperty.Register(
            nameof(RenderIndependantlyFromDataFlow),
            typeof(bool),
            typeof(D3DLineChartHost),
            new PropertyMetadata(false, (o, e) =>
            {
                if (o is D3DLineChartHost host)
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
            typeof(D3DLineChartHost),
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
            typeof(D3DLineChartHost),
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
            typeof(D3DLineChartHost),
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
            typeof(D3DLineChartHost),
            new PropertyMetadata(true, OnOverlayOptionChanged));

    public bool ShowLegend
    {
        get => (bool)GetValue(ShowLegendProperty);
        set => SetValue(ShowLegendProperty, value);
    }

    public static readonly DependencyProperty ShowLegendProperty =
        DependencyProperty.Register(
            nameof(ShowLegend),
            typeof(bool),
            typeof(D3DLineChartHost),
            new PropertyMetadata(false, OnOverlayOptionChanged));

    public IReadOnlySet<string>? HiddenSeriesKeys
    {
        get => (IReadOnlySet<string>?)GetValue(HiddenSeriesKeysProperty);
        set => SetValue(HiddenSeriesKeysProperty, value);
    }

    public static readonly DependencyProperty HiddenSeriesKeysProperty =
        DependencyProperty.Register(
            nameof(HiddenSeriesKeys),
            typeof(IReadOnlySet<string>),
            typeof(D3DLineChartHost),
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
            typeof(D3DLineChartHost),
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
            typeof(D3DLineChartHost),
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
            typeof(D3DLineChartHost),
            new FrameworkPropertyMetadata("1.0×", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    private static void OnChartItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DLineChartHost host)
            host.AttachCollection(e.NewValue as ObservableCollection<ChartItem>);
    }

    private static void OnSceneOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DLineChartHost host)
        {
            host._sceneDirty = true;
            host._overlayDirty = true;
        }
    }

    private static void OnOverlayOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DLineChartHost host)
            host._overlayDirty = true;
    }

    private static void OnCommandRouterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DLineChartHost host)
            host.AttachRouter(e.NewValue as ChartCommandRouter);
    }
    #endregion

    public float ZoomFactor
    {
        get => _zoomX;
        set
        {
            float clamped = Math.Clamp(value, 1f, MaxZoomLevel);
            if (_zoomX != clamped || _zoomY != clamped)
            {
                _zoomX = clamped;
                _zoomY = clamped;
                if (clamped <= 1f)
                    _zoomCenter = null;
                UpdateZoomDisplayText();
                _sceneDirty = true;
                _overlayDirty = true;
            }
        }
    }

    public void ZoomIn() => ApplyCenteredZoom(1.4f, 1.4f);

    public void ZoomOut() => ApplyCenteredZoom(1f / 1.4f, 1f / 1.4f);

    public void PanLeft() => PanByFraction(-0.25f);

    public void PanRight() => PanByFraction(0.25f);

    private void PanByFraction(float fractionOfView)
    {
        if (_zoomX <= 1f)
            return;

        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        center.X += (viewMax.X - viewMin.X) * fractionOfView;
        _zoomCenter = ClampZoomCenter(center, dataMin, dataMax, _zoomX, _zoomY);
        _sceneDirty = true;
        _overlayDirty = true;
    }

    public void ResetView()
    {
        bool changed = _zoomX != 1f || _zoomY != 1f || _zoomCenter.HasValue || _boxZoomStart.HasValue;
        _zoomX = 1f;
        _zoomY = 1f;
        _zoomCenter = null;
        _boxZoomStart = null;
        _boxZoomCurrent = null;
        UpdateZoomDisplayText();
        if (changed)
        {
            _sceneDirty = true;
            _overlayDirty = true;
        }
    }

    private void ApplyCenteredZoom(float factorX, float factorY)
    {
        GetDataBounds(out var dataMin, out var dataMax);
        float nextZoomX = Math.Clamp(_zoomX * factorX, 1f, MaxZoomLevel);
        float nextZoomY = Math.Clamp(_zoomY * factorY, 1f, MaxZoomLevel);

        if (nextZoomX <= 1.001f) nextZoomX = 1f;
        if (nextZoomY <= 1.001f) nextZoomY = 1f;

        if (nextZoomX == 1f && nextZoomY == 1f)
        {
            _zoomCenter = null;
        }
        else
        {
            Vector2 center = GetZoomCenter(dataMin, dataMax);
            _zoomCenter = ClampZoomCenter(center, dataMin, dataMax, nextZoomX, nextZoomY);
        }

        _zoomX = nextZoomX;
        _zoomY = nextZoomY;
        UpdateZoomDisplayText();
        _sceneDirty = true;
        _overlayDirty = true;
    }

    private void UpdateZoomDisplayText()
    {
        string text = MathF.Abs(_zoomX - _zoomY) < 0.05f
            ? $"{_zoomX:0.0}×"
            : $"{_zoomX:0.0}× · {_zoomY:0.0}×";

        if (!string.Equals(ZoomLevelDisplay, text, StringComparison.Ordinal))
            SetCurrentValue(ZoomLevelDisplayProperty, text);
    }

    private void AttachRouter(ChartCommandRouter? router)
    {
        if (_attachedRouter is not null)
        {
            _attachedRouter.ZoomInRequested -= ZoomIn;
            _attachedRouter.ZoomOutRequested -= ZoomOut;
            _attachedRouter.ResetViewRequested -= ResetView;
            _attachedRouter.PanLeftRequested -= PanLeft;
            _attachedRouter.PanRightRequested -= PanRight;
        }

        _attachedRouter = router;
        if (_attachedRouter is not null)
        {
            _attachedRouter.ZoomInRequested += ZoomIn;
            _attachedRouter.ZoomOutRequested += ZoomOut;
            _attachedRouter.ResetViewRequested += ResetView;
            _attachedRouter.PanLeftRequested += PanLeft;
            _attachedRouter.PanRightRequested += PanRight;
        }
    }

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

            _chartLabels = _chartLabelSet.Count > 0 ? _chartLabelSet.ToArray() : Array.Empty<string>();
        }
        else
        {
            _chartLabels = Array.Empty<string>();
        }

        _hoveredIndex = null;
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

        bool labelsChanged = false;
        var collection = ChartItemCollection;
        double prevLastX = collection is not null && collection.Count > addedItems.Count
            ? collection[collection.Count - addedItems.Count - 1].XValue
            : double.NegativeInfinity;

        for (int i = 0; i < addedItems.Count; i++)
        {
            ChartItem item = addedItems[i];
            if (item.XValue < prevLastX)
                _collectionSortedByX = false;
            prevLastX = item.XValue;

            string senderId = item.SenderID ?? string.Empty;
            labelsChanged |= _chartLabelSet.Add(senderId);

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

        if (labelsChanged)
            _chartLabels = _chartLabelSet.ToArray();

        if (collection is null || collection.Count == 0)
            _hoveredIndex = null;
    }

    private void HandleCollectionReset()
    {
        _chartDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
        _chartLabelSet.Clear();

        var collection = ChartItemCollection;
        if (collection is not null && collection.Count > 0)
        {
            for (int i = 0; i < collection.Count; i++)
                _chartLabelSet.Add(collection[i].SenderID ?? string.Empty);

            _chartLabels = _chartLabelSet.ToArray();
        }
        else
        {
            _chartLabels = Array.Empty<string>();
            _hoveredIndex = null;
        }

        _pendingChartAppends.Clear();
        _hasCachedBounds = false;
        _chartDataNeedsFullUpload = true;
    }

    protected bool IsSeriesHidden(string senderId)
    {
        var hidden = HiddenSeriesKeys;
        return hidden is not null && hidden.Count > 0 && hidden.Contains(senderId);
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

    protected virtual void HandleMouseWheelZoom(int delta, int x, int y, bool ctrl, bool shift)
    {
        if (delta == 0)
            return;

        GetDataBounds(out var dataMin, out var dataMax);
        Rect plot = GetPlotRect();
        float xFraction = Math.Clamp((float)((x - plot.Left) / plot.Width), 0f, 1f);
        float yFraction = Math.Clamp((float)((y - plot.Top) / plot.Height), 0f, 1f);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);

        float factor = delta > 0 ? 1.2f : 1f / 1.2f;
        float factorX = shift && !ctrl ? 1f : factor;
        float factorY = ctrl && !shift ? 1f : factor;

        float nextZoomX = Math.Clamp(_zoomX * factorX, 1f, MaxZoomLevel);
        float nextZoomY = Math.Clamp(_zoomY * factorY, 1f, MaxZoomLevel);
        if (nextZoomX <= 1.001f) nextZoomX = 1f;
        if (nextZoomY <= 1.001f) nextZoomY = 1f;

        if (nextZoomX == 1f && nextZoomY == 1f)
        {
            _zoomCenter = null;
        }
        else
        {
            float anchorX = viewMin.X + xFraction * (viewMax.X - viewMin.X);
            float anchorY = viewMax.Y - yFraction * (viewMax.Y - viewMin.Y);
            float nextWidth = (dataMax.X - dataMin.X) / nextZoomX;
            float nextHeight = (dataMax.Y - dataMin.Y) / nextZoomY;
            Vector2 desiredCenter = new(
                anchorX + (0.5f - xFraction) * nextWidth,
                anchorY + (yFraction - 0.5f) * nextHeight);
            _zoomCenter = ClampZoomCenter(desiredCenter, dataMin, dataMax, nextZoomX, nextZoomY);
        }

        _zoomX = nextZoomX;
        _zoomY = nextZoomY;
        UpdateZoomDisplayText();
        _sceneDirty = true;
        _overlayDirty = true;
        UpdateHoveredIndex();
    }

    private void HandleMouseMove(int x, int y)
    {
        _lastMousePosition = new Point(x, y);
        Rect plot = GetPlotRect();
        bool wasInside = _isMouseInsidePlot;
        _isMouseInsidePlot = plot.Contains(_lastMousePosition);

        if (_boxZoomStart.HasValue)
        {
            _boxZoomCurrent = new Point(
                Math.Clamp(x, plot.Left, plot.Right),
                Math.Clamp(y, plot.Top, plot.Bottom));
            _overlayDirty = true;
            return;
        }

        if (_panStart is Point previous)
        {
            if (_zoomX > 1f || _zoomY > 1f)
            {
                GetDataBounds(out var dataMin, out var dataMax);
                GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
                float deltaX = (float)(x - previous.X);
                float deltaY = (float)(y - previous.Y);

                Vector2 center = GetZoomCenter(dataMin, dataMax);
                if (_zoomX > 1f)
                    center.X -= deltaX * (viewMax.X - viewMin.X) / (float)plot.Width;
                if (_zoomY > 1f)
                    center.Y += deltaY * (viewMax.Y - viewMin.Y) / (float)plot.Height;

                _zoomCenter = ClampZoomCenter(center, dataMin, dataMax, _zoomX, _zoomY);
                _sceneDirty = true;
                _overlayDirty = true;
            }
            _panStart = new Point(x, y);
            return;
        }

        UpdateHoveredIndex();
        if (ShowCrosshair && (_isMouseInsidePlot || wasInside))
            _overlayDirty = true;
    }

    private void HandleRightButtonDown(int x, int y)
    {
        Rect plot = GetPlotRect();
        if (!plot.Contains(new Point(x, y)))
            return;

        _boxZoomStart = new Point(x, y);
        _boxZoomCurrent = _boxZoomStart;
        _overlayDirty = true;
    }

    private void HandleRightButtonUp(int x, int y)
    {
        if (_boxZoomStart is not Point start)
            return;

        Rect plot = GetPlotRect();
        Point end = new(
            Math.Clamp(x, plot.Left, plot.Right),
            Math.Clamp(y, plot.Top, plot.Bottom));

        _boxZoomStart = null;
        _boxZoomCurrent = null;

        double leftPx = Math.Min(start.X, end.X);
        double rightPx = Math.Max(start.X, end.X);
        double topPx = Math.Min(start.Y, end.Y);
        double bottomPx = Math.Max(start.Y, end.Y);

        if (rightPx - leftPx >= 8d && bottomPx - topPx >= 8d && plot.Width > 0 && plot.Height > 0)
        {
            GetDataBounds(out var dataMin, out var dataMax);
            GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);

            float fracLeft = (float)((leftPx - plot.Left) / plot.Width);
            float fracRight = (float)((rightPx - plot.Left) / plot.Width);
            float fracTop = (float)((topPx - plot.Top) / plot.Height);
            float fracBottom = (float)((bottomPx - plot.Top) / plot.Height);

            float newMinX = viewMin.X + fracLeft * (viewMax.X - viewMin.X);
            float newMaxX = viewMin.X + fracRight * (viewMax.X - viewMin.X);
            float newMaxY = viewMax.Y - fracTop * (viewMax.Y - viewMin.Y);
            float newMinY = viewMax.Y - fracBottom * (viewMax.Y - viewMin.Y);

            float dataSpanX = Math.Max(1e-6f, dataMax.X - dataMin.X);
            float dataSpanY = Math.Max(1e-6f, dataMax.Y - dataMin.Y);

            _zoomX = Math.Clamp(dataSpanX / Math.Max(1e-6f, newMaxX - newMinX), 1f, MaxZoomLevel);
            _zoomY = Math.Clamp(dataSpanY / Math.Max(1e-6f, newMaxY - newMinY), 1f, MaxZoomLevel);
            _zoomCenter = ClampZoomCenter(
                new Vector2((newMinX + newMaxX) * 0.5f, (newMinY + newMaxY) * 0.5f),
                dataMin,
                dataMax,
                _zoomX,
                _zoomY);

            UpdateZoomDisplayText();
            _sceneDirty = true;
        }

        _overlayDirty = true;
    }

    private void HandleKeyPressed(int virtualKey)
    {
        const int VK_ESCAPE = 0x1B;
        const int VK_HOME = 0x24;
        const int VK_R = 0x52;

        if (virtualKey == VK_ESCAPE)
        {
            if (_boxZoomStart.HasValue)
            {
                _boxZoomStart = null;
                _boxZoomCurrent = null;
                _overlayDirty = true;
            }
            else
            {
                ResetView();
            }
        }
        else if (virtualKey is VK_HOME or VK_R)
        {
            ResetView();
        }
    }

    private void UpdateHoveredIndex()
    {
        int? previousHovered = _hoveredIndex;
        int? nextHovered = null;

        var collection = ChartItemCollection;
        if (collection is not null && collection.Count > 0 && _isMouseInsidePlot)
        {
            Rect plot = GetPlotRect();
            if (plot.Width > 0 && plot.Height > 0)
            {
                GetDataBounds(out var dataMin, out var dataMax);
                GetViewBounds(dataMin, dataMax, out var min, out var max);

                double rangeX = max.X - min.X;
                double rangeY = max.Y - min.Y;
                if (rangeX > 0 && rangeY > 0)
                {
                    double scaleX = plot.Width / rangeX;
                    double scaleY = plot.Height / rangeY;
                    double mouseX = _lastMousePosition.X;
                    double mouseY = _lastMousePosition.Y;

                    const double radiusPx = 12d;
                    double bestDistSq = radiusPx * radiusPx;
                    int bestIdx = -1;

                    int startIdx = 0;
                    int endIdx = collection.Count - 1;

                    if (_collectionSortedByX)
                    {
                        double mouseDataX = _chartXOrigin + min.X + ((mouseX - plot.Left) / plot.Width) * rangeX;
                        double xTolerance = (radiusPx / plot.Width) * rangeX;
                        startIdx = LowerBoundCollection(collection, mouseDataX - xTolerance);
                        endIdx = UpperBoundCollection(collection, mouseDataX + xTolerance);
                    }

                    for (int i = startIdx; i <= endIdx; i++)
                    {
                        ChartItem item = collection[i];
                        if (IsSeriesHidden(item.SenderID ?? string.Empty))
                            continue;

                        double px = ((item.XValue - _chartXOrigin) - min.X) * scaleX + plot.Left;
                        if (px < plot.Left || px > plot.Right)
                            continue;
                        double dx = px - mouseX;
                        if (Math.Abs(dx) > radiusPx)
                            continue;

                        double py = plot.Bottom - (item.YValue - min.Y) * scaleY;
                        if (py < plot.Top || py > plot.Bottom)
                            continue;
                        double dy = py - mouseY;
                        double d2 = dx * dx + dy * dy;
                        if (d2 <= bestDistSq)
                        {
                            bestDistSq = d2;
                            bestIdx = i;
                        }
                    }

                    if (bestIdx >= 0)
                        nextHovered = bestIdx;
                }
            }
        }

        _hoveredIndex = nextHovered;
        if (previousHovered != nextHovered)
            _overlayDirty = true;
    }

    private static int LowerBoundCollection(ObservableCollection<ChartItem> collection, double targetX)
    {
        int lo = 0;
        int hi = collection.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (collection[mid].XValue < targetX)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    private static int UpperBoundCollection(ObservableCollection<ChartItem> collection, double targetX)
    {
        int lo = 0;
        int hi = collection.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (collection[mid].XValue <= targetX)
                lo = mid + 1;
            else
                hi = mid;
        }
        return Math.Min(collection.Count - 1, Math.Max(0, lo - 1));
    }

    protected static void FindVisibleIndexWindow(
        float[] sortedX,
        int count,
        float viewMinX,
        float viewMaxX,
        out int startIndex,
        out int endIndex)
    {
        int lo = 0;
        int hi = count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sortedX[mid] < viewMinX)
                lo = mid + 1;
            else
                hi = mid;
        }
        startIndex = Math.Max(0, lo - 1);

        lo = startIndex;
        hi = count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (sortedX[mid] <= viewMaxX)
                lo = mid + 1;
            else
                hi = mid;
        }
        endIndex = Math.Min(count - 1, lo);
        if (endIndex < startIndex)
            endIndex = startIndex;
    }

    public D3DLineChartHost()
    {
        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
        MouseMove += HandleMouseMove;
        MouseLeaveHost += () =>
        {
            _isMouseInsidePlot = false;
            _hoveredIndex = null;
            _overlayDirty = true;
        };
        MouseLeftButtonDownAt += (x, y) => _panStart = new Point(x, y);
        MouseLeftButtonUpAt += (_, _) => _panStart = null;
        MouseDoubleClickAt += (_, _) => ResetView();
        MouseRightButtonDownAt += HandleRightButtonDown;
        MouseRightButtonUpAt += HandleRightButtonUp;
        MouseWheelWithModifiers += HandleMouseWheelZoom;
        KeyPressed += HandleKeyPressed;
        PaintRequested += () => _overlayDirty = true;
        RenderResource.Instance.ThemeChanged += HandleThemeChanged;
        WindowReady += () =>
        {
            InitializeD3D(_hwndHost);
            ResizeSwapChain();
            _chartDataNeedsFullUpload = true;
            _hasCachedBounds = false;
            _chartDirty = true;
            _gridDirty = true;
            _sceneDirty = true;
            _overlayDirty = true;
            _renderTimer.Start();
        };
        _renderTimer.Tick += (_, _) => RenderFrame();
    }

    private void InitializeD3D(nint hwnd)
    {
        var flags = DeviceCreationFlags.BgraSupport;
        Vortice.Direct3D.FeatureLevel[] requested =
        [
            Vortice.Direct3D.FeatureLevel.Level_11_1,
            Vortice.Direct3D.FeatureLevel.Level_11_0
        ];

        _device = D3D11CreateDevice(DriverType.Hardware, flags, requested);
        _context = _device.ImmediateContext;

        using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();

        var scDesc = new SwapChainDescription1
        {
            Format = Format.B8G8R8A8_UNorm,
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            SampleDescription = new SampleDescription(1, 0),
            SwapEffect = SwapEffect.FlipSequential,
            Scaling = Scaling.Stretch,
            Stereo = false,
            AlphaMode = AlphaMode.Ignore,
            Width = 0,
            Height = 0
        };
        _swapChain = factory.CreateSwapChainForHwnd(_device, hwnd, scDesc);
        factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAll);

        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>();
        using var d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
        _d2dContext = d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _dwriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>();

        CreateBackbufferResources();
        try
        {
            CreatePipeline();
        }
        catch (Exception e)
        {
            Debug.WriteLine("Error creating pipeline: " + e.Message);
        }
    }

    private void CreateTextResources()
    {
        if (_dwriteFactory is null || _context is null || _d2dFactory is null)
            return;

        _labelFormat?.Dispose();
        _yLabelFormat?.Dispose();
        _tooltipLabelFormat?.Dispose();

        _d2dFactory.GetDesktopDpi(out float dpiX, out _);
        float scaleFactor = dpiX / 96f;

        _labelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", 11.5f * scaleFactor);
        _labelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
        _labelFormat.ParagraphAlignment = ParagraphAlignment.Near;
        _labelFormat.WordWrapping = WordWrapping.NoWrap;

        _yLabelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", 11.5f * scaleFactor);
        _yLabelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Trailing;
        _yLabelFormat.ParagraphAlignment = ParagraphAlignment.Center;
        _yLabelFormat.WordWrapping = WordWrapping.NoWrap;

        _tooltipLabelFormat = _dwriteFactory.CreateTextFormat(
            "Segoe UI",
            Vortice.DirectWrite.FontWeight.SemiBold,
            Vortice.DirectWrite.FontStyle.Normal,
            Vortice.DirectWrite.FontStretch.Normal,
            12f * scaleFactor);
    }

    private void ReleaseBackbufferResources()
    {
        if (_d2dContext is not null)
            _d2dContext.Target = null;
        _d2dTargetBitmap?.Dispose();
        _d2dTargetBitmap = null;

        _cachedSceneRtv?.Dispose();
        _cachedSceneRtv = null;

        _cachedSceneTexture?.Dispose();
        _cachedSceneTexture = null;

        _renderTargetView?.Dispose();
        _renderTargetView = null;

        _backBufferTexture?.Dispose();
        _backBufferTexture = null;
    }

    private void CreateBackbufferResources()
    {
        ReleaseBackbufferResources();

        if (_d2dFactory is null || _swapChain is null || _device is null || _context is null)
            return;

        _backBufferTexture = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        var bbDesc = _backBufferTexture.Description;
        _renderTargetView = _device.CreateRenderTargetView(_backBufferTexture);
        _backbufferWidth = (int)bbDesc.Width;
        _backbufferHeight = (int)bbDesc.Height;

        var sceneDesc = new Texture2DDescription
        {
            Width = bbDesc.Width,
            Height = bbDesc.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = bbDesc.Format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None
        };
        _cachedSceneTexture = _device.CreateTexture2D(sceneDesc);
        _cachedSceneRtv = _device.CreateRenderTargetView(_cachedSceneTexture);

        if (_d2dContext is not null)
        {
            using var surface = _backBufferTexture.QueryInterface<IDXGISurface>();
            _d2dTargetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(surface, TargetBitmapProperties);
        }

        _singleViewport[0] = new Vortice.Mathematics.Viewport(0, 0, _backbufferWidth, _backbufferHeight, 0, 1);
        _context.RSSetViewports(_singleViewport);
        CreateTextResources();
    }

    protected static ReadOnlyMemory<byte> CompileBytecode(string shaderName, string entryPoint, string profile)
    {
        string assetsPath = Path.Combine(AppContext.BaseDirectory, "Resources");
        string shaderFile = Path.Combine(assetsPath, shaderName);
        return Compiler.CompileFromFile(shaderFile, entryPoint, profile);
    }

    protected virtual void CreatePipeline()
    {
        ReadOnlyMemory<byte> vsCode = CompileBytecode("VsSource2.hlsl", "main", "vs_5_0");
        ReadOnlyMemory<byte> psCode = CompileBytecode("PsSource.hlsl", "main", "ps_5_0");
        ReadOnlyMemory<byte> vsgCode = CompileBytecode("VsGridSource.hlsl", "main", "vs_5_0");

        if (_device is null)
            return;

        byte[] vsBytes = vsCode.ToArray();
        byte[] psBytes = psCode.ToArray();

        _vertexShader = _device.CreateVertexShader(vsBytes);
        _pixelShader = _device.CreatePixelShader(psBytes);
        _gridVertexShader = _device.CreateVertexShader(vsgCode.ToArray());
        _gridPixelShader = _device.CreatePixelShader(psBytes);

        var elems = new[]
        {
            new Vortice.Direct3D11.InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0)
        };
        _inputLayout = _device.CreateInputLayout(elems, vsBytes);

        const int CBFloatCount = 24;
        _constBuffer = _device.CreateBuffer(new BufferDescription(
            CBFloatCount * sizeof(float),
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
        _singleConstBuffer[0] = _constBuffer;

        var rsDesc = RasterizerDescription.CullNone;
        rsDesc.FillMode = Vortice.Direct3D11.FillMode.Solid;
        rsDesc.ScissorEnable = true;
        rsDesc.MultisampleEnable = true;
        rsDesc.AntialiasedLineEnable = true;
        _rasterizerState = _device.CreateRasterizerState(rsDesc);

        var renderTarget = new RenderTargetBlendDescription
        {
            BlendEnable = true,
            SourceBlend = Vortice.Direct3D11.Blend.SourceAlpha,
            DestinationBlend = Vortice.Direct3D11.Blend.InverseSourceAlpha,
            BlendOperation = Vortice.Direct3D11.BlendOperation.Add,
            SourceBlendAlpha = Vortice.Direct3D11.Blend.One,
            DestinationBlendAlpha = Vortice.Direct3D11.Blend.InverseSourceAlpha,
            BlendOperationAlpha = Vortice.Direct3D11.BlendOperation.Add,
            RenderTargetWriteMask = ColorWriteEnable.All
        };
        var blendDesc = new Vortice.Direct3D11.BlendDescription { IndependentBlendEnable = false };
        blendDesc.RenderTarget[0] = renderTarget;
        _blend = _device.CreateBlendState(blendDesc);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        ResizeSwapChain();
        _overlayDirty = true;
    }

    private void ResizeSwapChain()
    {
        if (_swapChain is null || _hwndHost == nint.Zero || _context is null)
            return;

        int width = 1, height = 1;
        if (GetClientRect(_hwndHost, out var rc))
        {
            width = Math.Max(1, rc.Right - rc.Left);
            height = Math.Max(1, rc.Bottom - rc.Top);
        }

        if (width == _backbufferWidth && height == _backbufferHeight)
            return;

        _context.ClearState();
        ReleaseBackbufferResources();
        _context.Flush();

        _swapChain.ResizeBuffers(0, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None);
        CreateBackbufferResources();

        _gridDirty = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    private void EnsureVertexBuffers()
    {
        if (_chartDirty)
        {
            if (_chartDataNeedsFullUpload)
            {
                UploadChartToVb();
                _chartDataNeedsFullUpload = false;
                _pendingChartAppends.Clear();
            }
            else if (_pendingChartAppends.Count > 0)
            {
                UploadChartAppends();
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

    private static int GetVertexBufferCapacity(int count) =>
        Math.Max(256, count > int.MaxValue / 2 ? count : count * 2);

    private ID3D11Buffer CreateVertexBuffer(int capacity)
    {
        return _device!.CreateBuffer(new BufferDescription(
            checked((uint)(capacity * VertexStrideBytes)),
            BindFlags.VertexBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
    }

    private void WriteChartItems(
        ID3D11Buffer buffer,
        IReadOnlyList<ChartItem> items,
        MapMode mapMode,
        float[] relativeXOut,
        ref bool isSorted,
        int startIndex = 0)
    {
        var mapped = _context!.Map(buffer, 0, mapMode, Vortice.Direct3D11.MapFlags.None);
        float prevX = startIndex > 0 ? relativeXOut[startIndex - 1] : float.NegativeInfinity;
        unsafe
        {
            float* dst = (float*)mapped.DataPointer + startIndex * 2;
            for (int i = 0; i < items.Count; i++)
            {
                ChartItem item = items[i];
                float rx = (float)(item.XValue - _chartXOrigin);
                if (rx < prevX)
                    isSorted = false;
                prevX = rx;
                relativeXOut[startIndex + i] = rx;
                *dst++ = rx;
                *dst++ = item.YValue;
            }
        }
        _context.Unmap(buffer, 0);
    }

    private MipLevelData[] BuildMipLevels(IReadOnlyList<ChartItem> items, bool isSortedByX)
    {
        if (!isSortedByX || items.Count < MipMinPoints || _device is null || _context is null)
            return Array.Empty<MipLevelData>();

        var levels = new List<MipLevelData>(MipBucketSizes.Length);
        for (int b = 0; b < MipBucketSizes.Length; b++)
        {
            int bucketSize = MipBucketSizes[b];
            if (items.Count / bucketSize < 1024)
                continue;

            int bucketCount = (items.Count + bucketSize - 1) / bucketSize;
            int maxVerts = bucketCount * 4;
            var mipX = new float[maxVerts];
            var mipY = new float[maxVerts];
            int outCount = 0;

            for (int start = 0; start < items.Count; start += bucketSize)
            {
                int end = Math.Min(items.Count, start + bucketSize);
                int firstIdx = start;
                int lastIdx = end - 1;
                int minIdx = firstIdx;
                int maxIdx = firstIdx;
                float minY = items[firstIdx].YValue;
                float maxY = minY;

                for (int i = firstIdx + 1; i <= lastIdx; i++)
                {
                    float y = items[i].YValue;
                    if (y < minY) { minY = y; minIdx = i; }
                    if (y > maxY) { maxY = y; maxIdx = i; }
                }

                // Emit up to 4 unique indices in strict chronological order (M4 decimation)
                int i0 = firstIdx;
                int i1 = Math.Min(minIdx, maxIdx);
                int i2 = Math.Max(minIdx, maxIdx);
                int i3 = lastIdx;

                AppendMipVertex(items, i0, mipX, mipY, ref outCount);
                if (i1 != i0) AppendMipVertex(items, i1, mipX, mipY, ref outCount);
                if (i2 != i1 && i2 != i0) AppendMipVertex(items, i2, mipX, mipY, ref outCount);
                if (i3 != i2 && i3 != i1 && i3 != i0) AppendMipVertex(items, i3, mipX, mipY, ref outCount);
            }

            if (outCount >= items.Count)
                continue;

            var buffer = _device.CreateBuffer(new BufferDescription(
                checked((uint)(outCount * VertexStrideBytes)),
                BindFlags.VertexBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write));

            var mapped = _context.Map(buffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
            unsafe
            {
                float* dst = (float*)mapped.DataPointer;
                for (int i = 0; i < outCount; i++)
                {
                    *dst++ = mipX[i];
                    *dst++ = mipY[i];
                }
            }
            _context.Unmap(buffer, 0);

            if (outCount != mipX.Length)
                Array.Resize(ref mipX, outCount);

            levels.Add(new MipLevelData(buffer, outCount, mipX, bucketSize));
        }

        return levels.Count > 0 ? levels.ToArray() : Array.Empty<MipLevelData>();
    }

    private void AppendMipVertex(
        IReadOnlyList<ChartItem> items,
        int index,
        float[] mipX,
        float[] mipY,
        ref int outCount)
    {
        ChartItem item = items[index];
        mipX[outCount] = (float)(item.XValue - _chartXOrigin);
        mipY[outCount] = item.YValue;
        outCount++;
    }

    private void UploadChartToVb()
    {
        var collection = ChartItemCollection;
        if (_context is null || _device is null)
            return;

        foreach (var series in _seriesGpuData.Values)
            series.Dispose();
        _seriesGpuData.Clear();
        _seriesDrawOrder.Clear();

        if (collection is null || collection.Count == 0)
        {
            double prevOrigin = _chartXOrigin;
            _chartXOrigin = 0d;
            OnChartXOriginChanged(prevOrigin, 0d);
            _cachedDataMin = Vector2.Zero;
            _cachedDataMax = Vector2.One;
            _hasCachedBounds = true;
            _collectionSortedByX = true;
            return;
        }

        double minAbsX = double.MaxValue;
        double maxAbsX = double.MinValue;
        float minY = float.MaxValue;
        float maxY = float.MinValue;
        bool sorted = true;
        double prevX = double.NegativeInfinity;

        foreach (var list in _groupingScratch.Values)
            list.Clear();

        for (int i = 0; i < collection.Count; i++)
        {
            ChartItem item = collection[i];
            if (item.XValue < prevX) sorted = false;
            prevX = item.XValue;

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

        _collectionSortedByX = sorted;
        double oldOrigin = _chartXOrigin;
        _chartXOrigin = minAbsX;
        OnChartXOriginChanged(oldOrigin, _chartXOrigin);

        float relMaxX = (float)(maxAbsX - _chartXOrigin);
        _cachedDataMin = new Vector2(0f, minY);
        _cachedDataMax = new Vector2(relMaxX == 0f ? 1f : relMaxX, minY == maxY ? minY + 1f : maxY);
        _hasCachedBounds = true;

        foreach (var (senderId, items) in _groupingScratch)
        {
            int count = items.Count;
            if (count == 0)
                continue;

            int capacity = GetVertexBufferCapacity(count);
            var buffer = CreateVertexBuffer(capacity);
            var relativeX = new float[capacity];
            bool seriesSorted = true;
            WriteChartItems(buffer, items, MapMode.WriteDiscard, relativeX, ref seriesSorted);

            var gpuData = new SeriesGpuData(buffer, count, capacity, relativeX, seriesSorted)
            {
                Mips = BuildMipLevels(items, seriesSorted)
            };

            _seriesGpuData.Add(senderId, gpuData);
            _seriesDrawOrder.Add(senderId);
            items.Clear();
        }
    }

    protected virtual void OnChartXOriginChanged(double oldOrigin, double newOrigin)
    {
        if (_zoomCenter is Vector2 center)
            _zoomCenter = new Vector2((float)(center.X + oldOrigin - newOrigin), center.Y);
    }

    private void UploadChartAppends()
    {
        var collection = ChartItemCollection;
        if (collection is null || _context is null || _device is null)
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
                int capacity = GetVertexBufferCapacity(appendedItems.Count);
                var buffer = CreateVertexBuffer(capacity);
                var relativeX = new float[capacity];
                bool sorted = true;
                WriteChartItems(buffer, appendedItems, MapMode.WriteDiscard, relativeX, ref sorted);
                var gpuData = new SeriesGpuData(buffer, appendedItems.Count, capacity, relativeX, sorted)
                {
                    Mips = BuildMipLevels(appendedItems, sorted)
                };
                _seriesGpuData.Add(senderId, gpuData);
                _seriesDrawOrder.Add(senderId);
                continue;
            }

            int requiredCount = checked(series.RawCount + appendedItems.Count);
            if (requiredCount <= series.RawCapacity)
            {
                bool sorted = series.IsSortedByX;
                WriteChartItems(series.RawBuffer, appendedItems, MapMode.WriteNoOverwrite, series.RawRelativeX, ref sorted, series.RawCount);
                series.RawCount = requiredCount;
                series.IsSortedByX = sorted;
                if (series.Mips.Length > 0)
                {
                    // Refresh compact mip pyramid only if series is large enough to use mips
                    series.ClearMips();
                    var allSeriesItems = CollectSeriesItems(collection, senderId, requiredCount);
                    series.Mips = BuildMipLevels(allSeriesItems, series.IsSortedByX);
                }
                continue;
            }

            var allItems = CollectSeriesItems(collection, senderId, requiredCount);
            int newCapacity = GetVertexBufferCapacity(allItems.Count);
            var expandedBuffer = CreateVertexBuffer(newCapacity);
            var newRelativeX = new float[newCapacity];
            bool expandedSorted = true;
            WriteChartItems(expandedBuffer, allItems, MapMode.WriteDiscard, newRelativeX, ref expandedSorted);

            series.ClearMips();
            series.RawBuffer.Dispose();
            series.RawBuffer = expandedBuffer;
            series.RawCount = allItems.Count;
            series.RawCapacity = newCapacity;
            series.RawRelativeX = newRelativeX;
            series.IsSortedByX = expandedSorted;
            series.Mips = BuildMipLevels(allItems, expandedSorted);
        }

        if (min.X == max.X) max.X = min.X + 1f;
        if (min.Y == max.Y) max.Y = min.Y + 1f;
        _cachedDataMin = min;
        _cachedDataMax = max;
        _hasCachedBounds = true;
    }

    private static List<ChartItem> CollectSeriesItems(ObservableCollection<ChartItem> collection, string senderId, int hintCapacity)
    {
        var items = new List<ChartItem>(hintCapacity);
        for (int i = 0; i < collection.Count; i++)
        {
            ChartItem item = collection[i];
            if (string.Equals(item.SenderID ?? string.Empty, senderId, StringComparison.Ordinal))
                items.Add(item);
        }
        return items;
    }

    private void UploadGridToVb()
    {
        if (_device is null || _context is null)
            return;

        var pad = _chartPadding;
        float L = (float)pad.Left;
        float T = (float)pad.Top;
        float R = _backbufferWidth - (float)pad.Right;
        float B = _backbufferHeight - (float)pad.Bottom;

        if (R <= L || B <= T)
        {
            _gridVisualBuffer?.Dispose();
            _gridVisualBuffer = null;
            return;
        }

        int n = Math.Max(1, _gridLines);
        int lines = (n + 1) * 2;
        int verts = lines * 2;

        int sizeBytes = verts * VertexStrideBytes;
        if (_gridVisualBuffer is null || _gridVisualBuffer.Description.ByteWidth < sizeBytes)
        {
            _gridVisualBuffer?.Dispose();
            _gridVisualBuffer = _device.CreateBuffer(new BufferDescription(
                (uint)sizeBytes,
                BindFlags.VertexBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write));
        }

        var box = _context.Map(_gridVisualBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* v = (float*)box.DataPointer;
            for (int i = 0; i <= n; i++)
            {
                float x = L + i * (R - L) / n;
                *v++ = x; *v++ = T;
                *v++ = x; *v++ = B;
            }
            for (int i = 0; i <= n; i++)
            {
                float y = T + i * (B - T) / n;
                *v++ = L; *v++ = y;
                *v++ = R; *v++ = y;
            }
        }
        _context.Unmap(_gridVisualBuffer, 0);
    }

    protected void UpdateConstants(Vector2 dataMin, Vector2 dataMax, Vector4 lineColor)
    {
        if (_constBuffer is null || _context is null)
            return;

        GetViewBounds(dataMin, dataMax, out var zoomedMin, out var zoomedMax);

        var pad = _chartPadding;
        float L = (float)pad.Left;
        float T = (float)pad.Top;
        float W = Math.Max(1, _backbufferWidth - (float)pad.Left - (float)pad.Right);
        float H = Math.Max(1, _backbufferHeight - (float)pad.Top - (float)pad.Bottom);

        var map = _context.Map(_constBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* f = (float*)map.DataPointer;
            *f++ = zoomedMin.X; *f++ = zoomedMin.Y;
            *f++ = zoomedMax.X; *f++ = zoomedMax.Y;

            *f++ = L; *f++ = T; *f++ = W; *f++ = H;
            *f++ = _backbufferWidth; *f++ = _backbufferHeight;
            *f++ = 0f; *f++ = 0f;

            *f++ = lineColor.X; *f++ = lineColor.Y; *f++ = lineColor.Z; *f++ = lineColor.W;

            Vector4 gridColor = RenderResource.Instance.GridColor;
            *f++ = gridColor.X; *f++ = gridColor.Y; *f++ = gridColor.Z; *f++ = gridColor.W;

            *f++ = GetLineThickness();
            *f++ = 0f; *f++ = 0f; *f++ = 0f;
        }
        _context.Unmap(_constBuffer, 0);
    }

    protected void GetDataBounds(out Vector2 min, out Vector2 max)
    {
        if (_hasCachedBounds)
        {
            min = _cachedDataMin;
            max = _cachedDataMax;
            return;
        }

        var list = ChartItemCollection;
        if (list is null || list.Count == 0)
        {
            min = Vector2.Zero;
            max = Vector2.One;
            _cachedDataMin = min;
            _cachedDataMax = max;
            _hasCachedBounds = true;
            return;
        }

        min = new Vector2(float.MaxValue, float.MaxValue);
        max = new Vector2(float.MinValue, float.MinValue);

        for (int i = 0; i < list.Count; i++)
        {
            float x = (float)(list[i].XValue - _chartXOrigin);
            float y = list[i].YValue;
            if (x < min.X) min.X = x;
            if (y < min.Y) min.Y = y;
            if (x > max.X) max.X = x;
            if (y > max.Y) max.Y = y;
        }

        if (min.X == max.X) max.X = min.X + 1f;
        if (min.Y == max.Y) max.Y = min.Y + 1f;

        _cachedDataMin = min;
        _cachedDataMax = max;
        _hasCachedBounds = true;
    }

    protected virtual float GetLineThickness() => 1f;

    protected virtual void DrawChartLines(Vector2 min, Vector2 max)
    {
        if (_context is null || _constBuffer is null)
            return;

        GetViewBounds(min, max, out var viewMin, out var viewMax);
        Rect plot = GetPlotRect();
        var lineColors = RenderResource.Instance.LineColors;

        for (int colorIndex = 0; colorIndex < _seriesDrawOrder.Count; colorIndex++)
        {
            string senderId = _seriesDrawOrder[colorIndex];
            if (IsSeriesHidden(senderId))
                continue;

            if (!_seriesGpuData.TryGetValue(senderId, out var series) || series.RawCount < 2)
                continue;

            series.SelectDrawRange(viewMin.X, viewMax.X, plot.Width, out var vb, out int startVertex, out int count);
            if (count < 2)
                continue;

            var color = lineColors[colorIndex % lineColors.Length];
            UpdateConstants(min, max, color);
            _singleVertexBuffer[0] = vb;
            _context.IASetInputLayout(_inputLayout);
            _context.IASetVertexBuffers(0, _singleVertexBuffer, _singleStride, _singleOffset);
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            _context.VSSetShader(_vertexShader);
            _context.PSSetShader(_pixelShader);
            _context.VSSetConstantBuffers(0, _singleConstBuffer);
            _context.PSSetConstantBuffers(0, _singleConstBuffer);
            _context.Draw((uint)count, (uint)startVertex);
        }
    }

    protected virtual void RenderFrame()
    {
        if (_swapChain is null || _renderTargetView is null || _context is null
            || _backBufferTexture is null || _cachedSceneTexture is null || _cachedSceneRtv is null)
            return;

        bool needsSceneRedraw = _chartDirty || _gridDirty || _sceneDirty;
        if (!_ignoreDirty && !needsSceneRedraw && !_overlayDirty)
            return;

        EnsureVertexBuffers();
        GetDataBounds(out var min, out var max);

        if (needsSceneRedraw || _ignoreDirty)
        {
            RenderSceneToCache(min, max);
            _sceneDirty = false;
        }

        // Ultra-fast VRAM-to-VRAM blit of cached grid + 300k+ chart lines
        _context.CopyResource(_backBufferTexture, _cachedSceneTexture);

        if (_d2dContext is not null && _d2dTargetBitmap is not null)
        {
            _d2dContext.Target = _d2dTargetBitmap;
            _d2dContext.BeginDraw();

            GetViewBounds(min, max, out var viewMin, out var viewMax);
            RenderOverlayWithLabels(viewMin, viewMax);

            if (ShowCrosshair && _isMouseInsidePlot && !_boxZoomStart.HasValue)
                RenderCrosshair(viewMin, viewMax);

            if (_boxZoomStart is Point boxStart && _boxZoomCurrent is Point boxEnd)
                RenderBoxZoomSelection(boxStart, boxEnd);

            var collection = ChartItemCollection;
            if (_hoveredIndex is int hoveredIdx && collection is not null && hoveredIdx >= 0 && hoveredIdx < collection.Count && !_boxZoomStart.HasValue)
            {
                ChartItem hoverItem = collection[hoveredIdx];
                if (!IsSeriesHidden(hoverItem.SenderID ?? string.Empty))
                    RenderToolTip(viewMin, viewMax, in hoverItem);
            }

            _d2dContext.EndDraw();
            _d2dContext.Target = null;
        }

        _swapChain.Present(1, PresentFlags.None);
        _overlayDirty = false;
    }

    private void RenderSceneToCache(Vector2 min, Vector2 max)
    {
        if (_context is null || _cachedSceneRtv is null || _constBuffer is null)
            return;

        UpdateConstants(min, max, RenderResource.Instance.LineColors[0]);

        _context.OMSetRenderTargets(_cachedSceneRtv);
        Vector4 clear = RenderResource.Instance.ClearColor;
        _context.ClearRenderTargetView(_cachedSceneRtv, new Vortice.Mathematics.Color4(clear.X, clear.Y, clear.Z, clear.W));

        _context.RSSetState(_rasterizerState);
        _context.OMSetBlendState(_blend);
        _context.RSSetViewports(_singleViewport);

        if (ShowGrid && _gridVisualBuffer is not null)
        {
            _singleScissorRect[0] = new RawRect(0, 0, _backbufferWidth, _backbufferHeight);
            _context.RSSetScissorRects(_singleScissorRect);

            _context.IASetInputLayout(_inputLayout);
            _singleVertexBuffer[0] = _gridVisualBuffer;
            _context.IASetVertexBuffers(0, _singleVertexBuffer, _singleStride, _singleOffset);
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineList);
            _context.VSSetShader(_gridVertexShader);
            _context.PSSetShader(_gridPixelShader);
            _context.VSSetConstantBuffers(0, _singleConstBuffer);
            _context.PSSetConstantBuffers(0, _singleConstBuffer);

            int gridLineCount = (Math.Max(1, _gridLines) + 1) * 2;
            int vertexCount = gridLineCount * 2;
            _context.Draw((uint)vertexCount, 0);
        }

        int clipLeft = Math.Clamp((int)Math.Floor(_chartPadding.Left), 0, _backbufferWidth);
        int clipTop = Math.Clamp((int)Math.Floor(_chartPadding.Top), 0, _backbufferHeight);
        int clipRight = Math.Clamp((int)Math.Ceiling(_backbufferWidth - _chartPadding.Right), clipLeft, _backbufferWidth);
        int clipBottom = Math.Clamp((int)Math.Ceiling(_backbufferHeight - _chartPadding.Bottom), clipTop, _backbufferHeight);

        if (clipRight > clipLeft && clipBottom > clipTop)
        {
            _singleScissorRect[0] = new RawRect(clipLeft, clipTop, clipRight, clipBottom);
            _context.RSSetScissorRects(_singleScissorRect);
            DrawChartLines(min, max);
        }
    }

    private ID2D1SolidColorBrush GetOrCreateBrush(BrushesEnum key, Vortice.Mathematics.Color4 color)
    {
        if (!_brushesCache.TryGetValue(key, out var brush))
        {
            brush = _d2dContext!.CreateSolidColorBrush(color);
            _brushesCache[key] = brush;
        }
        return brush;
    }

    private ID2D1SolidColorBrush[] GetOrCreateSeriesBrushes()
    {
        if (_seriesBrushes is not null)
            return _seriesBrushes;

        var colors = RenderResource.Instance.LineColors;
        _seriesBrushes = new ID2D1SolidColorBrush[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            Vector4 c = colors[i];
            _seriesBrushes[i] = _d2dContext!.CreateSolidColorBrush(new Vortice.Mathematics.Color4(c.X, c.Y, c.Z, c.W));
        }
        return _seriesBrushes;
    }

    private void RenderOverlayWithLabels(Vector2 viewMin, Vector2 viewMax)
    {
        if (_d2dContext is null || _d2dTargetBitmap is null)
            return;

        Rect plot = GetPlotRect();
        var plotRectF = new RawRectF((float)plot.Left, (float)plot.Top, (float)plot.Right, (float)plot.Bottom);

        var borderColor = RenderResource.Instance.PlotBorderColor;
        var borderBrush = GetOrCreateBrush(BrushesEnum.PlotBorder, new Vortice.Mathematics.Color4(borderColor.X, borderColor.Y, borderColor.Z, borderColor.W));
        _d2dContext.DrawRectangle(plotRectF, borderBrush, 1f);

        var textColor = RenderResource.Instance.AxisTextColor;
        var brushText = GetOrCreateBrush(BrushesEnum.Text, new Vortice.Mathematics.Color4(textColor.X, textColor.Y, textColor.Z, textColor.W));

        var xFormat = XValueDisplayFormat;
        var yFormat = YValueDisplayFormat;
        if (_labelFormat is not null && _yLabelFormat is not null && xFormat is not null && yFormat is not null)
        {
            int xSteps = Math.Clamp((int)(plot.Width / 120d), 3, 10);
            int ySteps = Math.Clamp((int)(plot.Height / 55d), 3, 8);

            double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
            double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);

            for (int i = 0; i <= xSteps; i++)
            {
                float norm = i / (float)xSteps;
                float xVal = viewMin.X + norm * (viewMax.X - viewMin.X);
                float x = (float)(plot.Left + norm * plot.Width);

                string xLabel = xFormat.DataToText(_chartXOrigin + xVal, xSpan);
                float labelLeft = Math.Clamp(x - 52f, 2f, Math.Max(2f, _backbufferWidth - 106f));
                _d2dContext.DrawText(
                    xLabel,
                    _labelFormat,
                    new RawRectF(labelLeft, (float)plot.Bottom + 8f, labelLeft + 104f, (float)plot.Bottom + 28f),
                    brushText);
            }

            for (int i = 0; i <= ySteps; i++)
            {
                float norm = i / (float)ySteps;
                float yVal = viewMin.Y + norm * (viewMax.Y - viewMin.Y);
                float y = (float)(plot.Bottom - norm * plot.Height);

                string yLabel = yFormat.DataToText(yVal, ySpan);
                _d2dContext.DrawText(
                    yLabel,
                    _yLabelFormat,
                    new RawRectF(4f, y - 10f, (float)plot.Left - 8f, y + 10f),
                    brushText);
            }
        }

        // Legend is unified into the left SENSORS sidebar; do not draw a floating canvas legend box.
    }

    private void RenderLegend(Rect plot, ID2D1SolidColorBrush brushText, ID2D1SolidColorBrush borderBrush)
    {
        if (_d2dContext is null || _tooltipLabelFormat is null)
            return;

        int visibleCount = 0;
        for (int i = 0; i < _seriesDrawOrder.Count; i++)
        {
            if (!IsSeriesHidden(_seriesDrawOrder[i]))
                visibleCount++;
        }

        if (visibleCount == 0)
            return;

        const float rowHeight = 20f;
        const float padding = 10f;
        const float boxWidth = 175f;
        float boxHeight = padding * 2f + visibleCount * rowHeight;

        float left = Math.Max((float)plot.Left + 10f, (float)plot.Right - boxWidth - 10f);
        float top = (float)plot.Top + 10f;
        var legendRect = new RawRectF(left, top, left + boxWidth, top + boxHeight);

        var legBg = RenderResource.Instance.LegendBackgroundColor;
        var legendBg = GetOrCreateBrush(BrushesEnum.Background, new Vortice.Mathematics.Color4(legBg.X, legBg.Y, legBg.Z, legBg.W));
        _d2dContext.FillRectangle(legendRect, legendBg);
        _d2dContext.DrawRectangle(legendRect, borderBrush, 1f);

        var seriesBrushes = GetOrCreateSeriesBrushes();
        int row = 0;
        for (int i = 0; i < _seriesDrawOrder.Count; i++)
        {
            string label = _seriesDrawOrder[i];
            if (IsSeriesHidden(label))
                continue;

            float rowTop = top + padding + row * rowHeight;
            var swatchBrush = seriesBrushes[i % seriesBrushes.Length];
            _d2dContext.FillRectangle(
                new RawRectF(left + 10f, rowTop + 4f, left + 22f, rowTop + 16f),
                swatchBrush);

            string displayLabel = string.IsNullOrEmpty(label) ? "Unknown Sensor" : label;
            _d2dContext.DrawText(
                displayLabel,
                _tooltipLabelFormat,
                new RawRectF(left + 28f, rowTop + 1f, left + boxWidth - 8f, rowTop + rowHeight),
                brushText);
            row++;
        }
    }

    private void RenderCrosshair(Vector2 viewMin, Vector2 viewMax)
    {
        if (_d2dContext is null)
            return;

        Rect plot = GetPlotRect();
        float mx = (float)_lastMousePosition.X;
        float my = (float)_lastMousePosition.Y;

        var chColor = RenderResource.Instance.CrosshairColor;
        var crosshairBrush = GetOrCreateBrush(BrushesEnum.Crosshair, new Vortice.Mathematics.Color4(chColor.X, chColor.Y, chColor.Z, chColor.W));
        _d2dContext.DrawLine(new Vector2(mx, (float)plot.Top), new Vector2(mx, (float)plot.Bottom), crosshairBrush, 1f);
        _d2dContext.DrawLine(new Vector2((float)plot.Left, my), new Vector2((float)plot.Right, my), crosshairBrush, 1f);

        if (_labelFormat is null || _yLabelFormat is null)
            return;

        var pillColor = RenderResource.Instance.AxisPillFillColor;
        var pillBg = GetOrCreateBrush(BrushesEnum.AxisPillFill, new Vortice.Mathematics.Color4(pillColor.X, pillColor.Y, pillColor.Z, pillColor.W));
        var pillText = GetOrCreateBrush(BrushesEnum.TooltipBackground, new Vortice.Mathematics.Color4(1f, 1f, 1f, 1f));

        if (XValueDisplayFormat is not null && plot.Width > 0)
        {
            double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
            double xVal = _chartXOrigin + viewMin.X + ((mx - plot.Left) / plot.Width) * xSpan;
            string xText = XValueDisplayFormat.DataToText(xVal, xSpan);
            float pillLeft = Math.Clamp(mx - 48f, 2f, Math.Max(2f, _backbufferWidth - 98f));
            var xPill = new RawRectF(pillLeft, (float)plot.Bottom + 5f, pillLeft + 96f, (float)plot.Bottom + 27f);
            _d2dContext.FillRectangle(xPill, pillBg);
            _d2dContext.DrawText(xText, _labelFormat, new RawRectF(xPill.Left, xPill.Top + 2f, xPill.Right, xPill.Bottom), pillText);
        }

        if (YValueDisplayFormat is not null && plot.Height > 0)
        {
            double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);
            double yVal = viewMax.Y - ((my - plot.Top) / plot.Height) * ySpan;
            string yText = YValueDisplayFormat.DataToText(yVal, ySpan);
            float pillTop = Math.Clamp(my - 10f, 2f, Math.Max(2f, _backbufferHeight - 22f));
            var yPill = new RawRectF(3f, pillTop, (float)plot.Left - 4f, pillTop + 20f);
            _d2dContext.FillRectangle(yPill, pillBg);
            _d2dContext.DrawText(yText, _yLabelFormat, new RawRectF(yPill.Left, yPill.Top, yPill.Right - 4f, yPill.Bottom), pillText);
        }
    }

    private void RenderBoxZoomSelection(Point start, Point end)
    {
        if (_d2dContext is null)
            return;

        float left = (float)Math.Min(start.X, end.X);
        float top = (float)Math.Min(start.Y, end.Y);
        float right = (float)Math.Max(start.X, end.X);
        float bottom = (float)Math.Max(start.Y, end.Y);

        var rect = new RawRectF(left, top, right, bottom);
        var fill = GetOrCreateBrush(BrushesEnum.SelectionFill, new Vortice.Mathematics.Color4(0.22f, 0.74f, 0.97f, 0.18f));
        var border = GetOrCreateBrush(BrushesEnum.SelectionBorder, new Vortice.Mathematics.Color4(0.22f, 0.74f, 0.97f, 0.90f));
        _d2dContext.FillRectangle(rect, fill);
        _d2dContext.DrawRectangle(rect, border, 1.5f);
    }

    private void RenderToolTip(Vector2 min, Vector2 max, in ChartItem item)
    {
        if (_d2dContext is null || _tooltipLabelFormat is null)
            return;

        var xFormat = XValueDisplayFormat;
        var yFormat = YValueDisplayFormat;
        if (xFormat is null || yFormat is null)
            return;

        Rect plot = GetPlotRect();
        Point hp = _screenPixelMath.DataToPixel(item.XValue - _chartXOrigin, item.YValue, min, max, plot);
        if (!plot.Contains(hp))
            return;

        var tipTxtColor = RenderResource.Instance.TooltipTextColor;
        var tipBgColor = RenderResource.Instance.TooltipFillColor;
        var tipBorderColor = RenderResource.Instance.PlotBorderColor;
        var textBrush = GetOrCreateBrush(BrushesEnum.TooltipText, new Vortice.Mathematics.Color4(tipTxtColor.X, tipTxtColor.Y, tipTxtColor.Z, tipTxtColor.W));
        var markerHalo = GetOrCreateBrush(BrushesEnum.MarkerHalo, new Vortice.Mathematics.Color4(1f, 0.65f, 0.1f, 0.30f));
        var markerBrush = GetOrCreateBrush(BrushesEnum.MarkerFill, new Vortice.Mathematics.Color4(1f, 0.60f, 0.10f, 1f));
        var tooltipBg = GetOrCreateBrush(BrushesEnum.TooltipFill, new Vortice.Mathematics.Color4(tipBgColor.X, tipBgColor.Y, tipBgColor.Z, tipBgColor.W));
        var borderBrush = GetOrCreateBrush(BrushesEnum.PlotBorder, new Vortice.Mathematics.Color4(tipBorderColor.X, tipBorderColor.Y, tipBorderColor.Z, tipBorderColor.W));

        var center = new Vector2((float)hp.X, (float)hp.Y);
        _d2dContext.FillEllipse(new Ellipse(center, 10f, 10f), markerHalo);
        _d2dContext.FillEllipse(new Ellipse(center, 5f, 5f), markerBrush);

        double xSpan = Math.Max(0d, max.X - min.X);
        double ySpan = Math.Max(0d, max.Y - min.Y);
        string xLabel = xFormat.DataToText(item.XValue, xSpan);
        string yLabel = yFormat.DataToText(item.YValue, ySpan);
        string tip = $"{xFormat.Label}: {xLabel}\n{yFormat.Label}: {yLabel}\nSensor: {item.SenderID}";

        const float tipWidth = 210f;
        const float tipHeight = 64f;
        float tipLeft = hp.X + tipWidth + 16f > _backbufferWidth
            ? (float)hp.X - tipWidth - 12f
            : (float)hp.X + 12f;
        tipLeft = Math.Clamp(tipLeft, 6f, Math.Max(6f, _backbufferWidth - tipWidth - 6f));

        float tipTop = Math.Clamp((float)hp.Y - tipHeight * 0.5f, 6f, Math.Max(6f, _backbufferHeight - tipHeight - 6f));
        var tipRect = new RawRectF(tipLeft, tipTop, tipLeft + tipWidth, tipTop + tipHeight);

        _d2dContext.FillRectangle(tipRect, tooltipBg);
        _d2dContext.DrawRectangle(tipRect, borderBrush, 1f);
        _d2dContext.DrawText(
            tip,
            _tooltipLabelFormat,
            new RawRectF(tipRect.Left + 8f, tipRect.Top + 6f, tipRect.Right - 8f, tipRect.Bottom - 6f),
            textBrush);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _renderTimer.Stop();
        base.DestroyWindowCore(hwnd);
    }

    private void HandleThemeChanged()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            foreach (var brush in _brushesCache.Values)
                brush.Dispose();
            _brushesCache.Clear();

            if (_seriesBrushes is not null)
            {
                for (int i = 0; i < _seriesBrushes.Length; i++)
                    _seriesBrushes[i]?.Dispose();
                _seriesBrushes = null;
            }

            _sceneDirty = true;
            _overlayDirty = true;
        }));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            RenderResource.Instance.ThemeChanged -= HandleThemeChanged;
            DetachCollection();
            AttachRouter(null);
        }

        base.Dispose(disposing);
    }

    protected override void Cleanup()
    {
        _renderTimer.Stop();
        if (_d2dContext is not null)
            _d2dContext.Target = null;
        _context?.ClearState();

        foreach (var series in _seriesGpuData.Values)
            series.Dispose();
        _seriesGpuData.Clear();
        _seriesDrawOrder.Clear();
        _pendingChartAppends.Clear();

        _gridVisualBuffer?.Dispose();
        _constBuffer?.Dispose();
        ReleaseBackbufferResources();

        _gridPixelShader?.Dispose();
        _gridVertexShader?.Dispose();
        _pixelShader?.Dispose();
        _vertexShader?.Dispose();
        _inputLayout?.Dispose();
        _blend?.Dispose();
        _rasterizerState?.Dispose();

        foreach (var brush in _brushesCache.Values)
            brush.Dispose();
        _brushesCache.Clear();

        if (_seriesBrushes is not null)
        {
            for (int i = 0; i < _seriesBrushes.Length; i++)
                _seriesBrushes[i]?.Dispose();
            _seriesBrushes = null;
        }

        _tooltipLabelFormat?.Dispose();
        _yLabelFormat?.Dispose();
        _labelFormat?.Dispose();
        _d2dContext?.Dispose();
        _d2dFactory?.Dispose();
        _dwriteFactory?.Dispose();

        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();

        _gridVisualBuffer = null;
        _constBuffer = null;
        _gridPixelShader = null;
        _gridVertexShader = null;
        _pixelShader = null;
        _vertexShader = null;
        _inputLayout = null;
        _blend = null;
        _rasterizerState = null;
        _tooltipLabelFormat = null;
        _yLabelFormat = null;
        _labelFormat = null;
        _d2dContext = null;
        _d2dFactory = null;
        _dwriteFactory = null;
        _swapChain = null;
        _context = null;
        _device = null;
        _singleVertexBuffer[0] = null!;
        _singleConstBuffer[0] = null!;
    }
}
