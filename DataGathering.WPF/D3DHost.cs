using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DataGathering.WPF;

public class D3DHost : HwndHost, IDisposable
{
    protected IntPtr _hwndHost;
    private const string HostWindowClass = "D3DHostWindowClass";

    private const int WS_CHILD = 0x40000000;
    private const int WS_VISIBLE = 0x10000000;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_KEYDOWN = 0x0100;
    private const int GWLP_USERDATA = -21;

    protected override void DestroyWindowCore(HandleRef hwnd) => Cleanup();

    public new event Action<int, int>? MouseMove;
    public new event Action<int, int>? MouseWheel;
    public event Action? WindowReady;


    protected bool _chartDirty = true;
    protected bool _gridDirty = true;
    protected bool _ignoreDirty = false;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Cleanup();
            GC.SuppressFinalize(this);
        }
    }

    protected virtual void Cleanup()
    {

    }

    #region InputCapture
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr newLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    private static readonly WndProc s_WndProc = CustomWndProc;

    private static IntPtr CustomWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_MOUSEMOVE:
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);

                // Retrieve the instance from window userdata
                var gcHandle = (GCHandle)GetWindowLongPtr(hWnd, GWLP_USERDATA);
                if (gcHandle.Target is D3DHost host)
                    host.OnHostMouseMove(x, y);
                break;
            case WM_MOUSEWHEEL:
                // Handle mouse wheel if needed
                int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                gcHandle = (GCHandle)GetWindowLongPtr(hWnd, GWLP_USERDATA);
                if (gcHandle.Target is D3DHost host2)
                    host2.OnHostMouseWheel(delta, y);
                break;
            case WM_KEYDOWN:
                // Handle key down if needed
                break;

        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void OnHostMouseWheel(int delta, int y) => MouseWheel?.Invoke(delta, y);
    private void OnHostMouseMove(int x, int y) => MouseMove?.Invoke(x, y);
    #endregion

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

    private new delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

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
    protected static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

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

    private IntPtr CreateHostWindow(IntPtr parent)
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
            parent, IntPtr.Zero, IntPtr.Zero,
            (IntPtr)handle);

        SetWindowLongPtr(hwnd, GWLP_USERDATA, (IntPtr)handle);
        return hwnd;
    }
}
