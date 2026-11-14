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
    readonly ScreenPixelMath _screenPixelMath = new ScreenPixelMath();
    private readonly DispatcherTimer _renderTimer;

    private ID3D11VertexShader? _gridVertexShader;
    private ID3D11PixelShader? _gridPixelShader;
    protected Dictionary<string, (ID3D11Buffer Buffer, int Count)> _groupedVertexBuffers = new();
    private readonly Dictionary<string, int> _groupedVertexBufferCapacities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<ChartItem>> _pendingChartAppends = new(StringComparer.Ordinal);
    private bool _chartDataNeedsFullUpload = true;
    protected double _chartXOrigin;
    private Memory<string> _chartLabels = new string[0];
    private readonly HashSet<string> _chartLabelSet = new(StringComparer.Ordinal);
    private Dictionary<BrushesEnum, ID2D1SolidColorBrush> _brushesCache = new();

    protected Rect GetPlotRect()
    {
        var L = _chartPadding.Left;
        var T = _chartPadding.Top;
        var W = Math.Max(1f, _backbufferWidth - _chartPadding.Left - _chartPadding.Right);
        var H = Math.Max(1f, _backbufferHeight - _chartPadding.Top - _chartPadding.Bottom);
        return new Rect((float)L, (float)T, (float)W, (float)H);
    }

    #region DependencyProperty
    public ObservableCollection<ChartItem> ChartItemCollection
    {
        get => (ObservableCollection<ChartItem>)GetValue(ChartItemCollectionProperty);
        set => SetValue(ChartItemCollectionProperty, value);
    }

    public static readonly DependencyProperty ChartItemCollectionProperty =
        DependencyProperty.Register(nameof(ChartItemCollection), typeof(ObservableCollection<ChartItem>),
            typeof(D3DLineChartHost),
            new PropertyMetadata(new ObservableCollection<ChartItem>(), OnChartItemsChanged));

    private static void OnChartItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DLineChartHost host)
        {
            if (e.OldValue is ObservableCollection<ChartItem> oldC)
                oldC.CollectionChanged -= host.OnCollectionChanged;
            host._chartLabelSet.Clear();
            if (e.NewValue is ObservableCollection<ChartItem> newC)
            {
                newC.CollectionChanged += host.OnCollectionChanged;
                host._chartLabelSet.UnionWith(newC.Select(i => i.SenderID));
                host._chartLabels = host._chartLabelSet.ToArray();
            }
            else
            {
                host._chartLabels = Array.Empty<string>();
            }
            host._hoveredIndex = null;
            host._pendingChartAppends.Clear();
            host._chartDataNeedsFullUpload = true;
            host._chartDirty = true;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _chartDirty = true;
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
        {
            bool labelsChanged = false;
            foreach (ChartItem item in e.NewItems)
            {
                labelsChanged |= _chartLabelSet.Add(item.SenderID);
                if (item.XValue < _chartXOrigin)
                {
                    _chartDataNeedsFullUpload = true;
                    _pendingChartAppends.Clear();
                }
                if (!_chartDataNeedsFullUpload)
                {
                    if (!_pendingChartAppends.TryGetValue(item.SenderID, out var pending))
                    {
                        pending = new List<ChartItem>();
                        _pendingChartAppends.Add(item.SenderID, pending);
                    }
                    pending.Add(item);
                }
            }

            if (labelsChanged)
                _chartLabels = _chartLabelSet.ToArray();
        }
        else
        {
            _chartLabelSet.Clear();
            _chartLabelSet.UnionWith(ChartItemCollection.Select(i => i.SenderID));
            _chartLabels = _chartLabelSet.ToArray();
            _pendingChartAppends.Clear();
            _chartDataNeedsFullUpload = true;
        }

        if (ChartItemCollection.Count == 0)
            _hoveredIndex = null;
    }



    public bool RenderIndependantlyFromDataFlow
    {
        get { return (bool)GetValue(RenderIndependantlyFromDataFlowProperty); }
        set { SetValue(RenderIndependantlyFromDataFlowProperty, value); }
    }

    // Using a DependencyProperty as the backing store for RenderIndependantlyFromDataFlow.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty RenderIndependantlyFromDataFlowProperty =
        DependencyProperty.Register("RenderIndependantlyFromDataFlow", typeof(bool), typeof(D3DLineChartHost), new PropertyMetadata(false, new PropertyChangedCallback((o, e) =>
        {
            if (o is D3DLineChartHost host)
                host._ignoreDirty = (bool)e.NewValue;
        })));




    public IAxisPreprocessor XValueDisplayFormat
    {
        get { return (IAxisPreprocessor)GetValue(XValueDisplayFormatProperty); }
        set { SetValue(XValueDisplayFormatProperty, value); }
    }

    // Using a DependencyProperty as the backing store for XValueDisplayFormat.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty XValueDisplayFormatProperty =
        DependencyProperty.Register("XValueDisplayFormat", typeof(IAxisPreprocessor), typeof(D3DLineChartHost), new PropertyMetadata(null));




    public IAxisPreprocessor YValueDisplayFormat
    {
        get { return (IAxisPreprocessor)GetValue(YValueDisplayFormatProperty); }
        set { SetValue(YValueDisplayFormatProperty, value); }
    }

    // Using a DependencyProperty as the backing store for YValueDisplayFormat.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty YValueDisplayFormatProperty =
        DependencyProperty.Register("YValueDisplayFormat", typeof(IAxisPreprocessor), typeof(D3DLineChartHost), new PropertyMetadata(null));



    #endregion

    private Thickness _chartPadding { get; set; } = new Thickness(40, 40, 40, 40);
    private int _gridLines { get; init; } = 12;

    private Point _lastMousePosition;
    private int? _hoveredIndex;
    private float _zoomFactor = 1.0f;
    public float ZoomFactor
    {
        get => _zoomFactor;
        set
        {
            _zoomFactor = Math.Clamp(value, 0.1f, 10f);
            _chartDirty = true; // trigger vertex buffer rebuild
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
        _hoveredIndex = null;
        if (ChartItemCollection == null || ChartItemCollection.Count == 0)
            return;
        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var min, out var max);
        Rect plot = GetPlotRect();

        // Only consider hits inside the plot area
        if (!plot.Contains(_lastMousePosition))
            return;

        // Radius in pixels (optionally scale by DPI if you have it)
        float radiusPx = 10f;
        float bestDistSq = radiusPx * radiusPx;
        int bestIdx = -1;

        for (int i = 0; i < ChartItemCollection.Count; i++)
        {
            var p = _screenPixelMath.DataToPixel(ChartItemCollection[i].XValue - _chartXOrigin, ChartItemCollection[i].YValue, min, max, plot);
            var dx = p.X - _lastMousePosition.X;
            var dy = p.Y - _lastMousePosition.Y;
            var d2 = dx * dx + dy * dy;

            if (d2 <= bestDistSq)
            {
                bestDistSq = (float)d2;
                bestIdx = i;
            }
        }

        _hoveredIndex = bestIdx >= 0 ? bestIdx : null;
    }

    public D3DLineChartHost()
    {
        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        SizeChanged += (obj, arg) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
        MouseMove += (x, y) =>
        {
            _lastMousePosition = new Point(x, y);
            UpdateHoveredIndex();
        };
        WindowReady += () =>
        {
            InitializeD3D(_hwndHost);
            ResizeSwapChain();
            _renderTimer.Start();
        };
        MouseWheelAt += HandleMouseWheel;
        _renderTimer.Tick += (obj, arg) => RenderFrame();
    }

    private void InitializeD3D(nint hwnd)
    {
        var flags = DeviceCreationFlags.BgraSupport; // WPF interop-friendly
        Vortice.Direct3D.FeatureLevel[] requested = { Vortice.Direct3D.FeatureLevel.Level_11_1, Vortice.Direct3D.FeatureLevel.Level_11_0 };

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
        // DWrite for text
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
        // Create text formats
        //Need to adjust to user settings
        _d2dFactory.GetDesktopDpi(out float dpiX, out float dpiY);

        float baseFontSize = 14f; // in DIPs at 96 DPI
        float scaleFactor = dpiX / 96f;// same for X and Y in most cases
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
        _renderTargetView?.Dispose();
        if (_d2dFactory is null || _swapChain is null || _device is null || _context is null)
            return;
        using var bb = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        _renderTargetView = _device.CreateRenderTargetView(bb);
        _backbufferWidth = (int)bb.Description.Width;
        _backbufferHeight = (int)bb.Description.Height;

        var viewport = new Vortice.Mathematics.Viewport(0, 0, _backbufferWidth, _backbufferHeight, 0, 1);
        _context.RSSetViewports(new[] { viewport });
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
        // Compile shaders
        ReadOnlyMemory<byte> vsCode = CompileBytecode("VsSource2.hlsl", "main", "vs_5_0");
        ReadOnlyMemory<byte> psCode = CompileBytecode("PsSource.hlsl", "main", "ps_5_0");
        ReadOnlyMemory<byte> psgCode = CompileBytecode("PsSource.hlsl", "main", "ps_5_0");
        ReadOnlyMemory<byte> vsgCode = CompileBytecode("VsGridSource.hlsl", "main", "vs_5_0");

        if (_device is null)
            return;
        _vertexShader = _device.CreateVertexShader(vsCode.ToArray());
        _pixelShader = _device.CreatePixelShader(psCode.ToArray());
        _gridVertexShader = _device.CreateVertexShader(vsgCode.ToArray());
        _gridPixelShader = _device.CreatePixelShader(psgCode.ToArray());

        var elems = new[]
        {
            new Vortice.Direct3D11.InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0)
        };
        _inputLayout = _device.CreateInputLayout(elems, vsCode.ToArray());

        // Constant buffer (ChartCB)
        // DataMin(2)+DataMax(2)+ChartRectPx(4)+TargetSize(2)+pad(2)+LineColor(4)+GridColor(4)=20 → round to 24
        const int CBFloatCount = 24;
        _constBuffer = _device.CreateBuffer(new BufferDescription(
            CBFloatCount * sizeof(float),
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));

        // Rasterizer
        var rsDesc = RasterizerDescription.CullNone;
        rsDesc.FillMode = Vortice.Direct3D11.FillMode.Solid;
        rsDesc.MultisampleEnable = true;
        rsDesc.AntialiasedLineEnable = true; // Enable anti-aliased lines

        _rasterizerState = _device.CreateRasterizerState(rsDesc);

        // Blend (alpha)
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
    }

    private void ResizeSwapChain()
    {
        if (_swapChain is null || _hwndHost == nint.Zero || _context is null) return;

        int width = 1, height = 1;
        if (GetClientRect(_hwndHost, out var rc))
        {
            width = Math.Max(1, rc.Right - rc.Left);
            height = Math.Max(1, rc.Bottom - rc.Top);
        }

        if (width == _backbufferWidth && height == _backbufferHeight) return;

        _context.ClearState();
        _renderTargetView?.Dispose();

        _swapChain.ResizeBuffers(0, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None);
        CreateBackbufferResources();

        _gridDirty = true; // grid depends on pixel size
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

    private int GetVertexBufferCapacity(int count) =>
        Math.Max(256, count > int.MaxValue / 2 ? count : count * 2);

    private ID3D11Buffer CreateVertexBuffer(int capacity)
    {
        return _device!.CreateBuffer(new BufferDescription(
            checked((uint)(capacity * sizeof(float) * 2)),
            BindFlags.VertexBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
    }

    private void WriteChartItems(ID3D11Buffer buffer, IEnumerable<ChartItem> items, MapMode mapMode, int startIndex = 0)
    {
        var mapped = _context!.Map(buffer, 0, mapMode, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* dst = (float*)mapped.DataPointer + startIndex * 2;
            foreach (var item in items)
            {
                *dst++ = (float)(item.XValue - _chartXOrigin);
                *dst++ = item.YValue;
            }
        }
        _context.Unmap(buffer, 0);
    }

    private void UploadChartToVb()
    {
        if (ChartItemCollection is null || _context is null || _device is null)
            return;

        double oldOrigin = _chartXOrigin;
        _chartXOrigin = ChartItemCollection.Count == 0 ? 0d : ChartItemCollection.Min(item => item.XValue);
        OnChartXOriginChanged(oldOrigin, _chartXOrigin);

        var groups = ChartItemCollection
            .GroupBy(item => item.SenderID)
            .ToDictionary(group => group.Key, group => group.ToList());

        foreach (var (buffer, _) in _groupedVertexBuffers.Values)
            buffer.Dispose();
        _groupedVertexBuffers.Clear();
        _groupedVertexBufferCapacities.Clear();

        foreach (var (senderId, items) in groups)
        {
            int count = items.Count;
            int capacity = GetVertexBufferCapacity(count);
            var buffer = CreateVertexBuffer(capacity);
            WriteChartItems(buffer, items, MapMode.WriteDiscard);
            _groupedVertexBuffers.Add(senderId, (buffer, count));
            _groupedVertexBufferCapacities.Add(senderId, capacity);
        }
    }

    protected virtual void OnChartXOriginChanged(double oldOrigin, double newOrigin)
    {
    }

    private void UploadChartAppends()
    {
        if (ChartItemCollection is null || _context is null || _device is null)
            return;

        foreach (var (senderId, appendedItems) in _pendingChartAppends)
        {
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

            var allItems = ChartItemCollection.Where(item => item.SenderID == senderId).ToArray();
            int newCapacity = GetVertexBufferCapacity(allItems.Length);
            var expandedBuffer = CreateVertexBuffer(newCapacity);
            WriteChartItems(expandedBuffer, allItems, MapMode.WriteDiscard);
            group.Buffer.Dispose();
            _groupedVertexBuffers[senderId] = (expandedBuffer, allItems.Length);
            _groupedVertexBufferCapacities[senderId] = newCapacity;
        }
    }

    private void UploadGridToVb()
    {
        // Build grid in pixel coordinates (the VSGrid maps px -> NDC)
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
        // (n+1) vertical + (n+1) horizontal lines, each 2 vertices
        int lines = (n + 1) * 2;
        int verts = lines * 2;

        int sizeBytes = verts * sizeof(float) * 2;
        if (_gridVisualBuffer == null || _gridVisualBuffer.Description.ByteWidth < sizeBytes)
        {
            _gridVisualBuffer?.Dispose();
            _gridVisualBuffer = _device.CreateBuffer(new BufferDescription(
                (uint)sizeBytes, BindFlags.VertexBuffer,
                ResourceUsage.Dynamic, CpuAccessFlags.Write));
        }

        var box = _context.Map(_gridVisualBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* v = (float*)box.DataPointer;
            // vertical
            for (int i = 0; i <= n; i++)
            {
                float x = L + i * (R - L) / n;
                *v++ = x; *v++ = T;
                *v++ = x; *v++ = B;
            }
            // horizontal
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
        if (_constBuffer is null)
            return;
        // Pack constants into the CB exactly as HLSL expects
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
            // DataMin (2), DataMax (2)
            //*f++ = dataMin.X; *f++ = dataMin.Y;
            //*f++ = dataMax.X; *f++ = dataMax.Y;

            *f++ = zoomedMin.X; *f++ = zoomedMin.Y;
            *f++ = zoomedMax.X; *f++ = zoomedMax.Y;


            // ChartRectPx (4)
            *f++ = L; *f++ = T; *f++ = W; *f++ = H;
            // TargetSize (2) + pad(2)
            *f++ = _backbufferWidth; *f++ = _backbufferHeight;
            *f++ = 0; *f++ = 0;
            // LineColor (4)
            *f++ = lineColor.X; *f++ = lineColor.Y; *f++ = lineColor.Z; *f++ = lineColor.W;
            // GridColor (4)
            *f++ = RenderResource.Instance.GridColor.X; *f++ = RenderResource.Instance.GridColor.Y; *f++ = RenderResource.Instance.GridColor.Z; *f++ = RenderResource.Instance.GridColor.W;


            *f++ = GetLineThickness();
            *f++ = 0f; *f++ = 0f; *f++ = 0f;
        }
        _context.Unmap(_constBuffer, 0);
    }

    protected void GetDataBounds(out Vector2 min, out Vector2 max)
    {
        min = new Vector2(float.MaxValue, float.MaxValue);
        max = new Vector2(float.MinValue, float.MinValue);

        var list = ChartItemCollection;
        if (list == null || list.Count == 0)
        {
            min = new Vector2(0, 0);
            max = new Vector2(1, 1);
            return;
        }

        for (int i = 0; i < list.Count; i++)
        {
            float x = (float)(list[i].XValue - _chartXOrigin);
            var y = list[i].YValue;
            if (x < min.X) min.X = x;
            if (y < min.Y) min.Y = y;
            if (x > max.X) max.X = x;
            if (y > max.Y) max.Y = y;
        }
        if (min.X == max.X) max.X = min.X + 1;
        if (min.Y == max.Y) max.Y = min.Y + 1;
    }

    protected virtual float GetLineThickness() => 1f;

    protected virtual void DrawChartLines(Vector2 min, Vector2 max)
    {
        if (_context is null || _constBuffer is null)
            return;

        int stride = sizeof(float) * 2;
        int colorIndex = 0;
        foreach (var (_, (vb, count)) in _groupedVertexBuffers)
        {
            if (count == 0)
                continue;

            var color = RenderResource.Instance.LineColors[colorIndex % RenderResource.Instance.LineColors.Length];
            UpdateConstants(min, max, color);
            _context.IASetVertexBuffers(0, [vb], [(uint)stride], [0]);
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            _context.VSSetShader(_vertexShader);
            _context.PSSetShader(_pixelShader);
            _context.VSSetConstantBuffers(0, [_constBuffer]);
            _context.PSSetConstantBuffers(0, [_constBuffer]);
            _context.Draw((uint)count, 0);
            colorIndex++;
        }
    }

    protected virtual void RenderFrame()
    {
        if (_swapChain == null || _renderTargetView == null || _context is null) return;
        if (_ignoreDirty && !_chartDirty && !_gridDirty)
        {
            // Still need to render for tooltip updates
            if (_hoveredIndex is null)
                return;
        }
        else if ((ChartItemCollection == null || ChartItemCollection.Count == 0) && !_chartDirty)
            return;

        EnsureVertexBuffers();
        GetDataBounds(out var min, out var max);
        UpdateConstants(min, max, RenderResource.Instance.LineColors[0]);

        // Clear
        _context.OMSetRenderTargets(_renderTargetView);
        _context.ClearRenderTargetView(_renderTargetView, new Vortice.Mathematics.Color4(RenderResource.Instance.ClearColor.X, RenderResource.Instance.ClearColor.Y, RenderResource.Instance.ClearColor.Z, RenderResource.Instance.ClearColor.W));

        _context.RSSetState(_rasterizerState);
        _context.OMSetBlendState(_blend);
        if (_constBuffer is null)
            return;
        int stride = sizeof(float) * 2;
        // Draw grid
        if (_gridVisualBuffer is not null)
        {
            int offset = 0;
            _context.IASetInputLayout(_inputLayout);
            _context.IASetVertexBuffers(0, [_gridVisualBuffer], [(uint)stride], new[] { (uint)offset });
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineList);
            _context.VSSetShader(_gridVertexShader);
            _context.PSSetShader(_gridPixelShader);
            _context.VSSetConstantBuffers(0, [_constBuffer]);
            _context.PSSetConstantBuffers(0, [_constBuffer]);

            int gridLineCount = (Math.Max(1, _gridLines) + 1) * 2;
            int vertexCount = gridLineCount * 2;
            _context.Draw((uint)vertexCount, 0);
        }


        DrawChartLines(min, max);

        // --- D2D overlay for labels ---
        using (var surface = _swapChain.GetBuffer<IDXGISurface>(0))
        {
            RenderOvberlayWithLabels(ref stride, ref min, ref max, surface);
            GetViewBounds(min, max, out var viewMin, out var viewMax);
            //Tooltip
            if (_hoveredIndex is not null && ChartItemCollection[_hoveredIndex.Value] is ChartItem hoveritem)
                RenderToolTip(ref viewMin, ref viewMax, ref hoveritem);

            _d2dContext.EndDraw();
            _d2dContext.Target = null; // detach
        }

        // --- Present ---
        _swapChain.Present(1, PresentFlags.None);
    }

    private void RenderOvberlayWithLabels(ref int stride, ref Vector2 min, ref Vector2 max, IDXGISurface surface)
    {
        // Wrap backbuffer into a D2D bitmap target
        var bmpProps = new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
            dpiX: 96,
            dpiY: 96,
            BitmapOptions.Target | BitmapOptions.CannotDraw);

        if (_d2dContext is null)
            return;

        using var d2dTarget = _d2dContext.CreateBitmapFromDxgiSurface(surface, bmpProps);
        _d2dContext.Target = d2dTarget;

        _d2dContext.BeginDraw();

        float minX = float.MaxValue;
        float maxX = float.MinValue;
        float minY = float.MaxValue;
        float maxY = float.MinValue;

        foreach (var item in ChartItemCollection)
        {
            float relativeX = (float)(item.XValue - _chartXOrigin);
            if (relativeX < minX) minX = relativeX;
            if (relativeX > maxX) maxX = relativeX;
            if (item.YValue < minY) minY = item.YValue;
            if (item.YValue > maxY) maxY = item.YValue;
        }

        // Avoid zero range
        if (minX == maxX) maxX += 1;
        if (minY == maxY) maxY += 1;
        GetViewBounds(new Vector2(minX, minY), new Vector2(maxX, maxY), out var viewMin, out var viewMax);
        minX = viewMin.X;
        maxX = viewMax.X;
        minY = viewMin.Y;
        maxY = viewMax.Y;

        var size = d2dTarget.PixelSize;
        float width = size.Width;
        float height = size.Height;
        var chartRect = new Vortice.Mathematics.Rect(40, 40, width - 80, height - 80);

        _brushesCache.TryGetValue(BrushesEnum.Text, out var _brushText);

        if (_brushText is null)
        {
            var currentTheme = Application.Current.ThemeMode == ThemeMode.Dark ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White;
            _brushText = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(currentTheme.R, currentTheme.G, currentTheme.B, 1f));
            _brushesCache[BrushesEnum.Text] = _brushText;
        }

        for (int i = 0; i <= stride; i++)
        {
            float norm = i / (float)stride;
            float xVal = minX + norm * (maxX - minX);
            float yVal = minY + norm * (maxY - minY);

            float x = chartRect.Left + norm * (chartRect.Right - chartRect.Left);
            float y = chartRect.Bottom - norm * (chartRect.Bottom - chartRect.Top);

            string xLabel = XValueDisplayFormat.DataToText(_chartXOrigin + xVal);
            var yLabel = YValueDisplayFormat.DataToText(yVal);

            if (_labelFormat is null || _brushText is null)
                return;

            _d2dContext.DrawText(xLabel, _labelFormat,
                new Vortice.Mathematics.Rect(x - 20, chartRect.Bottom + 5, x + 20, chartRect.Bottom + 25),
                _brushText);

            _d2dContext.DrawText(yLabel, _labelFormat,
                new Vortice.Mathematics.Rect(chartRect.Left - 40, y - 10, chartRect.Left + 55, y + 10),
                _brushText);
        }

        //Add Legend to the chart on the right bottom side
        _brushesCache.TryGetValue(BrushesEnum.Background, out var legendBg);
        if (legendBg is null)
        {
            var currentTheme = Application.Current.ThemeMode == ThemeMode.Dark ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White;
            legendBg = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(0.3f, 0.3f, 0.3f, 0.8f));
            _brushesCache[BrushesEnum.Background] = legendBg;
        }

        var legendRect = new RawRectF(
            chartRect.Right - 180,
            chartRect.Bottom - 40 * _chartLabels.Length - 10,
            chartRect.Right + 50,
            chartRect.Bottom - 60);

        _d2dContext.FillRectangle(legendRect, legendBg);
        if (_tooltipLabelFormat is null || _brushText is null)
            return;
        int legendIndex = 0;
        for (int i = 0; i < _chartLabels.Length; i++)
        {
            var color = RenderResource.Instance.LineColors[legendIndex % RenderResource.Instance.LineColors.Length];
            using var legendBrush = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(color.X, color.Y, color.Z, color.W));
            var legendTextRect = new RawRectF(legendRect.Left + 5, legendRect.Top + 5 + legendIndex * 20, legendRect.Right + 5, legendRect.Top + legendIndex * 20);
            _d2dContext.FillRectangle(new RawRectF(legendTextRect.Left, legendTextRect.Top, legendTextRect.Left + 15, legendTextRect.Top + 15), legendBrush);
            _d2dContext.DrawText("\t" + _chartLabels.Span[i], _tooltipLabelFormat, legendTextRect, _brushText);
            legendIndex++;
        }

    }

    private void RenderToolTip(ref Vector2 min, ref Vector2 max, ref ChartItem item)
    {
        if (_d2dContext is null || _tooltipLabelFormat is null)
            return;
        _brushesCache.TryGetValue(BrushesEnum.TooltipBackground, out var brush);
        if (brush is null)
        {
            var currentTheme = Application.Current.ThemeMode == ThemeMode.Dark ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White;
            brush = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(currentTheme.R, currentTheme.G, currentTheme.B, 1f));
            _brushesCache[BrushesEnum.TooltipBackground] = brush;
        }
        _brushesCache.TryGetValue(BrushesEnum.MarkerFill, out var markerBrush);
        if (markerBrush is null)
        {
            markerBrush = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(1f, 0.5f, 0f, 1f));
            _brushesCache[BrushesEnum.MarkerFill] = brush;
        }
        Rect plot = GetPlotRect();
        var hp = _screenPixelMath.DataToPixel(item.XValue - _chartXOrigin, item.YValue, min, max, plot);

        // Marker
        _d2dContext.FillEllipse(new Ellipse(new Vector2((float)hp.X, (float)hp.Y), 8f, 8f), markerBrush);
        string xLabel = XValueDisplayFormat.DataToText(item.XValue);
        string yLabel = YValueDisplayFormat.DataToText(item.YValue);
        // Tooltip rect
        string tip = $"{XValueDisplayFormat.Label}: {xLabel}\n{YValueDisplayFormat.Label}: {yLabel}\nSender:{item.SenderID}";
        RawRectF tipRect;
        //Move to left side
        if (hp.X + 250 > _backbufferWidth)
            tipRect = new RawRectF((float)hp.X - 200, (float)hp.Y - 32, (float)hp.X - 8, (float)hp.Y + 28);
        else
            tipRect = new RawRectF((float)hp.X + 8, (float)hp.Y - 32, (float)hp.X + 190, (float)hp.Y + 28);

        using var bg = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(0f, 0f, 0f, 1f));

        _d2dContext.FillRectangle(tipRect, bg);
        _d2dContext.DrawText(tip, _tooltipLabelFormat, tipRect, brush);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _renderTimer.Stop();
        base.DestroyWindowCore(hwnd);
    }

    protected override void Cleanup()
    {
        _renderTimer.Stop();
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
        _tooltipLabelFormat?.Dispose();
        _labelFormat?.Dispose();
        _d2dContext?.Dispose();
        _d2dFactory?.Dispose();
        _dwriteFactory?.Dispose();

        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();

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
    }
}
