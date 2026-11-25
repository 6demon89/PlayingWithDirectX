using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using SharpGen.Runtime;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using static Vortice.Direct3D11.D3D11;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace DataGathering.Charts.Controls;

public enum HostCursorKind
{
    Arrow = 0,
    Cross = 1,
    Hand = 2,
    SizeAll = 3,
    SizeWE = 4,
    SizeNS = 5
}

/// <summary>
/// Reusable Win32 HWND host for hardware-accelerated Direct3D 11 + Direct2D + DirectWrite WPF controls.
/// Provides full low-latency native mouse, wheel, middle-button, XButton, keyboard, DPI-resize, and cursor support.
/// </summary>
public class D3DHost : HwndHost, IDisposable
{
    protected nint _hwndHost;
    private const string HostWindowClass = "DataGatheringCharts_D3DHostWindowClass";

    private const uint CS_DBLCLKS = 0x0008;
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WM_PAINT = 0x000F;
    private const int WM_SETCURSOR = 0x0020;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_MBUTTONUP = 0x0208;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_XBUTTONDOWN = 0x020B;
    private const int WM_MOUSELEAVE = 0x02A3;
    private const int GWLP_USERDATA = -21;
    private const int MK_SHIFT = 0x0004;
    private const int MK_CONTROL = 0x0008;
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const uint TME_LEAVE = 0x00000002;
    private const int HTCLIENT = 1;

    private const int IDC_ARROW = 32512;
    private const int IDC_CROSS = 32515;
    private const int IDC_SIZEWE = 32644;
    private const int IDC_SIZENS = 32645;
    private const int IDC_SIZEALL = 32646;
    private const int IDC_HAND = 32649;

