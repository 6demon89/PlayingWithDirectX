using SharpGen.Runtime;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using static Vortice.Direct3D11.D3D11;

namespace DataGathering.WPF;

public class D2D11HostGeomentry : HwndHost, IDisposable
{
    private IntPtr _hwndHost;
    private const string HostWindowClass = "D2D11HostWindowClass";

    #region DXRelated
    private ID3D11Texture2D _backBuffer;
    private IDXGISurface _dxgiSurface;
    private int _currentWidth;
    private int _currentHeight;

    ID2D1SolidColorBrush _brush;
    ID2D1SolidColorBrush _brushText;

    private ID3D11Device _d3dDevice;
    private ID3D11DeviceContext _d3dContext;
    private IDXGISwapChain1 _swapChain;

    private ID2D1Factory3 _d2dFactory;
    private ID2D1Device _d2dDevice;
    private ID2D1DeviceContext2 _d2dContext;
    private ID2D1Bitmap1 _d2dTargetBitmap;
    private readonly DispatcherTimer _renderTimer;

    private IDWriteTextFormat _labelTextFormat;
    private IDWriteFactory _dwriteFactory;
    #endregion

    System.Windows.Media.Color _anccentColor = System.Windows.SystemColors.AccentColor;
    System.Windows.Media.Color _TextColor = App.Current.ThemeMode == ThemeMode.Dark ?
        System.Windows.Media.Colors.Black :
        System.Windows.Media.Colors.White;


    public ObservableCollection<ChartItem> ChartItemCollection
    {
        get { return (ObservableCollection<ChartItem>)GetValue(ChartItemCollectionProperty); }
        set { SetValue(ChartItemCollectionProperty, value); }
    }

    // Using a DependencyProperty as the backing store for ChartItemCollection.  This enables animation, styling, binding, etc...
    public static readonly DependencyProperty ChartItemCollectionProperty =
        DependencyProperty.Register("ChartItemCollection", typeof(ObservableCollection<ChartItem>), typeof(D2D11HostGeomentry), new PropertyMetadata(new ObservableCollection<ChartItem>(), new PropertyChangedCallback(ChartItemCollectionBindingChanged)));

