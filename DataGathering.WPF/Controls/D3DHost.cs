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

    private const uint CS_DBLCLKS = 0x0008;
    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WM_PAINT = 0x000F;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MOUSELEAVE = 0x02A3;
    private const int GWLP_USERDATA = -21;
    private const int MK_SHIFT = 0x0004;
    private const int MK_CONTROL = 0x0008;
    private const uint TME_LEAVE = 0x00000002;
    private const int IDC_ARROW = 32512;

    private bool _trackingMouseLeave;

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

    public new event Action<int, int>? MouseMove;
    public event Action? MouseLeaveHost;
    public new event Action<int, int>? MouseWheel;
    public event Action<int, int, int>? MouseWheelAt;
    public event Action<int, int, int, bool, bool>? MouseWheelWithModifiers;
    public event Action<int, int>? MouseLeftButtonDownAt;
    public event Action<int, int>? MouseLeftButtonUpAt;
    public event Action<int, int>? MouseDoubleClickAt;
    public event Action<int, int>? MouseRightButtonDownAt;
    public event Action<int, int>? MouseRightButtonUpAt;
    public event Action<int>? KeyPressed;
    public event Action? WindowReady;
    public event Action? PaintRequested;

    protected bool _chartDirty = true;
    protected bool _gridDirty = true;
    protected bool _sceneDirty = true;
    protected bool _overlayDirty = true;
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

    [DllImport("user32.dll")]
    private static extern nint SetFocus(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint LoadCursor(nint hInstance, int lpCursorName);

    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public nint hwndTrack;
        public uint dwHoverTime;
    }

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
                    host.OnHostMouseMove(x, y);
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
                GetHostInstance(hWnd)?.MouseLeftButtonDownAt?.Invoke(x, y);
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
                GetHostInstance(hWnd)?.KeyPressed?.Invoke((int)wParam);
                break;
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
    protected ID3D11Device? _device;
    protected ID3D11DeviceContext? _context;
    protected IDXGISwapChain1? _swapChain;
    protected ID3D11RenderTargetView? _renderTargetView;
    protected int _backbufferWidth = 1, _backbufferHeight = 1;

    protected ID3D11VertexShader? _vertexShader;
    protected ID3D11PixelShader? _pixelShader;
    protected ID3D11InputLayout? _inputLayout;
    protected ID3D11Buffer? _constBuffer;
    protected ID3D11Buffer? _gridVisualBuffer;

    protected Vortice.Direct2D1.ID2D1Factory1? _d2dFactory;
    protected Vortice.Direct2D1.ID2D1DeviceContext? _d2dContext;
    protected Vortice.DirectWrite.IDWriteFactory? _dwriteFactory;
    protected Vortice.DirectWrite.IDWriteTextFormat? _labelFormat;
    protected Vortice.DirectWrite.IDWriteTextFormat? _yLabelFormat;
    protected Vortice.DirectWrite.IDWriteTextFormat? _tooltipLabelFormat;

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
            style = CS_DBLCLKS,
            lpfnWndProc = s_WndProc,
            hCursor = LoadCursor(nint.Zero, IDC_ARROW),
            lpszClassName = HostWindowClass
        };
        RegisterClass(ref wc);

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