    private const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    private const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0007);
    private const int DXGI_ERROR_DRIVER_INTERNAL_ERROR = unchecked((int)0x887A0020);
    private const int D2DERR_RECREATE_TARGET = unchecked((int)0x8899000C);

    protected static bool IsDeviceLostException(Exception ex)
    {
        if (ex is SharpGenException sg)
        {
            int code = sg.ResultCode.Code;
            return code == DXGI_ERROR_DEVICE_REMOVED
                || code == DXGI_ERROR_DEVICE_RESET
                || code == DXGI_ERROR_DRIVER_INTERNAL_ERROR
                || code == D2DERR_RECREATE_TARGET;
        }
        return false;
    }

    protected bool IsHostMinimizedOrHidden()
    {
        if (_hwndHost == nint.Zero || Visibility != Visibility.Visible || !IsVisible)
            return true;
        if (IsIconic(_hwndHost))
            return true;
        if (GetClientRect(_hwndHost, out var rc))
            return (rc.Right - rc.Left) <= 0 || (rc.Bottom - rc.Top) <= 0;
        return false;
    }

    private bool _trackingMouseLeave;
    private HostCursorKind _currentCursor = HostCursorKind.Arrow;
    private static bool s_classRegistered;
    private static readonly object s_classLock = new();

    #region Events
    public new event Action<int, int>? MouseMove;
    public event Action? MouseLeaveHost;
    public new event Action<int, int>? MouseWheel;
    public event Action<int, int, int>? MouseWheelAt;
    public event Action<int, int, int, bool, bool>? MouseWheelWithModifiers;
    public event Action<int, int>? MouseLeftButtonDownAt;
    public event Action<int, int, bool, bool, bool>? MouseLeftButtonDownWithModifiers;
    public event Action<int, int>? MouseLeftButtonUpAt;
    public event Action<int, int>? MouseDoubleClickAt;
    public event Action<int, int>? MouseRightButtonDownAt;
    public event Action<int, int>? MouseRightButtonUpAt;
    public event Action<int, int>? MouseMiddleButtonDownAt;
    public event Action<int, int>? MouseMiddleButtonUpAt;
    public event Action<int>? MouseXButtonDown;
    public event Action<int>? KeyPressed;
    public event Action<int, bool, bool, bool>? KeyPressedWithModifiers;
    public event Action? WindowReady;
    public event Action? PaintRequested;
    #endregion

    #region DirtyFlags
    protected bool _chartDirty = true;
    protected bool _gridDirty = true;
    protected bool _sceneDirty = true;
    protected bool _overlayDirty = true;
    protected bool _ignoreDirty = false;
    #endregion

    #region DXResources
    protected ID3D11Device? _device;
    protected ID3D11DeviceContext? _context;
    protected IDXGISwapChain1? _swapChain;
    protected ID3D11RenderTargetView? _renderTargetView;
    protected int _backbufferWidth = 1;
    protected int _backbufferHeight = 1;

    protected ID3D11VertexShader? _vertexShader;
    protected ID3D11PixelShader? _pixelShader;
    protected ID3D11InputLayout? _inputLayout;
    protected ID3D11Buffer? _constBuffer;
    protected ID3D11Buffer? _gridVisualBuffer;

    protected ID2D1Factory1? _d2dFactory;
    protected ID2D1DeviceContext? _d2dContext;
    protected IDWriteFactory? _dwriteFactory;
    protected IDWriteTextFormat? _labelFormat;
    protected IDWriteTextFormat? _yLabelFormat;
    protected IDWriteTextFormat? _tooltipLabelFormat;
    protected IDWriteTextFormat? _smallFormat;

    protected ID3D11RasterizerState? _rasterizerState;
    protected ID3D11BlendState? _blend;
    #endregion

    protected void SetHostCursor(HostCursorKind cursor)
    {
        if (_currentCursor == cursor)
            return;
        _currentCursor = cursor;
        if (_hwndHost != nint.Zero)
            SetCursor(LoadCursor(nint.Zero, MapCursorId(cursor)));
    }

    private static int MapCursorId(HostCursorKind kind) => kind switch
    {
        HostCursorKind.Cross => IDC_CROSS,
        HostCursorKind.Hand => IDC_HAND,
        HostCursorKind.SizeAll => IDC_SIZEALL,
        HostCursorKind.SizeWE => IDC_SIZEWE,
        HostCursorKind.SizeNS => IDC_SIZENS,
        _ => IDC_ARROW
    };

    protected void InitializeD3DCore(nint hwnd)
    {
        var flags = DeviceCreationFlags.BgraSupport;
        FeatureLevel[] requested =
        [
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0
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
            SwapEffect = SwapEffect.FlipDiscard,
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
    }

    /// <summary>
    /// Captures the current D3D11 backbuffer texture and saves it to a PNG file.
    /// </summary>
    public bool ExportBackBufferToPng(string filePath, ID3D11Texture2D? sourceTexture = null)
    {
        if (_device is null || _context is null)
            return false;

        ID3D11Texture2D? tex = sourceTexture;
        bool ownTex = false;
        if (tex is null && _swapChain is not null)
        {
            tex = _swapChain.GetBuffer<ID3D11Texture2D>(0);
            ownTex = true;
        }
        if (tex is null)
            return false;

        try
        {
            var desc = tex.Description;
            int width = (int)desc.Width;
            int height = (int)desc.Height;
            if (width <= 0 || height <= 0)
                return false;

            var stagingDesc = new Texture2DDescription
            {
                Width = desc.Width,
                Height = desc.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read,
                MiscFlags = ResourceOptionFlags.None
            };

            using var staging = _device.CreateTexture2D(stagingDesc);
            _context.CopyResource(staging, tex);
            var mapped = _context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                int stride = width * 4;
                byte[] pixels = new byte[stride * height];
                for (int row = 0; row < height; row++)
                {
                    Marshal.Copy(mapped.DataPointer + row * (int)mapped.RowPitch, pixels, row * stride, stride);
                }

                var bmp = BitmapSource.Create(
                    width, height, 96, 96,
                    System.Windows.Media.PixelFormats.Bgra32,
                    null, pixels, stride);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                string? dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                using var fs = File.Create(filePath);
                encoder.Save(fs);
                return true;
            }
            finally
            {
                _context.Unmap(staging, 0);
            }
        }
        finally
        {
            if (ownTex)
                tex.Dispose();
        }
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _hwndHost = CreateHostWindow(hwndParent.Handle);
        WindowReady?.Invoke();
        return new HandleRef(this, _hwndHost);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        nint instanceHandle = hwnd.Handle != nint.Zero
            ? GetWindowLongPtr(hwnd.Handle, GWLP_USERDATA)
            : nint.Zero;

        if (hwnd.Handle != nint.Zero)
            SetWindowLongPtr(hwnd.Handle, GWLP_USERDATA, nint.Zero);

        try
        {
            Cleanup();
        }
        finally
        {
            try
            {
                if (hwnd.Handle != nint.Zero && !DestroyWindow(hwnd.Handle))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally
            {
                if (instanceHandle != nint.Zero)
                {
                    var handle = GCHandle.FromIntPtr(instanceHandle);
                    if (handle.IsAllocated)
                        handle.Free();
                }
                _hwndHost = nint.Zero;
                _trackingMouseLeave = false;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        try
        {
            if (disposing)
                Cleanup();
        }
        finally
        {
            base.Dispose(disposing);
            if (disposing)
                GC.SuppressFinalize(this);
        }
    }

    protected virtual void Cleanup()
    {
    }

    #region Native Win32 Interop
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint newLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ScreenToClient(nint hWnd, ref POINT point);

    [DllImport("user32.dll")]
    private static extern nint SetCapture(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern nint GetCapture();

    [DllImport("user32.dll")]
    private static extern nint SetFocus(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint LoadCursor(nint hInstance, int lpCursorName);

    [DllImport("user32.dll")]
    private static extern nint SetCursor(nint hCursor);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    [DllImport("user32.dll")]
    protected static extern bool GetClientRect(nint hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    protected struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public nint hwndTrack;
        public uint dwHoverTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
    }

    private new delegate nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern short RegisterClass([In] ref WNDCLASS lpWndClass);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern nint CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName,
        int dwStyle, int x, int y, int nWidth, int nHeight,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    private static nint DefWindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
        => DefWindowProcW(hWnd, msg, wParam, lParam);

    private static readonly WndProc s_WndProc = CustomWndProc;

    private static bool IsKeyDown(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    private static D3DHost? GetHostInstance(nint hWnd)
    {
        nint userData = GetWindowLongPtr(hWnd, GWLP_USERDATA);
        if (userData == nint.Zero)
            return null;

        var gcHandle = GCHandle.FromIntPtr(userData);
        return gcHandle.IsAllocated ? gcHandle.Target as D3DHost : null;
    }

    private static nint CustomWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_PAINT:
                GetHostInstance(hWnd)?.PaintRequested?.Invoke();
                break;

            case WM_SETCURSOR:
            {
                if ((lParam.ToInt32() & 0xFFFF) == HTCLIENT)
                {
                    var host = GetHostInstance(hWnd);
                    if (host is not null)
                    {
                        SetCursor(LoadCursor(nint.Zero, MapCursorId(host._currentCursor)));
                        return (nint)1;
                    }
                }
                break;
            }

            case WM_MOUSEMOVE:
            {
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                var host = GetHostInstance(hWnd);
                if (host is not null)
                {
                    if (!host._trackingMouseLeave)
                    {
                        var tme = new TRACKMOUSEEVENT
                        {
                            cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                            dwFlags = TME_LEAVE,
                            hwndTrack = hWnd,
                            dwHoverTime = 0
                        };
                        host._trackingMouseLeave = TrackMouseEvent(ref tme);
                    }
                    host.MouseMove?.Invoke(x, y);
                }
                break;
            }

            case WM_MOUSELEAVE:
            {
                var host = GetHostInstance(hWnd);
                if (host is not null)
                {
                    host._trackingMouseLeave = false;
                    host.MouseLeaveHost?.Invoke();
                }
                break;
            }

            case WM_LBUTTONDOWN:
            {
                SetFocus(hWnd);
                SetCapture(hWnd);
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                int keyState = (int)(wParam.ToInt64() & 0xFFFF);
                bool ctrl = (keyState & MK_CONTROL) != 0;
                bool shift = (keyState & MK_SHIFT) != 0;
                bool alt = IsKeyDown(VK_MENU);
                var host = GetHostInstance(hWnd);
                host?.MouseLeftButtonDownAt?.Invoke(x, y);
                host?.MouseLeftButtonDownWithModifiers?.Invoke(x, y, ctrl, shift, alt);
                break;
            }

            case WM_LBUTTONUP:
            {
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseLeftButtonUpAt?.Invoke(x, y);
                if (GetCapture() == hWnd)
                    ReleaseCapture();
                break;
            }

            case WM_LBUTTONDBLCLK:
            {
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseDoubleClickAt?.Invoke(x, y);
                break;
            }

            case WM_RBUTTONDOWN:
            {
                SetFocus(hWnd);
                SetCapture(hWnd);
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseRightButtonDownAt?.Invoke(x, y);
                break;
            }

            case WM_RBUTTONUP:
            {
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseRightButtonUpAt?.Invoke(x, y);
                if (GetCapture() == hWnd)
                    ReleaseCapture();
                break;
            }

            case WM_MBUTTONDOWN:
            {
                SetFocus(hWnd);
                SetCapture(hWnd);
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseMiddleButtonDownAt?.Invoke(x, y);
                break;
            }

            case WM_MBUTTONUP:
            {
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseMiddleButtonUpAt?.Invoke(x, y);
                if (GetCapture() == hWnd)
                    ReleaseCapture();
                break;
            }

            case WM_XBUTTONDOWN:
            {
                int xButton = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseXButtonDown?.Invoke(xButton);
                return (nint)1;
            }

            case WM_MOUSEWHEEL:
            {
                int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                int keyState = (int)(wParam.ToInt64() & 0xFFFF);
                bool ctrl = (keyState & MK_CONTROL) != 0;
                bool shift = (keyState & MK_SHIFT) != 0;
                var point = new POINT
                {
                    X = (short)(lParam.ToInt32() & 0xFFFF),
                    Y = (short)((lParam.ToInt32() >> 16) & 0xFFFF)
                };
                int screenY = point.Y;
                bool converted = ScreenToClient(hWnd, ref point);
                GetHostInstance(hWnd)?.OnHostMouseWheel(delta, point.X, point.Y, screenY, converted, ctrl, shift);
                break;
            }

            case WM_KEYDOWN:
            {
                int vk = (int)wParam;
                var host = GetHostInstance(hWnd);
                if (host is not null)
                {
                    host.KeyPressed?.Invoke(vk);
                    host.KeyPressedWithModifiers?.Invoke(vk, IsKeyDown(VK_CONTROL), IsKeyDown(VK_SHIFT), IsKeyDown(VK_MENU));
                }
                break;
            }
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void OnHostMouseWheel(int delta, int x, int y, int screenY, bool converted, bool ctrl, bool shift)
    {
        MouseWheel?.Invoke(delta, screenY);
        if (converted)
        {
            MouseWheelAt?.Invoke(delta, x, y);
            MouseWheelWithModifiers?.Invoke(delta, x, y, ctrl, shift);
        }
    }

    private nint CreateHostWindow(nint parent)
    {
        double scaleX = 1, scaleY = 1;
        var src = PresentationSource.FromVisual(this);
        if (src is not null)
        {
            scaleX = src.CompositionTarget.TransformToDevice.M11;
            scaleY = src.CompositionTarget.TransformToDevice.M22;
        }
        int width = Math.Max(1, (int)Math.Round(ActualWidth * scaleX));
        int height = Math.Max(1, (int)Math.Round(ActualHeight * scaleY));

        lock (s_classLock)
        {
            if (!s_classRegistered)
            {
                var wc = new WNDCLASS
                {
                    style = CS_DBLCLKS,
                    lpfnWndProc = s_WndProc,
                    hCursor = LoadCursor(nint.Zero, IDC_ARROW),
                    lpszClassName = HostWindowClass
                };
                RegisterClass(ref wc);
                s_classRegistered = true;
            }
        }

        var handle = GCHandle.Alloc(this);
        var hwnd = CreateWindowEx(
            0, HostWindowClass, string.Empty,
            WS_CHILD | WS_VISIBLE,
            0, 0, width, height,
            parent, nint.Zero, nint.Zero,
            (nint)handle);

        if (hwnd == nint.Zero)
        {
            handle.Free();
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        SetWindowLongPtr(hwnd, GWLP_USERDATA, (nint)handle);
        return hwnd;
    }
    #endregion
}