    private static void ChartItemCollectionBindingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d == null || e.NewValue == null)
            return;
        if (d is D2D11HostGeomentry host)
        {
            if (e.OldValue is ObservableCollection<ChartItem> oldCollection)
            {
                oldCollection.CollectionChanged -= host.OnChartItemCollectionChanged;
            }
            if (e.NewValue is ObservableCollection<ChartItem> newCollection)
            {
                newCollection.CollectionChanged += host.OnChartItemCollectionChanged;
            }
        }
    }

    private void OnChartItemCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Render(true);

    public D2D11HostGeomentry()
    {

        this.SizeChanged += OnSizeChanged;
        // Render at vsync-ish rate (or CompositionTarget.Rendering could be used)
        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16) // ~60 FPS
        };
        _renderTimer.Tick += (s, e) => Render();
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // Create child window that will host DX swapchain
        _hwndHost = CreateHostWindow(hwndParent.Handle);

        InitializeD3DAndD2D(_hwndHost);
        _renderTimer.Start();

        return new HandleRef(this, _hwndHost);
    }

    private void InitializeD3DAndD2D(IntPtr hwnd)
    {
        var creationFlags = DeviceCreationFlags.BgraSupport;

        var featureLevel = Vortice.Direct3D.FeatureLevel.Level_11_0;
        _d3dDevice = D3D11CreateDevice(Vortice.Direct3D.DriverType.Hardware, creationFlags, featureLevel);
        _d3dContext = _d3dDevice.ImmediateContext;

        using var dxgiDevice = _d3dDevice.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory2 = adapter.GetParent<IDXGIFactory2>();

        // Create swap chain initially with 1x1 buffers
        var scDesc = new SwapChainDescription1
        {
            Width = 0,
            Height = 0,
            Format = Vortice.DXGI.Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Vortice.DXGI.Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = Vortice.DXGI.SwapEffect.FlipSequential,
            AlphaMode = Vortice.DXGI.AlphaMode.Ignore,
            Flags = SwapChainFlags.None // <-- Removed AllowModeSwitch here
        };

        _swapChain = factory2.CreateSwapChainForHwnd(_d3dDevice, hwnd, scDesc);
        factory2.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAll);

        Result factoryResult = D2D1.D2D1CreateFactory<ID2D1Factory3>(Vortice.Direct2D1.FactoryType.SingleThreaded, out _d2dFactory);
        if (!factoryResult.Success)
            throw new InvalidOperationException($"D2D factory creation failed: {factoryResult}");

        _d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
        var dc = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        if (dc == null)
            throw new Exception("Failed to create ID2D1DeviceContext");

        // Optionally QueryInterface to newer interface, else fallback
        _d2dContext = (ID2D1DeviceContext2)(dc.QueryInterfaceOrNull<ID2D1DeviceContext2>()
                    ?? dc.QueryInterfaceOrNull<ID2D1DeviceContext1>()
                    ?? dc);

        if (_d2dContext == null)
            throw new Exception("Failed to get any ID2D1DeviceContext interface");
        // Create initial target bitmap (1x1)
        CreateD2DTargetBitmap();

        // Initial resize to actual HWND client size if available
        ResizeSwapChainToWindow();

    }

    private void ResizeSwapChainToWindow()
    {
        if (_swapChain == null || _hwndHost == IntPtr.Zero)
            return;

        // Preferred: WPF DIP size * DPI
        int width = 0, height = 0;
        double dpiScaleX = 1.0, dpiScaleY = 1.0;
        double dpiX = 96.0, dpiY = 96.0;
        var source = PresentationSource.FromVisual(this);
        if (source != null)
        {
            dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
            dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
            width = (int)Math.Round(ActualWidth * dpiScaleX);
            height = (int)Math.Round(ActualHeight * dpiScaleY);
            dpiX *= source.CompositionTarget.TransformToDevice.M11;
            dpiY *= source.CompositionTarget.TransformToDevice.M22;
        }

        // Fallback: actual HWND client rect (physical pixels)
        if (width < 1 || height < 1)
        {
            if (GetClientRect(_hwndHost, out var rc))
            {
                width = Math.Max(1, rc.Right - rc.Left);
                height = Math.Max(1, rc.Bottom - rc.Top);
            }
        }

        if (width == _currentWidth && height == _currentHeight)
            return;

        try
        {
            if (_d2dContext != null)
            {
                _d2dContext.Target = null;  // critical: drop reference from D2D
                //_d2dContext.Flush();        // release deferred refs
            }
            _d2dTargetBitmap?.Dispose(); _d2dTargetBitmap = null;
            _dxgiSurface?.Dispose(); _dxgiSurface = null;
            _backBuffer?.Dispose(); _backBuffer = null;

            // 2) Flush D3D context as well
            _d3dContext?.Flush();

            // 3) Now it’s safe to resize
            var hr = _swapChain.ResizeBuffers(
                0, (uint)width, (uint)height, Vortice.DXGI.Format.Unknown, SwapChainFlags.None);

            if (hr.Failure)
            {
                Console.WriteLine($"ResizeBuffers failed: {hr}");
                return;
            }

            _currentWidth = width;
            _currentHeight = height;

            // 4) Recreate target
            CreateD2DTargetBitmap();
            float desiredPixelHeight = 30f;
            float fontSizeInDIPs = desiredPixelHeight * 96f / (float)dpiY;
            _dwriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>();
            _labelTextFormat = _dwriteFactory.CreateTextFormat(
                "Segoe UI",
                null,
                Vortice.DirectWrite.FontWeight.Normal,
                Vortice.DirectWrite.FontStyle.Normal,
                Vortice.DirectWrite.FontStretch.Normal,
                fontSizeInDIPs,
                "en-us");

            _brush = _d2dContext.CreateSolidColorBrush(new Color4(_anccentColor.R, _anccentColor.G, _anccentColor.B));
            _brushText = _d2dContext.CreateSolidColorBrush(new Color4(_TextColor.R / 255f, _TextColor.G / 255f, _TextColor.B / 255f, 1f));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ResizeSwapChainToWindow exception: {ex}");
        }
    }

    protected override void OnWindowPositionChanged(System.Windows.Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        // Ensure the child HWND is actually resized by WPF at this point,
        // then resize the swap chain to match.
        ResizeSwapChainToWindow();
    }

    private void CreateD2DTargetBitmap()
    {
        if (_swapChain == null || _d2dContext == null)
            return;

        try
        {

            _backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
            var desc = _backBuffer.Description;
            Console.WriteLine($"BackBuffer size: {desc.Width}x{desc.Height}");

            // Get DXGI surface
            _dxgiSurface = _backBuffer.QueryInterface<IDXGISurface>();

            // Use required bitmap options
            var bitmapProperties = new BitmapProperties1(
                new Vortice.DCommon.PixelFormat(Vortice.DXGI.Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
                dpiX: 96,
                dpiY: 96,
                BitmapOptions.Target | BitmapOptions.CannotDraw);

            _d2dTargetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(_dxgiSurface, bitmapProperties);
            _d2dContext.Target = _d2dTargetBitmap;
            _d2dContext.Transform = Matrix3x2.Identity;
            _d2dContext.UnitMode = UnitMode.Pixels;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"CreateD2DTargetBitmap failed: {ex.Message}");
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0)
            return;

        // Defer resize to ensure child window has updated size
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChainToWindow));
    }

    private void GetDataBounds(out float minX, out float maxX, out float minY, out float maxY)
    {
        minX = float.MaxValue;
        maxX = float.MinValue;
        minY = float.MaxValue;
        maxY = float.MinValue;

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
    }

    ID2D1GeometryGroup? geometryGroup = null;

    private void Render(bool rebuildGeomentry = false)
    {
        if (_swapChain == null || _d2dContext == null || _d2dTargetBitmap == null)
            return;
        if (_hwndHost == IntPtr.Zero)
            return;
        if (ChartItemCollection == null || ChartItemCollection.Count == 0)
            return;
        try
        {
            _d2dContext.BeginDraw();
            _d2dContext.Clear(new Color4(0.1f, 0.1f, 0.12f, 1f));

            GetDataBounds(out float minX, out float maxX, out float minY, out float maxY);

            var size = _d2dTargetBitmap.PixelSize;
            float width = size.Width;
            float height = size.Height;
            var chartRect = new Vortice.Mathematics.Rect(40, 40, width - 80, height - 80);

            // Draw grid lines
            int gridLines = 12;
            for (int i = 0; i <= gridLines; i++)
            {
                float x = chartRect.Left + i * (chartRect.Right - chartRect.Left) / gridLines;
                float y = chartRect.Top + i * (chartRect.Bottom - chartRect.Top) / gridLines;

                // Vertical line
                _d2dContext.DrawLine(new Vector2(x, chartRect.Top), new Vector2(x, chartRect.Bottom), _brushText, 1f);
                // Horizontal line
                _d2dContext.DrawLine(new Vector2(chartRect.Left, y), new Vector2(chartRect.Right, y), _brushText, 1f);
            }

            for (int i = 0; i <= gridLines; i++)
            {
                float norm = i / (float)gridLines;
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

                _d2dContext.DrawText(xLabel, _labelTextFormat,
                    new Vortice.Mathematics.Rect(x - 20, chartRect.Bottom + 5, x + 20, chartRect.Bottom + 25),
                    _brushText);

                _d2dContext.DrawText(yLabel, _labelTextFormat,
                    new Vortice.Mathematics.Rect(chartRect.Left - 40, y - 10, chartRect.Left + 55, y + 10),
                    _brushText);
            }

            var path = _d2dFactory.CreatePathGeometry();
            //path.Reset(); // Clear existing figures
            using var sink = path.Open();
            for (int i = 0; i < ChartItemCollection.Count; i++)
            {
                var item = ChartItemCollection[i];
                const float epsilon = 1e-6f;
                float rangeX = Math.Max(maxX - minX, epsilon);
                float rangeY = Math.Max(maxY - minY, epsilon);
                float normX = Math.Clamp((item.XValue - minX) / rangeX, 0f, 1f);
                float normY = Math.Clamp((item.YValue - minY) / rangeY, 0f, 1f);

                float px = chartRect.Left + normX * chartRect.Width;
                float py = chartRect.Bottom - normY * chartRect.Height;

                if (i == 0)
                    sink.BeginFigure(new Vector2(px, py), FigureBegin.Filled);
                else
                    sink.AddLine(new Vector2(px, py));
            }

            sink.EndFigure(FigureEnd.Open);
            sink.Close();
            _d2dContext.DrawGeometry(path, _brush, 2f);

            var hr = _d2dContext.EndDraw();
            if (hr.Failure)
            {
                Console.WriteLine($"D2D EndDraw failed: {hr}");
            }
            _swapChain.Present(1, Vortice.DXGI.PresentFlags.None);
            path.Dispose();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Render failed: {ex.Message}");
        }
    }


    #region Native interop
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    private IntPtr CreateHostWindow(IntPtr parent)
    {
        // Calculate DPI scaling
        double dpiScaleX = 1.0;
        double dpiScaleY = 1.0;
        PresentationSource source = PresentationSource.FromVisual(this);
        if (source != null)
        {
            dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
            dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
        }

        // Scale initial size by DPI
        int width = (int)Math.Max(1, ActualWidth * dpiScaleX);
        int height = (int)Math.Max(1, ActualHeight * dpiScaleY);

        // Register window class
        var wc = new WNDCLASS
        {
            lpfnWndProc = DefWindowProc,
            lpszClassName = HostWindowClass
        };


        RegisterClass(ref wc);

        // Create window with WS_CHILD so it stays inside parent
        var hwnd = CreateWindowEx(0, HostWindowClass, string.Empty,
            WS_CHILD | WS_VISIBLE,
            0, 0, width, height,
            parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        return hwnd;
    }
    #endregion
    private void CleanupResources()
    {
        _brush?.Dispose();
        _brushText?.Dispose();
        _labelTextFormat?.Dispose();
        _dwriteFactory?.Dispose();
        _d2dTargetBitmap?.Dispose();
        _dxgiSurface?.Dispose();
        _backBuffer?.Dispose();
        _d2dContext?.Dispose();
        _d2dDevice?.Dispose();
        _d2dFactory?.Dispose();
        _swapChain?.Dispose();
        _d3dContext?.Dispose();
        _d3dDevice?.Dispose();
    }
    ~D2D11HostGeomentry()
    {
        CleanupResources();
    }

    public void Dispose()
    {
        CleanupResources();
        GC.SuppressFinalize(this);
    }

    #region Native interop (minimal)
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int dwExStyle, string lpClassName, string lpWindowName,
        int dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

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
        [MarshalAs(UnmanagedType.LPWStr)]
        public string lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string lpszClassName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern short RegisterClass([In] ref WNDCLASS lpWndClass);

    private static IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _renderTimer.Stop();
        CleanupResources();
        if (_hwndHost != IntPtr.Zero)
        {
            DestroyWindow(_hwndHost);
            _hwndHost = IntPtr.Zero;
        }
    }
    #endregion
}