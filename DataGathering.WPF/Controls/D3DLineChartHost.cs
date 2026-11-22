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
    private static readonly BitmapProperties1 TargetBitmapProperties = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
        dpiX: 96,
        dpiY: 96,
        BitmapOptions.Target | BitmapOptions.CannotDraw);

    private readonly ScreenPixelMath _screenPixelMath = new();
    private readonly DispatcherTimer _renderTimer;

    private ID3D11VertexShader? _gridVertexShader;
    private ID3D11PixelShader? _gridPixelShader;
    private ID2D1Bitmap1? _d2dTargetBitmap;

    protected Dictionary<string, (ID3D11Buffer Buffer, int Count)> _groupedVertexBuffers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _groupedVertexBufferCapacities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ChartItem>> _pendingChartAppends = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ChartItem>> _groupingScratch = new(StringComparer.Ordinal);

    // Reusable 1-element arrays to avoid per-frame allocations on D3D11 bindings
    protected readonly ID3D11Buffer[] _singleVertexBuffer = new ID3D11Buffer[1];
    protected readonly uint[] _singleStride = [VertexStrideBytes];
    protected readonly uint[] _singleOffset = [0u];
    protected readonly ID3D11Buffer[] _singleConstBuffer = new ID3D11Buffer[1];
    private readonly Vortice.Mathematics.Viewport[] _singleViewport = new Vortice.Mathematics.Viewport[1];
    private readonly RawRect[] _singleScissorRect = new RawRect[1];

    private bool _chartDataNeedsFullUpload = true;
    private bool _hasCachedBounds;
    private Vector2 _cachedDataMin = Vector2.Zero;
    private Vector2 _cachedDataMax = Vector2.One;

    protected double _chartXOrigin;
    private Memory<string> _chartLabels = Array.Empty<string>();
    private readonly HashSet<string> _chartLabelSet = new(StringComparer.Ordinal);
    private readonly Dictionary<BrushesEnum, ID2D1SolidColorBrush> _brushesCache = new();
    private ID2D1SolidColorBrush[]? _seriesBrushes;

    private ObservableCollection<ChartItem>? _subscribedCollection;

    protected Rect GetPlotRect()
    {
        double left = _chartPadding.Left;
        double top = _chartPadding.Top;
        double width = Math.Max(1d, _backbufferWidth - _chartPadding.Left - _chartPadding.Right);
        double height = Math.Max(1d, _backbufferHeight - _chartPadding.Top - _chartPadding.Bottom);
        return new Rect(left, top, width, height);
    }

    #region DependencyProperty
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

    private static void OnChartItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DLineChartHost host)
            host.AttachCollection(e.NewValue as ObservableCollection<ChartItem>);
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
        _needsRender = true;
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
        {
            HandleItemsAppended(e.AddedItems);
        }
        else
        {
            HandleCollectionReset();
        }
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
        _needsRender = true;

        bool labelsChanged = false;
        for (int i = 0; i < addedItems.Count; i++)
        {
            ChartItem item = addedItems[i];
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

        if (ChartItemCollection is null || ChartItemCollection.Count == 0)
            _hoveredIndex = null;
    }

    private void HandleCollectionReset()
    {
        _chartDirty = true;
        _needsRender = true;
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
                    host._needsRender = true;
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
            new PropertyMetadata(null, OnAxisFormatChanged));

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
            new PropertyMetadata(null, OnAxisFormatChanged));

    private static void OnAxisFormatChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DLineChartHost host)
            host._needsRender = true;
    }
    #endregion

    private Thickness _chartPadding { get; set; } = new(40, 40, 40, 40);
    private int _gridLines { get; init; } = 12;

    private Point _lastMousePosition;
    private int? _hoveredIndex;
    private float _zoomFactor = 1.0f;

    public float ZoomFactor
    {
        get => _zoomFactor;
        set
        {
            float clamped = Math.Clamp(value, 0.1f, 10f);
            if (_zoomFactor != clamped)
            {
                _zoomFactor = clamped;
                _needsRender = true;
            }
        }
    }

    protected virtual void HandleMouseWheel(int delta, int x, int y)
    {
        if (delta != 0)
            ZoomFactor *= delta > 0 ? 1.1f : 0.9f;
    }

    protected virtual Vector2 GetZoomCenter(Vector2 dataMin, Vector2 dataMax) => (dataMin + dataMax) * 0.5f;

    protected void GetViewBounds(Vector2 dataMin, Vector2 dataMax, out Vector2 viewMin, out Vector2 viewMax)
    {
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        Vector2 halfRange = (dataMax - dataMin) * (0.5f / _zoomFactor);
        viewMin = center - halfRange;
        viewMax = center + halfRange;
    }

    private void UpdateHoveredIndex()
    {
        int? previousHovered = _hoveredIndex;
        int? nextHovered = null;

        var collection = ChartItemCollection;
        if (collection is not null && collection.Count > 0)
        {
            Rect plot = GetPlotRect();
            if (plot.Contains(_lastMousePosition) && plot.Width > 0 && plot.Height > 0)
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

                    const double radiusPx = 10d;
                    double bestDistSq = radiusPx * radiusPx;
                    int bestIdx = -1;

                    for (int i = 0; i < collection.Count; i++)
                    {
                        ChartItem item = collection[i];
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
            _needsRender = true;
    }

    public D3DLineChartHost()
    {
        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
        MouseMove += (x, y) =>
        {
            _lastMousePosition = new Point(x, y);
            UpdateHoveredIndex();
        };
        PaintRequested += () => _needsRender = true;
        WindowReady += () =>
        {
            InitializeD3D(_hwndHost);
            ResizeSwapChain();
            _chartDataNeedsFullUpload = true;
            _hasCachedBounds = false;
            _chartDirty = true;
            _gridDirty = true;
            _needsRender = true;
            _renderTimer.Start();
        };
        MouseWheelAt += HandleMouseWheel;
        _renderTimer.Tick += (_, _) => RenderFrame();
    }

    private void InitializeD3D(nint hwnd)
    {
        var flags = DeviceCreationFlags.BgraSupport; // WPF interop-friendly
        Vortice.Direct3D.FeatureLevel[] requested = [Vortice.Direct3D.FeatureLevel.Level_11_1, Vortice.Direct3D.FeatureLevel.Level_11_0];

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
        _tooltipLabelFormat?.Dispose();

        _d2dFactory.GetDesktopDpi(out float dpiX, out _);

        const float baseFontSize = 14f;
        float scaleFactor = dpiX / 96f;
        float adjustedFontSize = baseFontSize * scaleFactor;

        _labelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", 12.0f + scaleFactor);
        _tooltipLabelFormat = _dwriteFactory.CreateTextFormat(
            "Segoe UI",
            Vortice.DirectWrite.FontWeight.SemiBold,
            Vortice.DirectWrite.FontStyle.Normal,
            Vortice.DirectWrite.FontStretch.UltraExpanded,
            adjustedFontSize);
    }

    private void CreateBackbufferResources()
    {
        if (_d2dContext is not null)
            _d2dContext.Target = null;
        _d2dTargetBitmap?.Dispose();
        _d2dTargetBitmap = null;

        _renderTargetView?.Dispose();
        _renderTargetView = null;

        if (_d2dFactory is null || _swapChain is null || _device is null || _context is null)
            return;

        using var backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        _renderTargetView = _device.CreateRenderTargetView(backBuffer);
        _backbufferWidth = (int)backBuffer.Description.Width;
        _backbufferHeight = (int)backBuffer.Description.Height;

        if (_d2dContext is not null)
        {
            using var surface = backBuffer.QueryInterface<IDXGISurface>();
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

        // Constant buffer (ChartCB)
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
        _needsRender = true;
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

        if (_d2dContext is not null)
            _d2dContext.Target = null;
        _d2dTargetBitmap?.Dispose();
        _d2dTargetBitmap = null;

        _context.ClearState();
        _renderTargetView?.Dispose();
        _renderTargetView = null;
        _context.Flush();

        _swapChain.ResizeBuffers(0, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None);
        CreateBackbufferResources();

        _gridDirty = true;
        _needsRender = true;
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
        }
        if (_gridDirty)
        {
            UploadGridToVb();
            _gridDirty = false;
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

    private void WriteChartItems(ID3D11Buffer buffer, IReadOnlyList<ChartItem> items, MapMode mapMode, int startIndex = 0)
    {
        var mapped = _context!.Map(buffer, 0, mapMode, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* dst = (float*)mapped.DataPointer + startIndex * 2;
            for (int i = 0; i < items.Count; i++)
            {
                ChartItem item = items[i];
                *dst++ = (float)(item.XValue - _chartXOrigin);
                *dst++ = item.YValue;
            }
        }
        _context.Unmap(buffer, 0);
    }

    private void UploadChartToVb()
    {
        var collection = ChartItemCollection;
        if (_context is null || _device is null)
            return;

        foreach (var (buffer, _) in _groupedVertexBuffers.Values)
            buffer.Dispose();
        _groupedVertexBuffers.Clear();
        _groupedVertexBufferCapacities.Clear();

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
            int count = items.Count;
            if (count == 0)
                continue;

            int capacity = GetVertexBufferCapacity(count);
            var buffer = CreateVertexBuffer(capacity);
            WriteChartItems(buffer, items, MapMode.WriteDiscard);
            _groupedVertexBuffers.Add(senderId, (buffer, count));
            _groupedVertexBufferCapacities.Add(senderId, capacity);
            items.Clear();
        }
    }

    protected virtual void OnChartXOriginChanged(double oldOrigin, double newOrigin)
    {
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

            if (!_groupedVertexBuffers.TryGetValue(senderId, out var group))
            {
                int capacity = GetVertexBufferCapacity(appendedItems.Count);
                var buffer = CreateVertexBuffer(capacity);
                WriteChartItems(buffer, appendedItems, MapMode.WriteDiscard);
                _groupedVertexBuffers.Add(senderId, (buffer, appendedItems.Count));
                _groupedVertexBufferCapacities.Add(senderId, capacity);
                continue;
            }

            int requiredCount = checked(group.Count + appendedItems.Count);
            int capacityForGroup = _groupedVertexBufferCapacities[senderId];
            if (requiredCount <= capacityForGroup)
            {
                WriteChartItems(group.Buffer, appendedItems, MapMode.WriteNoOverwrite, group.Count);
                _groupedVertexBuffers[senderId] = (group.Buffer, requiredCount);
                continue;
            }

            var allItems = new List<ChartItem>(requiredCount);
            for (int i = 0; i < collection.Count; i++)
            {
                ChartItem item = collection[i];
                if (string.Equals(item.SenderID ?? string.Empty, senderId, StringComparison.Ordinal))
                    allItems.Add(item);
            }

            int newCapacity = GetVertexBufferCapacity(allItems.Count);
            var expandedBuffer = CreateVertexBuffer(newCapacity);
            WriteChartItems(expandedBuffer, allItems, MapMode.WriteDiscard);
            group.Buffer.Dispose();
            _groupedVertexBuffers[senderId] = (expandedBuffer, allItems.Count);
            _groupedVertexBufferCapacities[senderId] = newCapacity;
        }

        if (min.X == max.X) max.X = min.X + 1f;
        if (min.Y == max.Y) max.Y = min.Y + 1f;
        _cachedDataMin = min;
        _cachedDataMax = max;
        _hasCachedBounds = true;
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

        int colorIndex = 0;
        var lineColors = RenderResource.Instance.LineColors;
        foreach (var (_, (vb, count)) in _groupedVertexBuffers)
        {
            if (count == 0)
                continue;

            var color = lineColors[colorIndex % lineColors.Length];
            UpdateConstants(min, max, color);
            _singleVertexBuffer[0] = vb;
            _context.IASetVertexBuffers(0, _singleVertexBuffer, _singleStride, _singleOffset);
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            _context.VSSetShader(_vertexShader);
            _context.PSSetShader(_pixelShader);
            _context.VSSetConstantBuffers(0, _singleConstBuffer);
            _context.PSSetConstantBuffers(0, _singleConstBuffer);
            _context.Draw((uint)count, 0);
            colorIndex++;
        }
    }

    protected virtual void RenderFrame()
    {
        if (_swapChain is null || _renderTargetView is null || _context is null)
            return;

        bool hasPendingWork = _chartDirty || _gridDirty || _needsRender;
        if (!_ignoreDirty && !hasPendingWork)
            return;

        EnsureVertexBuffers();
        GetDataBounds(out var min, out var max);
        UpdateConstants(min, max, RenderResource.Instance.LineColors[0]);

        _context.OMSetRenderTargets(_renderTargetView);
        Vector4 clear = RenderResource.Instance.ClearColor;
        _context.ClearRenderTargetView(_renderTargetView, new Vortice.Mathematics.Color4(clear.X, clear.Y, clear.Z, clear.W));

        _context.RSSetState(_rasterizerState);
        _context.OMSetBlendState(_blend);
        if (_constBuffer is null)
            return;

        if (_gridVisualBuffer is not null)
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

        if (_d2dContext is not null && _d2dTargetBitmap is not null)
        {
            _d2dContext.Target = _d2dTargetBitmap;
            _d2dContext.BeginDraw();

            GetViewBounds(min, max, out var viewMin, out var viewMax);
            RenderOverlayWithLabels(viewMin, viewMax);

            var collection = ChartItemCollection;
            if (_hoveredIndex is int hoveredIdx && collection is not null && hoveredIdx >= 0 && hoveredIdx < collection.Count)
            {
                ChartItem hoverItem = collection[hoveredIdx];
                RenderToolTip(viewMin, viewMax, in hoverItem);
            }

            _d2dContext.EndDraw();
            _d2dContext.Target = null;
        }

        _swapChain.Present(1, PresentFlags.None);
        _needsRender = false;
    }

    private ID2D1SolidColorBrush GetOrCreateThemeTextBrush(BrushesEnum key)
    {
        if (!_brushesCache.TryGetValue(key, out var brush))
        {
            var currentTheme = Application.Current?.ThemeMode == ThemeMode.Dark
                ? System.Windows.Media.Colors.Black
                : System.Windows.Media.Colors.White;
            brush = _d2dContext!.CreateSolidColorBrush(
                new Vortice.Mathematics.Color4(currentTheme.R / 255f, currentTheme.G / 255f, currentTheme.B / 255f, 1f));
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

        var size = _d2dTargetBitmap.PixelSize;
        float width = size.Width;
        float height = size.Height;
        var chartRect = new Vortice.Mathematics.Rect(40, 40, Math.Max(1f, width - 80), Math.Max(1f, height - 80));

        var brushText = GetOrCreateThemeTextBrush(BrushesEnum.Text);

        var xFormat = XValueDisplayFormat;
        var yFormat = YValueDisplayFormat;
        if (_labelFormat is not null && xFormat is not null && yFormat is not null)
        {
            const int labelSteps = VertexStrideBytes;
            float minX = viewMin.X;
            float maxX = viewMax.X;
            float minY = viewMin.Y;
            float maxY = viewMax.Y;

            for (int i = 0; i <= labelSteps; i++)
            {
                float norm = i / (float)labelSteps;
                float xVal = minX + norm * (maxX - minX);
                float yVal = minY + norm * (maxY - minY);

                float x = chartRect.Left + norm * (chartRect.Right - chartRect.Left);
                float y = chartRect.Bottom - norm * (chartRect.Bottom - chartRect.Top);

                string xLabel = xFormat.DataToText(_chartXOrigin + xVal);
                string yLabel = yFormat.DataToText(yVal);

                _d2dContext.DrawText(
                    xLabel,
                    _labelFormat,
                    new Vortice.Mathematics.Rect(x - 20, chartRect.Bottom + 5, x + 20, chartRect.Bottom + 25),
                    brushText);

                _d2dContext.DrawText(
                    yLabel,
                    _labelFormat,
                    new Vortice.Mathematics.Rect(chartRect.Left - 40, y - 10, chartRect.Left + 55, y + 10),
                    brushText);
            }
        }

        if (_chartLabels.Length == 0 || _tooltipLabelFormat is null)
            return;

        if (!_brushesCache.TryGetValue(BrushesEnum.Background, out var legendBg))
        {
            legendBg = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(0.3f, 0.3f, 0.3f, 0.8f));
            _brushesCache[BrushesEnum.Background] = legendBg;
        }

        var legendRect = new RawRectF(
            chartRect.Right - 180,
            chartRect.Bottom - 40 * _chartLabels.Length - 10,
            chartRect.Right + 50,
            chartRect.Bottom - 60);

        _d2dContext.FillRectangle(legendRect, legendBg);

        var seriesBrushes = GetOrCreateSeriesBrushes();
        var labelsSpan = _chartLabels.Span;
        for (int i = 0; i < labelsSpan.Length; i++)
        {
            var legendBrush = seriesBrushes[i % seriesBrushes.Length];
            var legendTextRect = new RawRectF(
                legendRect.Left + 5,
                legendRect.Top + 5 + i * 20,
                legendRect.Right + 5,
                legendRect.Top + i * 20);
            _d2dContext.FillRectangle(
                new RawRectF(legendTextRect.Left, legendTextRect.Top, legendTextRect.Left + 15, legendTextRect.Top + 15),
                legendBrush);
            _d2dContext.DrawText("\t" + labelsSpan[i], _tooltipLabelFormat, legendTextRect, brushText);
        }
    }

    private void RenderToolTip(Vector2 min, Vector2 max, in ChartItem item)
    {
        if (_d2dContext is null || _tooltipLabelFormat is null)
            return;

        var xFormat = XValueDisplayFormat;
        var yFormat = YValueDisplayFormat;
        if (xFormat is null || yFormat is null)
            return;

        var textBrush = GetOrCreateThemeTextBrush(BrushesEnum.TooltipBackground);

        if (!_brushesCache.TryGetValue(BrushesEnum.MarkerFill, out var markerBrush))
        {
            markerBrush = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(1f, 0.5f, 0f, 1f));
            _brushesCache[BrushesEnum.MarkerFill] = markerBrush;
        }

        if (!_brushesCache.TryGetValue(BrushesEnum.TooltipFill, out var tooltipBg))
        {
            tooltipBg = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(0f, 0f, 0f, 1f));
            _brushesCache[BrushesEnum.TooltipFill] = tooltipBg;
        }

        Rect plot = GetPlotRect();
        Point hp = _screenPixelMath.DataToPixel(item.XValue - _chartXOrigin, item.YValue, min, max, plot);
        if (!plot.Contains(hp))
            return;

        _d2dContext.FillEllipse(new Ellipse(new Vector2((float)hp.X, (float)hp.Y), 8f, 8f), markerBrush);
        string xLabel = xFormat.DataToText(item.XValue);
        string yLabel = yFormat.DataToText(item.YValue);
        string tip = $"{xFormat.Label}: {xLabel}\n{yFormat.Label}: {yLabel}\nSender:{item.SenderID}";

        RawRectF tipRect = hp.X + 250 > _backbufferWidth
            ? new RawRectF((float)hp.X - 200, (float)hp.Y - 32, (float)hp.X - 8, (float)hp.Y + 28)
            : new RawRectF((float)hp.X + 8, (float)hp.Y - 32, (float)hp.X + 190, (float)hp.Y + 28);

        _d2dContext.FillRectangle(tipRect, tooltipBg);
        _d2dContext.DrawText(tip, _tooltipLabelFormat, tipRect, textBrush);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _renderTimer.Stop();
        base.DestroyWindowCore(hwnd);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            DetachCollection();

        base.Dispose(disposing);
    }

    protected override void Cleanup()
    {
        _renderTimer.Stop();
        if (_d2dContext is not null)
            _d2dContext.Target = null;
        _context?.ClearState();

        foreach (var (buffer, _) in _groupedVertexBuffers.Values)
            buffer.Dispose();
        _groupedVertexBuffers.Clear();
        _groupedVertexBufferCapacities.Clear();
        _pendingChartAppends.Clear();

        _gridVisualBuffer?.Dispose();
        _constBuffer?.Dispose();
        _renderTargetView?.Dispose();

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

        _d2dTargetBitmap?.Dispose();
        _tooltipLabelFormat?.Dispose();
        _labelFormat?.Dispose();
        _d2dContext?.Dispose();
        _d2dFactory?.Dispose();
        _dwriteFactory?.Dispose();

        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();

        _d2dTargetBitmap = null;
        _gridVisualBuffer = null;
        _constBuffer = null;
        _renderTargetView = null;
        _gridPixelShader = null;
        _gridVertexShader = null;
        _pixelShader = null;
        _vertexShader = null;
        _inputLayout = null;
        _blend = null;
        _rasterizerState = null;
        _tooltipLabelFormat = null;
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
