using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Vortice.D3DCompiler;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using static Vortice.Direct3D11.D3D11;

namespace DataGathering.WPF;

public class D3DLineChartHost : HwndHost, IDisposable
{
    private IntPtr _hwndHost;
    private const string HostWindowClass = "D3DLineChartHostWindowClass";

    // WPF data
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
            if (e.NewValue is ObservableCollection<ChartItem> newC)
                newC.CollectionChanged += host.OnCollectionChanged;

            host._chartDirty = true; // force VB update
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _chartDirty = true;
    }

    // Timing
    private readonly DispatcherTimer _renderTimer;
    #region DXResources
    // D3D/Swapchain
    private ID3D11Device _device;
    private ID3D11DeviceContext _context;
    private IDXGISwapChain1 _swapChain;
    private ID3D11RenderTargetView _rtv;
    private int _backbufferWidth = 1, _backbufferHeight = 1;

    // Pipeline bits
    private ID3D11VertexShader _vs;
    private ID3D11PixelShader _ps;
    private ID3D11InputLayout _inputLayout;
    private ID3D11Buffer _vb;
    private ID3D11Buffer _cb;     // constants
    private ID3D11Buffer _gridVb; // optional grid
    private bool _chartDirty = true;
    private bool _gridDirty = true;


    // D2D/DWrite resources
    private Vortice.Direct2D1.ID2D1Factory1 _d2dFactory;
    private Vortice.Direct2D1.ID2D1DeviceContext _d2dContext;
    private Vortice.DirectWrite.IDWriteFactory _dwriteFactory;
    private Vortice.DirectWrite.IDWriteTextFormat _labelFormat;
    private Vortice.DirectWrite.IDWriteTextFormat _tooltipLabelFormat;


    // States
    private ID3D11RasterizerState _rs;
    private ID3D11BlendState _blend;
    #endregion

    // Chart style/config
    public Thickness ChartPadding { get; set; } = new Thickness(40, 40, 40, 40);
    public int GridLines { get; set; } = 12;

    private ID3D11VertexShader _gridVs;
    private ID3D11PixelShader _gridPs;

    private struct Vertex2 { public float X, Y; public Vertex2(float x, float y) { X = x; Y = y; } }
    private Dictionary<string, (ID3D11Buffer Buffer, int Count)> _groupedVertexBuffers = new();

    #region interlop
    // Native interop
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
    }
    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern short RegisterClass([In] ref WNDCLASS lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName,
        int dwStyle, int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private static IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        => DefWindowProcW(hWnd, msg, wParam, lParam);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    #endregion

    #region MouseCapture
    private const int WM_MOUSEMOVE = 0x0200;
    private const int GWLP_USERDATA = -21;

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr newLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    private static readonly WndProc s_WndProc = CustomWndProc;

    private static IntPtr CustomWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_MOUSEMOVE)
        {
            int x = (short)(lParam.ToInt32() & 0xFFFF);
            int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);

            // Retrieve the instance from window userdata
            var gcHandle = (GCHandle)GetWindowLongPtr(hWnd, GWLP_USERDATA);
            if (gcHandle.Target is D3DLineChartHost host)
                host.OnHostMouseMove(x, y);
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private System.Windows.Point _lastMousePosition;
    private bool _isMouseOver = false;

    private void OnHostMouseMove(int x, int y)
    {
        _lastMousePosition = new System.Windows.Point(x, y);
        _isMouseOver = true; UpdateHoveredIndex();
        Debug.WriteLine($"Mouse Move: {_lastMousePosition}");
    }
    private int? _hoveredIndex;
    private void UpdateHoveredIndex()
    {
        _hoveredIndex = null;

        if (ChartItemCollection == null || ChartItemCollection.Count == 0)
            return;

        GetDataBounds(out var min, out var max);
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
            var p = DataToPixel(ChartItemCollection[i].XValue, ChartItemCollection[i].YValue, min, max, plot);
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
    private System.Windows.Point DataToPixel(float x, float y, Vector2 min, Vector2 max, Rect chartRect)
    {
        var px = (x - min.X) / (max.X - min.X) * chartRect.Width + chartRect.Left;
        var py = chartRect.Bottom - (y - min.Y) / (max.Y - min.Y) * chartRect.Height;
        return new System.Windows.Point(px, py);
    }

    private Rect GetPlotRect()
    {
        var L = ChartPadding.Left;
        var T = ChartPadding.Top;
        var W = Math.Max(1f, _backbufferWidth - ChartPadding.Left - ChartPadding.Right);
        var H = Math.Max(1f, _backbufferHeight - ChartPadding.Top - ChartPadding.Bottom);
        return new Rect((float)L, (float)T, (float)W, (float)H);
    }


    #endregion
    public D3DLineChartHost()
    {
        SizeChanged += (_, __) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
        _renderTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _renderTimer.Tick += (_, __) => RenderFrame();
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _hwndHost = CreateHostWindow(hwndParent.Handle);
        InitializeD3D(_hwndHost);
        _renderTimer.Start();
        return new HandleRef(this, _hwndHost);
    }

    private IntPtr CreateHostWindow(IntPtr parent)
    {
        // DPI scale
        double scaleX = 1, scaleY = 1;
        var src = PresentationSource.FromVisual(this);
        if (src != null)
        {
            scaleX = src.CompositionTarget.TransformToDevice.M11;
            scaleY = src.CompositionTarget.TransformToDevice.M22;
        }
        int width = Math.Max(1, (int)Math.Round(ActualWidth * scaleX));
        int height = Math.Max(1, (int)Math.Round(ActualHeight * scaleY));

        var wc = new WNDCLASS { lpfnWndProc = s_WndProc, lpszClassName = HostWindowClass };
        RegisterClass(ref wc);

        // Pin 'this' so it won't be GC'd
        var handle = GCHandle.Alloc(this);
        var hwnd = CreateWindowEx(
            0, HostWindowClass, string.Empty,
            WS_CHILD | WS_VISIBLE,
            0, 0, width, height,
            parent, IntPtr.Zero, IntPtr.Zero,
            (IntPtr)handle);

        SetWindowLongPtr(hwnd, GWLP_USERDATA, (IntPtr)handle);
        return hwnd;
    }

    private void InitializeD3D(IntPtr hwnd)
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

        }
    }

    private void CreateBackbufferResources()
    {
        _rtv?.Dispose();

        using var bb = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        _rtv = _device.CreateRenderTargetView(bb);
        _backbufferWidth = (int)bb.Description.Width;
        _backbufferHeight = (int)bb.Description.Height;

        var viewport = new Vortice.Mathematics.Viewport(0, 0, _backbufferWidth, _backbufferHeight, 0, 1);
        _context.RSSetViewports(new[] { viewport });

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

    private static ReadOnlyMemory<byte> CompileBytecode(string shaderName, string entryPoint, string profile)
    {
        string assetsPath = Path.Combine(AppContext.BaseDirectory, "Resources");
        string shaderFile = Path.Combine(assetsPath, shaderName);
        return Compiler.CompileFromFile(shaderFile, entryPoint, profile);
    }

    private void CreatePipeline()
    {
        // Compile shaders
        ReadOnlyMemory<byte> vsCode = CompileBytecode("VsSource2.hlsl", "main", "vs_5_0");
        ReadOnlyMemory<byte> psCode = CompileBytecode("PsSource.hlsl", "main", "ps_5_0");
        ReadOnlyMemory<byte> psgCode = CompileBytecode("PsSource.hlsl", "main", "ps_5_0");
        ReadOnlyMemory<byte> vsgCode = CompileBytecode("VsGridSource.hlsl", "main", "vs_5_0");


        _vs = _device.CreateVertexShader(vsCode.ToArray());
        _ps = _device.CreatePixelShader(psCode.ToArray());
        _gridVs = _device.CreateVertexShader(vsgCode.ToArray());
        _gridPs = _device.CreatePixelShader(psgCode.ToArray());

        var elems = new[]
        {
            new Vortice.Direct3D11.InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0)

        };
        _inputLayout = _device.CreateInputLayout(elems, vsCode.ToArray());

        // Constant buffer (ChartCB)
        // DataMin(2)+DataMax(2)+ChartRectPx(4)+TargetSize(2)+pad(2)+LineColor(4)+GridColor(4)=20 → round to 24
        const int CBFloatCount = 24;
        _cb = _device.CreateBuffer(new BufferDescription(
            CBFloatCount * sizeof(float),
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));

        // Rasterizer
        var rsDesc = RasterizerDescription.CullNone;
        rsDesc.FillMode = Vortice.Direct3D11.FillMode.Solid;
        rsDesc.MultisampleEnable = true;
        rsDesc.AntialiasedLineEnable = true; // Enable anti-aliased lines

        _rs = _device.CreateRasterizerState(rsDesc);

        // Blend (alpha)
        var rt = new RenderTargetBlendDescription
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
        blendDesc.RenderTarget[0] = rt;
        _blend = _device.CreateBlendState(blendDesc);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        ResizeSwapChain();
    }

    private void ResizeSwapChain()
    {
        if (_swapChain == null || _hwndHost == IntPtr.Zero) return;

        int width = 1, height = 1;
        if (GetClientRect(_hwndHost, out var rc))
        {
            width = Math.Max(1, rc.Right - rc.Left);
            height = Math.Max(1, rc.Bottom - rc.Top);
        }

        if (width == _backbufferWidth && height == _backbufferHeight) return;

        _context.ClearState();
        _rtv?.Dispose();

        _swapChain.ResizeBuffers(0, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None);
        CreateBackbufferResources();

        _gridDirty = true; // grid depends on pixel size
    }

    private void EnsureVertexBuffers()
    {
        if (_chartDirty)
        {
            UploadChartToVb();
            _chartDirty = false;
        }
        if (_gridDirty)
        {
            UploadGridToVb();
            _gridDirty = false;
        }
    }

    private void UploadChartToVb()
    {
        if (ChartItemCollection == null) return;

        var groups = ChartItemCollection
                .GroupBy(item => item.SenderID)
                .ToDictionary(g => g.Key, g => g.ToList());

        // Dispose old buffers
        foreach (var buffer in _groupedVertexBuffers.Values)
            buffer.Buffer?.Dispose();
        _groupedVertexBuffers.Clear();

        // Create a vertex buffer for each group
        foreach (var (senderId, items) in groups)
        {
            int count = items.Count;
            int sizeBytes = count * sizeof(float) * 2;

            var vb = _device.CreateBuffer(new BufferDescription(
                (uint)sizeBytes,
                BindFlags.VertexBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write));

            // Map and copy data
            var box = _context.Map(vb, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
            unsafe
            {
                float* dst = (float*)box.DataPointer;
                foreach (var item in items)
                {
                    dst[0] = item.XValue;
                    dst[1] = item.YValue;
                    dst += 2;
                }
            }
            _context.Unmap(vb, 0);

            _groupedVertexBuffers.Add(senderId, (vb, count));
        }
    }

    private void UploadGridToVb()
    {
        // Build grid in pixel coordinates (the VSGrid maps px -> NDC)
        var pad = ChartPadding;
        float L = (float)pad.Left;
        float T = (float)pad.Top;
        float R = _backbufferWidth - (float)pad.Right;
        float B = _backbufferHeight - (float)pad.Bottom;

        if (R <= L || B <= T)
        {
            _gridVb?.Dispose();
            _gridVb = null;
            return;
        }

        int n = Math.Max(1, GridLines);
        // (n+1) vertical + (n+1) horizontal lines, each 2 vertices
        int lines = (n + 1) * 2;
        int verts = lines * 2;

        int sizeBytes = verts * sizeof(float) * 2;
        if (_gridVb == null || _gridVb.Description.ByteWidth < sizeBytes)
        {
            _gridVb?.Dispose();
            _gridVb = _device.CreateBuffer(new BufferDescription(
                (uint)sizeBytes, BindFlags.VertexBuffer,
                ResourceUsage.Dynamic, CpuAccessFlags.Write));
        }

        var box = _context.Map(_gridVb, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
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
        _context.Unmap(_gridVb, 0);
    }

    private void UpdateConstants(Vector2 dataMin, Vector2 dataMax, Vector4 lineColor)
    {
        // Pack constants into the CB exactly as HLSL expects; we’ll write 24 floats for safety/alignment
        var pad = ChartPadding;
        float L = (float)pad.Left;
        float T = (float)pad.Top;
        float W = Math.Max(1, _backbufferWidth - (float)pad.Left - (float)pad.Right);
        float H = Math.Max(1, _backbufferHeight - (float)pad.Top - (float)pad.Bottom);

        var map = _context.Map(_cb, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* f = (float*)map.DataPointer;
            // DataMin (2), DataMax (2)
            *f++ = dataMin.X; *f++ = dataMin.Y;
            *f++ = dataMax.X; *f++ = dataMax.Y;
            // ChartRectPx (4)
            *f++ = L; *f++ = T; *f++ = W; *f++ = H;
            // TargetSize (2) + pad(2)
            *f++ = _backbufferWidth; *f++ = _backbufferHeight;
            *f++ = 0; *f++ = 0;
            // LineColor (4)
            *f++ = lineColor.X; *f++ = lineColor.Y; *f++ = lineColor.Z; *f++ = lineColor.W;
            // GridColor (4)
            *f++ = RenderResource.Instance.GridColor.X; *f++ = RenderResource.Instance.GridColor.Y; *f++ = RenderResource.Instance.GridColor.Z; *f++ = RenderResource.Instance.GridColor.W;


            // write a few extra zeros to align (optional)
            for (int i = 0; i < 8; i++) *f++ = 0f;
        }
        _context.Unmap(_cb, 0);
    }

    private void GetDataBounds(out Vector2 min, out Vector2 max)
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
            var x = list[i].XValue;
            var y = list[i].YValue;
            if (x < min.X) min.X = x;
            if (y < min.Y) min.Y = y;
            if (x > max.X) max.X = x;
            if (y > max.Y) max.Y = y;
        }
        if (min.X == max.X) max.X = min.X + 1;
        if (min.Y == max.Y) max.Y = min.Y + 1;
    }

    private void RenderFrame()
    {
        if (_swapChain == null || _rtv == null) return;
        if (ChartItemCollection.Count == 0)
            return;
        EnsureVertexBuffers();
        GetDataBounds(out var min, out var max);
        UpdateConstants(min, max, RenderResource.Instance.LineColors[0]);

        // Clear
        _context.OMSetRenderTargets(_rtv);
        _context.ClearRenderTargetView(_rtv, new Vortice.Mathematics.Color4(RenderResource.Instance.ClearColor.X, RenderResource.Instance.ClearColor.Y, RenderResource.Instance.ClearColor.Z, RenderResource.Instance.ClearColor.W));

        _context.RSSetState(_rs);
        _context.OMSetBlendState(_blend);

        int stride = sizeof(float) * 2;
        // Draw grid
        if (_gridVb != null)
        {
            int offset = 0;
            _context.IASetInputLayout(_inputLayout);
            _context.IASetVertexBuffers(0, new[] { _gridVb }, new[] { (uint)stride }, new[] { (uint)offset });
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineList);
            _context.VSSetShader(_gridVs);
            _context.PSSetShader(_gridPs);
            _context.VSSetConstantBuffers(0, new[] { _cb });
            _context.PSSetConstantBuffers(0, new[] { _cb });

            int gridLineCount = (Math.Max(1, GridLines) + 1) * 2;
            int vertexCount = gridLineCount * 2;
            _context.Draw((uint)vertexCount, 0);
        }


        int colorIndex = 0;
        foreach (var (senderId, (vb, count)) in _groupedVertexBuffers)
        {
            if (count == 0) continue;

            // Update constant buffer with color for this group
            var color = RenderResource.Instance.LineColors[colorIndex % RenderResource.Instance.LineColors.Length];
            UpdateConstants(min, max, color);

            // Set vertex buffer and draw
            _context.IASetVertexBuffers(0, new[] { vb }, new[] { (uint)stride }, new[] { (uint)0 });
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            _context.VSSetShader(_vs);
            _context.PSSetShader(_ps);
            _context.VSSetConstantBuffers(0, new[] { _cb });
            _context.PSSetConstantBuffers(0, new[] { _cb });
            _context.Draw((uint)count, 0);

            colorIndex++;
        }

        // --- D2D overlay for labels ---
        using (var surface = _swapChain.GetBuffer<IDXGISurface>(0))
        {
            // Wrap backbuffer into a D2D bitmap target
            var bmpProps = new Vortice.Direct2D1.BitmapProperties1(
                  new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
                dpiX: 96,
                dpiY: 96,
                BitmapOptions.Target | BitmapOptions.CannotDraw);



            using var d2dTarget = _d2dContext.CreateBitmapFromDxgiSurface(surface, bmpProps);
            _d2dContext.Target = d2dTarget;

            _d2dContext.BeginDraw();

            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minY = float.MaxValue;
            float maxY = float.MinValue;

            foreach (var item in ChartItemCollection)
            {
                if (item.XValue < minX) minX = item.XValue;
                if (item.XValue > maxX) maxX = item.XValue;
                if (item.YValue < minY) minY = item.YValue;
                if (item.YValue > maxY) maxY = item.YValue;
            }

            // Avoid zero range
            if (minX == maxX) maxX += 1;
            if (minY == maxY) maxY += 1;

            var size = d2dTarget.PixelSize;

            float width = size.Width;
            float height = size.Height;
            var chartRect = new Vortice.Mathematics.Rect(40, 40, width - 80, height - 80);
            var t = App.Current.ThemeMode == ThemeMode.Dark ? System.Windows.Media.Colors.Black : System.Windows.Media.Colors.White;
            using var _brushText = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(t.R, t.G, t.B, 1f));

            for (int i = 0; i <= stride; i++)
            {
                float norm = i / (float)stride;
                float xVal = minX + norm * (maxX - minX);
                float yVal = minY + norm * (maxY - minY);

                float x = chartRect.Left + norm * (chartRect.Right - chartRect.Left);
                float y = chartRect.Bottom - norm * (chartRect.Bottom - chartRect.Top);

                DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                // Convert back to DateTime
                DateTime dateTime = epoch.AddSeconds(xVal);
                // Format as HH:mm:ss
                string xLabel = dateTime.ToString("HH:mm:ss");

                //Add space
                var yLabel = yVal.ToString("0.##");

                _d2dContext.DrawText(xLabel, _labelFormat,
                    new Vortice.Mathematics.Rect(x - 20, chartRect.Bottom + 5, x + 20, chartRect.Bottom + 25),
                    _brushText);

                _d2dContext.DrawText(yLabel, _labelFormat,
                    new Vortice.Mathematics.Rect(chartRect.Left - 40, y - 10, chartRect.Left + 55, y + 10),
                    _brushText);
            }

            //Add Legend to the chart on the right bottom side
            using var legendBg = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(0.3f, 0.3f, 0.3f, 0.8f));
            var legendRect = new Vortice.RawRectF(chartRect.Right - 140, chartRect.Bottom - 40 * ChartItemCollection.Select(i => i.SenderID).Distinct().Count() - 10, chartRect.Right + 50, chartRect.Bottom - 60);
            _d2dContext.FillRectangle(legendRect, legendBg);

            int legendIndex = 0;
            foreach (var senderId in ChartItemCollection.Select(i => i.SenderID).Distinct())
            {
                var color = RenderResource.Instance.LineColors[legendIndex % RenderResource.Instance.LineColors.Length];
                using var legendBrush = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(color.X, color.Y, color.Z, color.W));
                var legendTextRect = new Vortice.RawRectF(legendRect.Left + 5, legendRect.Top + 5 + legendIndex * 20, legendRect.Right - 5, legendRect.Top + 25 + legendIndex * 20);
                _d2dContext.FillRectangle(new Vortice.RawRectF(legendTextRect.Left, legendTextRect.Top, legendTextRect.Left + 15, legendTextRect.Top + 15), legendBrush);
                _d2dContext.DrawText("\t" + senderId, _tooltipLabelFormat, legendTextRect, _brushText);
                legendIndex++;
            }


            //Tooltip
            if (_hoveredIndex is not null)
            {
                var _hoveredItem = ChartItemCollection[_hoveredIndex.Value];
                Rect plot = GetPlotRect();
                var hp = DataToPixel(_hoveredItem.XValue, _hoveredItem.YValue, min, max, plot);

                // Marker
                using var markerBrush = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(1f, 0.5f, 0f, 1f));
                _d2dContext.FillEllipse(new Vortice.Direct2D1.Ellipse(
                    new Vector2((float)hp.X, (float)hp.Y), 8f, 8f), markerBrush);
                DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                // Convert back to DateTime
                DateTime dateTime = epoch.AddSeconds(_hoveredItem.XValue);
                string xLabel = dateTime.ToString("HH:mm:ss");

                // Tooltip rect
                string tip = $"Time: {xLabel}\nTemp: {_hoveredItem.YValue:0.##}{_hoveredItem.LabelXPostfix}\nSender:{_hoveredItem.SenderID}";
                var tipRect = new Vortice.RawRectF((float)hp.X + 8, (float)hp.Y - 32, (float)hp.X + 180, (float)hp.Y + 28);
                using var bg = _d2dContext.CreateSolidColorBrush(new Vortice.Mathematics.Color4(0f, 0f, 0f, 1f));

                _d2dContext.FillRectangle(tipRect, bg);
                _d2dContext.DrawText(tip, _tooltipLabelFormat, tipRect, _brushText);
                Debug.WriteLine($"Hovered index: {_hoveredIndex}, Value: {ChartItemCollection[_hoveredIndex.Value].YValue}");
            }


            _d2dContext.EndDraw();
            _d2dContext.Target = null; // detach
        }

        // --- Present ---
        _swapChain.Present(1, PresentFlags.None);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _renderTimer.Stop();
        Cleanup();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Cleanup();
            GC.SuppressFinalize(this);
        }
    }

    private void Cleanup()
    {
        foreach (var (buffer, _) in _groupedVertexBuffers.Values)
            buffer?.Dispose();
        _groupedVertexBuffers.Clear();
        _context?.ClearState();

        _gridPs?.Dispose();
        _gridVs?.Dispose();
        _blend?.Dispose();
        _rs?.Dispose();

        _vb?.Dispose();
        _gridVb?.Dispose();
        _cb?.Dispose();

        _inputLayout?.Dispose();
        _vs?.Dispose();
        _ps?.Dispose();

        _rtv?.Dispose();
        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }
}
