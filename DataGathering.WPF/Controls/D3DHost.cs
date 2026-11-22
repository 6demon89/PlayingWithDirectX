using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DataGathering.WPF.Control;

public class D3DHost : HwndHost, IDisposable
{
    protected nint _hwndHost;
    private const string HostWindowClass = "D3DHostWindowClass";

    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WM_PAINT = 0x000F;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_KEYDOWN = 0x0100;
    private const int GWLP_USERDATA = -21;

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
            }
        }
    }

    public new event Action<int, int>? MouseMove;
    public new event Action<int, int>? MouseWheel;
    public event Action<int, int, int>? MouseWheelAt;
    public event Action<int, int>? MouseLeftButtonDownAt;
    public event Action<int, int>? MouseLeftButtonUpAt;
    public event Action? WindowReady;
    public event Action? PaintRequested;


    protected bool _chartDirty = true;
    protected bool _gridDirty = true;
    protected bool _needsRender = true;
    protected bool _ignoreDirty = false;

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

    #region InputCapture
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

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private static readonly WndProc s_WndProc = CustomWndProc;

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
            case WM_MOUSEMOVE:
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)(lParam.ToInt32() >> 16 & 0xFFFF);
                GetHostInstance(hWnd)?.OnHostMouseMove(x, y);
                break;
            case WM_LBUTTONDOWN:
                SetCapture(hWnd);
                x = (short)(lParam.ToInt32() & 0xFFFF);
                y = (short)(lParam.ToInt32() >> 16 & 0xFFFF);
                GetHostInstance(hWnd)?.MouseLeftButtonDownAt?.Invoke(x, y);
                break;
            case WM_LBUTTONUP:
                x = (short)(lParam.ToInt32() & 0xFFFF);
                y = (short)(lParam.ToInt32() >> 16 & 0xFFFF);
                GetHostInstance(hWnd)?.MouseLeftButtonUpAt?.Invoke(x, y);
                if (GetCapture() == hWnd)
                    ReleaseCapture();
                break;
            case WM_MOUSEWHEEL:
                int delta = (short)(wParam.ToInt64() >> 16 & 0xFFFF);
                var point = new POINT
                {
                    X = (short)(lParam.ToInt32() & 0xFFFF),
                    Y = (short)(lParam.ToInt32() >> 16 & 0xFFFF)
                };
                int screenY = point.Y;
                bool converted = ScreenToClient(hWnd, ref point);
                GetHostInstance(hWnd)?.OnHostMouseWheel(delta, point.X, point.Y, screenY, converted);
                break;
            case WM_KEYDOWN:
                // Handle key down if needed
                break;

        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void OnHostMouseWheel(int delta, int x, int y, int screenY, bool converted)
    {
        MouseWheel?.Invoke(delta, screenY);
        if (converted)
            MouseWheelAt?.Invoke(delta, x, y);
        else
            System.Diagnostics.Debug.WriteLine($"ScreenToClient failed: {Marshal.GetLastWin32Error()}");
    }

    private void OnHostMouseMove(int x, int y) => MouseMove?.Invoke(x, y);
    #endregion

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

    [DllImport("user32.dll")]
    protected static extern bool GetClientRect(nint hWnd, out RECT rect);

    [StructLayout(LayoutKind.Sequential)]
    protected struct RECT { public int Left, Top, Right, Bottom; }

    #region DXResources
    // D3D/Swapchain
    protected ID3D11Device? _device;
    protected ID3D11DeviceContext? _context;
    protected IDXGISwapChain1? _swapChain;
    protected ID3D11RenderTargetView? _renderTargetView;
    protected int _backbufferWidth = 1, _backbufferHeight = 1;

    // Pipeline bits
    protected ID3D11VertexShader? _vertexShader;
    protected ID3D11PixelShader? _pixelShader;
    protected ID3D11InputLayout? _inputLayout;
    protected ID3D11Buffer? _constBuffer;     // constants
    protected ID3D11Buffer? _gridVisualBuffer; // optional grid

    // D2D/DWrite resources
    protected Vortice.Direct2D1.ID2D1Factory1? _d2dFactory;
    protected Vortice.Direct2D1.ID2D1DeviceContext? _d2dContext;
    protected Vortice.DirectWrite.IDWriteFactory? _dwriteFactory;
    protected Vortice.DirectWrite.IDWriteTextFormat? _labelFormat;
    protected Vortice.DirectWrite.IDWriteTextFormat? _tooltipLabelFormat;

    // States
    protected ID3D11RasterizerState? _rasterizerState;
    protected ID3D11BlendState? _blend;
    #endregion

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _hwndHost = CreateHostWindow(hwndParent.Handle);
        WindowReady?.Invoke();
        return new HandleRef(this, _hwndHost);
    }

    private nint CreateHostWindow(nint parent)
    {
        // DPI scale
        double scaleX = 1, scaleY = 1;
        var src = PresentationSource.FromVisual(this);
        if (src is not null)
        {
            scaleX = src.CompositionTarget.TransformToDevice.M11;
            scaleY = src.CompositionTarget.TransformToDevice.M22;
        }
        int width = Math.Max(1, (int)Math.Round(ActualWidth * scaleX));
        int height = Math.Max(1, (int)Math.Round(ActualHeight * scaleY));

        var wc = new WNDCLASS
        {
            lpfnWndProc = s_WndProc,
            lpszClassName = HostWindowClass
        };
        RegisterClass(ref wc);

        // Pin 'this' so it won't be GC'd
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
}
