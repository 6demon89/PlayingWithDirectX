// D3DHost.cs: Reusable Win32 child-window host (`D3DHost`) that embeds hardware-accelerated Direct3D 11,
// DXGI SwapChain, Direct2D, and DirectWrite graphics inside a WPF (Windows Presentation Foundation) UI.
// Think of it like mounting a dedicated high-speed gaming monitor directly inside a picture frame: WPF handles
// the surrounding window layout while this host gives GPU shaders direct access to a real native Win32 `HWND`
// for 60+ FPS chart drawing, crisp Direct2D text, PNG export, DPI scaling, and low-latency mouse/keyboard input.
// Fits in DataGathering.Charts.Controls as the base class for `D3DChartHost` and all specialized chart controls.
// C# keywords used: `public`, `class`, `: HwndHost` (WPF native-window wrapper), `IDisposable` (cleanup contract),
// `protected`, `virtual`/`override` (subclass extensibility), `static readonly`, `const`, `nint` (native handle),
// `[DllImport]` / `[StructLayout]` (Win32 P/Invoke interop), `delegate`, and private/protected nested `struct`s.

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

/// <summary>
/// Reusable Win32 HWND host for hardware-accelerated Direct3D 11 + Direct2D + DirectWrite WPF controls.
/// Provides full low-latency native mouse, wheel, middle-button, XButton, keyboard, DPI-resize, and cursor support.
/// </summary>
/// <remarks>
/// C# syntax &amp; architecture notes for beginners:
/// <list type="bullet">
/// <item><description><c>HwndHost</c>: A WPF class that wraps a native Win32 child window handle (<c>HWND</c>) so GPU APIs can draw directly onto it.</description></item>
/// <item><description><c>IDisposable</c>: A C# interface indicating this class owns unmanaged native/GPU resources that must be explicitly released when no longer needed.</description></item>
/// <item><description><c>protected</c> members are accessible to this class and any chart subclasses that inherit from it; <c>private</c> members are internal only.</description></item>
/// <item><description>Nullable types (<c>?</c>, e.g., <c>ID3D11Device?</c>) mean a variable may legally hold <c>null</c> before initialization or after cleanup.</description></item>
/// </list>
/// </remarks>
public class D3DHost : HwndHost, IDisposable
{
    /// <summary>
    /// Stores the native Win32 window handle (<c>HWND</c>) created for this control.
    /// <c>nint</c> is a platform-sized integer (64-bit on x64 Windows) used to hold native memory addresses or OS handles.
    /// </summary>
    protected nint _hwndHost;

    /// <summary>
    /// Unique Win32 window class name registered once per process for all <see cref="D3DHost"/> child windows.
    /// <c>const</c> means a compile-time constant whose value never changes.
    /// </summary>
    private const string HostWindowClass = "DataGatheringCharts_D3DHostWindowClass";

    // --- Win32 Window Class & Window Style Constants ---
    // These hexadecimal flags come from the Windows SDK (WinUser.h) and configure how CreateWindowEx/RegisterClass behave.
    /// <summary>Class style flag enabling double-click messages (<c>WM_LBUTTONDBLCLK</c>) on this window.</summary>
    private const uint CS_DBLCLKS = 0x0008;
    /// <summary>Window style flag marking the window as a child embedded inside a parent window.</summary>
    private const int WS_CHILD = 0x40000000;
    /// <summary>Window style flag making the child window initially visible when created.</summary>
    private const int WS_VISIBLE = 0x10000000;

    // --- Win32 Window Message Identifiers (WM_*) ---
    // Windows sends numeric message codes to our CustomWndProc callback whenever events occur.
    /// <summary>Message sent by Windows when the client area needs repainting.</summary>
    private const int WM_PAINT = 0x000F;
    /// <summary>Message sent to query/set the mouse cursor shape when moving over the window.</summary>
    private const int WM_SETCURSOR = 0x0020;
    /// <summary>Message sent when a non-system key is pressed while this window has focus.</summary>
    private const int WM_KEYDOWN = 0x0100;
    /// <summary>Message sent whenever the mouse cursor moves inside the window.</summary>
    private const int WM_MOUSEMOVE = 0x0200;
    /// <summary>Message sent when the left mouse button is pressed.</summary>
    private const int WM_LBUTTONDOWN = 0x0201;
    /// <summary>Message sent when the left mouse button is released.</summary>
    private const int WM_LBUTTONUP = 0x0202;
    /// <summary>Message sent when the left mouse button is double-clicked.</summary>
    private const int WM_LBUTTONDBLCLK = 0x0203;
    /// <summary>Message sent when the right mouse button is pressed.</summary>
    private const int WM_RBUTTONDOWN = 0x0204;
    /// <summary>Message sent when the right mouse button is released.</summary>
    private const int WM_RBUTTONUP = 0x0205;
    /// <summary>Message sent when the middle mouse button (wheel click) is pressed.</summary>
    private const int WM_MBUTTONDOWN = 0x0207;
    /// <summary>Message sent when the middle mouse button is released.</summary>
    private const int WM_MBUTTONUP = 0x0208;
    /// <summary>Message sent when the mouse wheel is rotated.</summary>
    private const int WM_MOUSEWHEEL = 0x020A;
    /// <summary>Message sent when an extra mouse button (X1/X2, e.g., Back/Forward) is pressed.</summary>
    private const int WM_XBUTTONDOWN = 0x020B;
    /// <summary>Message sent when the mouse cursor leaves the tracked client area.</summary>
    private const int WM_MOUSELEAVE = 0x02A3;

    // --- Win32 Input, Hit-Test, and Window-Data Constants ---
    /// <summary>Index passed to GetWindowLongPtr/SetWindowLongPtr to store a per-window user pointer (our GCHandle).</summary>
    private const int GWLP_USERDATA = -21;
    /// <summary>Mouse key-state bitmask indicating the Shift key is held during a mouse message.</summary>
    private const int MK_SHIFT = 0x0004;
    /// <summary>Mouse key-state bitmask indicating the Ctrl key is held during a mouse message.</summary>
    private const int MK_CONTROL = 0x0008;
    /// <summary>Virtual-key code for Shift, used with GetKeyState.</summary>
    private const int VK_SHIFT = 0x10;
    /// <summary>Virtual-key code for Control, used with GetKeyState.</summary>
    private const int VK_CONTROL = 0x11;
    /// <summary>Virtual-key code for Alt (called Menu in Win32), used with GetKeyState.</summary>
    private const int VK_MENU = 0x12;
    /// <summary>Flag for TrackMouseEvent requesting a WM_MOUSELEAVE notification when the cursor exits.</summary>
    private const uint TME_LEAVE = 0x00000002;
    /// <summary>Hit-test result code meaning the cursor is inside the window's client (drawing) area.</summary>
    private const int HTCLIENT = 1;

    // --- Win32 System Cursor Resource IDs (IDC_*) ---
    // Passed to LoadCursor(0, id) to retrieve standard OS-themed cursors.
    /// <summary>Standard arrow cursor ID.</summary>
    private const int IDC_ARROW = 32512;
    /// <summary>Crosshair cursor ID.</summary>
    private const int IDC_CROSS = 32515;
    /// <summary>Horizontal resize cursor ID.</summary>
    private const int IDC_SIZEWE = 32644;
    /// <summary>Vertical resize cursor ID.</summary>
    private const int IDC_SIZENS = 32645;
    /// <summary>Four-way move cursor ID.</summary>
    private const int IDC_SIZEALL = 32646;
    /// <summary>Hand pointer cursor ID.</summary>
    private const int IDC_HAND = 32649;

    // --- DirectX / DXGI / Direct2D Device-Lost HRESULT Error Codes ---
    // `unchecked((int)0x...)` tells C# to allow converting an unsigned 32-bit hex literal with the high bit set into a signed 32-bit `int` without overflow error.
    /// <summary>DXGI error meaning the GPU was physically removed, reset, or its driver was upgraded.</summary>
    private const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    /// <summary>DXGI error meaning the GPU device reset due to a badly formed command or timeout (TDR).</summary>
    private const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0007);
    /// <summary>DXGI error indicating an internal display driver fault that requires recreating the device.</summary>
    private const int DXGI_ERROR_DRIVER_INTERNAL_ERROR = unchecked((int)0x887A0020);
    /// <summary>Direct2D error indicating the render target must be torn down and recreated.</summary>
    private const int D2DERR_RECREATE_TARGET = unchecked((int)0x8899000C);

    /// <summary>
    /// Checks whether a thrown exception represents a GPU "device lost" condition where the Direct3D/Direct2D
    /// device and swap chain must be destroyed and recreated.
    /// </summary>
    /// <param name="ex">The exception caught during rendering or swap-chain resizing.</param>
    /// <returns><c>true</c> if the exception is a known DXGI/Direct2D device-lost HRESULT; otherwise, <c>false</c>.</returns>
    protected static bool IsDeviceLostException(Exception ex)
    {
        // Pattern-match `ex` to see if it is a SharpGenException (the COM wrapper exception used by Vortice).
        if (ex is SharpGenException sg)
        {
            // Extract the numeric 32-bit COM HRESULT error code.
            int code = sg.ResultCode.Code;
            // Compare against the four known recoverable GPU reset/device-lost codes.
            return code == DXGI_ERROR_DEVICE_REMOVED
                || code == DXGI_ERROR_DEVICE_RESET
                || code == DXGI_ERROR_DRIVER_INTERNAL_ERROR
                || code == D2DERR_RECREATE_TARGET;
        }
        // Any other exception type is not classified as a GPU device-lost condition.
        return false;
    }

    /// <summary>
    /// Determines whether the host window is currently minimized, hidden, or zero-sized so rendering can be skipped safely.
    /// </summary>
    /// <returns><c>true</c> if the window should not be rendered right now; otherwise, <c>false</c>.</returns>
    protected bool IsHostMinimizedOrHidden()
    {
        // Skip rendering if the native handle has not been created yet or WPF says the control is collapsed/hidden.
        if (_hwndHost == nint.Zero || Visibility != Visibility.Visible || !IsVisible)
            return true;
        // Ask Windows if the native window (or its ancestor) is minimized to the taskbar (`IsIconic`).
        if (IsIconic(_hwndHost))
            return true;
        // Query the actual client pixel rectangle; if width or height is <= 0, there is nowhere to draw.
        if (GetClientRect(_hwndHost, out var rc))
            return (rc.Right - rc.Left) <= 0 || (rc.Bottom - rc.Top) <= 0;
        // Otherwise the host window appears valid and visible.
        return false;
    }

    /// <summary>Tracks whether Win32 <c>TrackMouseEvent</c> is actively watching for cursor exit on this window.</summary>
    private bool _trackingMouseLeave;
    /// <summary>Remembers the currently requested cursor shape so <c>WM_SETCURSOR</c> can restore it without redundant API calls.</summary>
    private HostCursorKind _currentCursor = HostCursorKind.Arrow;
    /// <summary>Process-wide flag recording whether <see cref="HostWindowClass"/> has already been registered with Windows.</summary>
    private static bool s_classRegistered;
    /// <summary>Synchronization lock object (<c>readonly</c> so the lock reference cannot change) ensuring thread-safe window class registration.</summary>
    private static readonly object s_classLock = new();

    #region Events
    /// <summary>Raised when the mouse moves inside the native host window; passes client pixel coordinates <c>(x, y)</c>. Uses <c>new</c> to intentionally hide WPF's inherited <c>MouseMove</c> event with a direct coordinate signature.</summary>
    public new event Action<int, int>? MouseMove;
    /// <summary>Raised when the mouse cursor leaves the native host window client area.</summary>
    public event Action? MouseLeaveHost;
    /// <summary>Raised on mouse-wheel scroll; passes <c>(delta, screenY)</c>. Uses <c>new</c> to replace the inherited WPF event.</summary>
    public new event Action<int, int>? MouseWheel;
    /// <summary>Raised on mouse-wheel scroll with client-relative cursor position <c>(delta, x, y)</c>.</summary>
    public event Action<int, int, int>? MouseWheelAt;
    /// <summary>Raised on mouse-wheel scroll with <c>(delta, x, y, ctrlHeld, shiftHeld)</c>.</summary>
    public event Action<int, int, int, bool, bool>? MouseWheelWithModifiers;
    /// <summary>Raised when the left mouse button is pressed at client coordinates <c>(x, y)</c>.</summary>
    public event Action<int, int>? MouseLeftButtonDownAt;
    /// <summary>Raised when the left mouse button is pressed with modifier keys <c>(x, y, ctrlHeld, shiftHeld, altHeld)</c>.</summary>
    public event Action<int, int, bool, bool, bool>? MouseLeftButtonDownWithModifiers;
    /// <summary>Raised when the left mouse button is released at client coordinates <c>(x, y)</c>.</summary>
    public event Action<int, int>? MouseLeftButtonUpAt;
    /// <summary>Raised when the left mouse button is double-clicked at client coordinates <c>(x, y)</c>.</summary>
    public event Action<int, int>? MouseDoubleClickAt;
    /// <summary>Raised when the right mouse button is pressed at client coordinates <c>(x, y)</c>.</summary>
    public event Action<int, int>? MouseRightButtonDownAt;
    /// <summary>Raised when the right mouse button is released at client coordinates <c>(x, y)</c>.</summary>
    public event Action<int, int>? MouseRightButtonUpAt;
    /// <summary>Raised when the middle mouse button is pressed at client coordinates <c>(x, y)</c>.</summary>
    public event Action<int, int>? MouseMiddleButtonDownAt;
    /// <summary>Raised when the middle mouse button is released at client coordinates <c>(x, y)</c>.</summary>
    public event Action<int, int>? MouseMiddleButtonUpAt;
    /// <summary>Raised when an extra mouse button (X1/X2) is pressed; passes the button flag integer.</summary>
    public event Action<int>? MouseXButtonDown;
    /// <summary>Raised when a keyboard key is pressed while the host window has focus; passes the Win32 virtual-key code.</summary>
    public event Action<int>? KeyPressed;
    /// <summary>Raised when a keyboard key is pressed with modifier state <c>(vk, ctrlHeld, shiftHeld, altHeld)</c>.</summary>
    public event Action<int, bool, bool, bool>? KeyPressedWithModifiers;
    /// <summary>Raised once after <see cref="BuildWindowCore"/> finishes creating the native Win32 child <c>HWND</c>.</summary>
    public event Action? WindowReady;
    /// <summary>Raised when Windows sends <c>WM_PAINT</c> asking the control to redraw its surface.</summary>
    public event Action? PaintRequested;
    #endregion

    #region DirtyFlags
    // "Dirty flags" track which layers need to be rebuilt or redrawn on the next render frame, avoiding wasted GPU work when nothing changed.
    /// <summary>Indicates series data or axis ranges changed and chart GPU buffers need updating.</summary>
    protected bool _chartDirty = true;
    /// <summary>Indicates background grid lines or tick geometry need updating.</summary>
    protected bool _gridDirty = true;
    /// <summary>Indicates the 3D/2D scene needs re-rendering.</summary>
    protected bool _sceneDirty = true;
    /// <summary>Indicates 2D Direct2D overlays (labels, legends, tooltips, or vector charts) need redrawing.</summary>
    protected bool _overlayDirty = true;
    /// <summary>Temporarily suppresses dirty-flag propagation during batch updates.</summary>
    protected bool _ignoreDirty = false;
    #endregion

    #region DXResources
    /// <summary>The primary Direct3D 11 hardware device used to allocate GPU textures, shaders, and buffers.</summary>
    protected ID3D11Device? _device;
    /// <summary>The immediate Direct3D 11 device context used to record and submit GPU draw/copy commands.</summary>
    protected ID3D11DeviceContext? _context;
    /// <summary>The DXGI swap chain managing front/back frame buffers presented to the native <c>HWND</c>.</summary>
    protected IDXGISwapChain1? _swapChain;
    /// <summary>View binding the swap chain's backbuffer texture as a Direct3D 11 render target.</summary>
    protected ID3D11RenderTargetView? _renderTargetView;
    /// <summary>Current width of the swap-chain backbuffer in physical pixels (minimum 1).</summary>
    protected int _backbufferWidth = 1;
    /// <summary>Current height of the swap-chain backbuffer in physical pixels (minimum 1).</summary>
    protected int _backbufferHeight = 1;

    /// <summary>Compiled HLSL vertex shader used by Direct3D chart subclasses.</summary>
    protected ID3D11VertexShader? _vertexShader;
    /// <summary>Compiled HLSL pixel shader used by Direct3D chart subclasses.</summary>
    protected ID3D11PixelShader? _pixelShader;
    /// <summary>Describes how vertex buffer bytes map to vertex shader input attributes.</summary>
    protected ID3D11InputLayout? _inputLayout;
    /// <summary>GPU constant buffer holding transform/viewport parameters for shaders.</summary>
    protected ID3D11Buffer? _constBuffer;
    /// <summary>GPU vertex/instance buffer storing grid visual geometry.</summary>
    protected ID3D11Buffer? _gridVisualBuffer;

    /// <summary>Direct2D factory used to create 2D devices and vector path geometries.</summary>
    protected ID2D1Factory1? _d2dFactory;
    /// <summary>Direct2D device context used to draw crisp 2D shapes, lines, arcs, and text onto the backbuffer.</summary>
    protected ID2D1DeviceContext? _d2dContext;
    /// <summary>DirectWrite factory used to create font and text layout formatting objects.</summary>
    protected IDWriteFactory? _dwriteFactory;
    /// <summary>DirectWrite text format for primary axis or slice labels.</summary>
    protected IDWriteTextFormat? _labelFormat;
    /// <summary>DirectWrite text format for Y-axis numeric labels.</summary>
    protected IDWriteTextFormat? _yLabelFormat;
    /// <summary>DirectWrite text format for legend and hover tooltip text.</summary>
    protected IDWriteTextFormat? _tooltipLabelFormat;
    /// <summary>DirectWrite text format for compact secondary annotations.</summary>
    protected IDWriteTextFormat? _smallFormat;

    /// <summary>Direct3D rasterizer state controlling culling, fill mode, and scissor/MSAA options.</summary>
    protected ID3D11RasterizerState? _rasterizerState;
    /// <summary>Direct3D blend state controlling alpha transparency blending for GPU primitives.</summary>
    protected ID3D11BlendState? _blend;
    /// <summary>Flags active on <see cref="_swapChain"/> (must be passed back to <c>ResizeBuffers</c>).</summary>
    protected SwapChainFlags _swapChainFlags = SwapChainFlags.None;
    /// <summary>Win32 waitable event handle exposed by <see cref="IDXGISwapChain2"/> when frame-latency waitable pacing is active.</summary>
    protected nint _frameLatencyWaitableObject;
    #endregion

    /// <summary>Gets the friendly model name of the active Direct3D 11 graphics adapter.</summary>
    public string ActiveGpuName { get; private set; } = "Default Hardware GPU";

    /// <summary>Gets <c>true</c> when the active Direct3D 11 graphics adapter is an NVIDIA GPU (<c>0x10DE</c>).</summary>
    public bool IsNvidiaGpu { get; private set; }

    /// <summary>
    /// Updates the native Win32 mouse cursor displayed over this host window if it differs from the current cursor.
    /// </summary>
    /// <param name="cursor">The desired cursor shape from <see cref="HostCursorKind"/>.</param>
    protected void SetHostCursor(HostCursorKind cursor)
    {
        // Guard clause: avoid calling Win32 SetCursor repeatedly when the cursor has not changed.
        if (_currentCursor == cursor)
            return;
        // Save the new cursor kind so WM_SETCURSOR also applies it when Windows queries the cursor.
        _currentCursor = cursor;
        // Only apply immediately if the native child window already exists.
        if (_hwndHost != nint.Zero)
            SetCursor(LoadCursor(nint.Zero, MapCursorId(cursor)));
    }

    /// <summary>
    /// Maps our <see cref="HostCursorKind"/> enum value to the corresponding Win32 <c>IDC_*</c> system cursor ID.
    /// Uses a C# switch expression (<c>=&gt;</c>) where <c>_</c> is the default/fallback branch.
    /// </summary>
    /// <param name="kind">The high-level cursor kind.</param>
    /// <returns>The integer Win32 cursor resource identifier.</returns>
    private static int MapCursorId(HostCursorKind kind) => kind switch
    {
        HostCursorKind.Cross => IDC_CROSS,
        HostCursorKind.Hand => IDC_HAND,
        HostCursorKind.SizeAll => IDC_SIZEALL,
        HostCursorKind.SizeWE => IDC_SIZEWE,
        HostCursorKind.SizeNS => IDC_SIZENS,
        _ => IDC_ARROW
    };

    /// <summary>
    /// Creates the core Direct3D 11 device (explicitly preferring the highest-performance hardware GPU
    /// such as a discrete NVIDIA GPU on hybrid systems), caps frame queuing to 1 frame, creates a
    /// low-latency waitable DXGI swap chain bound to <paramref name="hwnd"/>, and initializes Direct2D/DirectWrite.
    /// </summary>
    /// <param name="hwnd">The native Win32 window handle that will display rendered frames.</param>
    protected void InitializeD3DCore(nint hwnd)
    {
        // BgraSupport is required so Direct2D can interoperate with Direct3D 11 BGRA textures.
        var flags = DeviceCreationFlags.BgraSupport;
        // Prefer Direct3D feature level 11.1, falling back to 11.0 if the GPU driver only supports 11.0.
        FeatureLevel[] requested =
        [
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0
        ];

        // Clear any leftover waitable handle before recreating the device/swapchain.
        ReleaseFrameLatencyWaitableObject();
        _swapChainFlags = SwapChainFlags.None;

        // Explicitly pick the highest-performance non-software adapter (e.g., discrete NVIDIA RTX over Ryzen iGPU)
        // so Windows Optimus / hybrid graphics never routes frames through an integrated GPU.
        IDXGIAdapter1? preferredAdapter = TrySelectHighPerformanceAdapter();
        bool createdWithExplicitAdapter = false;
        if (preferredAdapter is not null)
        {
            using (preferredAdapter)
            {
                try
                {
                    AdapterDescription1 adapterDesc = preferredAdapter.Description1;
                    ActiveGpuName = string.IsNullOrWhiteSpace(adapterDesc.Description)
                        ? "Hardware GPU"
                        : adapterDesc.Description.Trim();
                    IsNvidiaGpu = adapterDesc.VendorId == 0x10DE;

                    // Direct3D 11 requires DriverType.Unknown whenever an explicit IDXGIAdapter is supplied.
                    Result createResult = D3D11CreateDevice(
                        preferredAdapter,
                        DriverType.Unknown,
                        flags,
                        requested,
                        out _device,
                        out _context);

                    createdWithExplicitAdapter = createResult.Success && _device is not null && _context is not null;
                    if (!createdWithExplicitAdapter)
                    {
                        _context?.Dispose();
                        _device?.Dispose();
                        _context = null;
                        _device = null;
                    }
                }
                catch
                {
                    _context?.Dispose();
                    _device?.Dispose();
                    _context = null;
                    _device = null;
                    createdWithExplicitAdapter = false;
                }
            }
        }

        if (!createdWithExplicitAdapter)
        {
            // Fallback: create the hardware GPU device on the default adapter and grab its immediate command context.
            _device = D3D11CreateDevice(DriverType.Hardware, flags, requested);
            _context = _device.ImmediateContext;
        }

        // NVIDIA / D3D11 driver optimization: limit pre-rendered queued frames at the DXGI device level to 1
        // so mouse pans/crosshairs never lag behind a multi-frame driver queue.
        try
        {
            using var dxgiDevice1 = _device!.QueryInterfaceOrNull<IDXGIDevice1>();
            dxgiDevice1?.SetMaximumFrameLatency(1);
        }
        catch
        {
            // Safe to ignore if the driver rejects SetMaximumFrameLatency.
        }

        // Walk the COM object hierarchy (Device -> Adapter -> DXGI Factory) to create a swap chain.
        // `using var` automatically calls Dispose() at the end of this method to release COM references.
        using var dxgiDevice = _device!.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        if (!createdWithExplicitAdapter)
        {
            using var adapter1 = adapter.QueryInterfaceOrNull<IDXGIAdapter1>();
            if (adapter1 is not null)
            {
                AdapterDescription1 adapterDesc = adapter1.Description1;
                ActiveGpuName = string.IsNullOrWhiteSpace(adapterDesc.Description)
                    ? "Hardware GPU"
                    : adapterDesc.Description.Trim();
                IsNvidiaGpu = adapterDesc.VendorId == 0x10DE;
            }
        }
        using var factory = adapter.GetParent<IDXGIFactory2>();

        // Configure a double-buffered flip-model swap chain matching the host window size (Width/Height = 0 auto-sizes to HWND).
        // Enable FrameLatencyWaitableObject so the CPU waits only for an actual free backbuffer slot without building a 3-frame NVIDIA queue.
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
            Height = 0,
            Flags = SwapChainFlags.FrameLatencyWaitableObject
        };

        // Bind the swap chain directly to our native child HWND; fall back without FrameLatencyWaitableObject if unsupported.
        try
        {
            _swapChain = factory.CreateSwapChainForHwnd(_device, hwnd, scDesc);
            _swapChainFlags = SwapChainFlags.FrameLatencyWaitableObject;
        }
        catch
        {
            scDesc.Flags = SwapChainFlags.None;
            _swapChainFlags = SwapChainFlags.None;
            _swapChain = factory.CreateSwapChainForHwnd(_device, hwnd, scDesc);
        }

        factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAll);

        if ((_swapChainFlags & SwapChainFlags.FrameLatencyWaitableObject) != 0)
        {
            try
            {
                using var swapChain2 = _swapChain.QueryInterfaceOrNull<IDXGISwapChain2>();
                if (swapChain2 is not null)
                {
                    swapChain2.MaximumFrameLatency = 1;
                    _frameLatencyWaitableObject = swapChain2.FrameLatencyWaitableObject;
                }
            }
            catch
            {
                _frameLatencyWaitableObject = nint.Zero;
            }
        }

        // Initialize Direct2D and DirectWrite on top of the same DXGI device for crisp 2D vector drawing and text.
        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>();
        using var d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
        _d2dContext = d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _dwriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>();
    }

    /// <summary>
    /// Selects the highest-performance non-software DXGI adapter (using <see cref="IDXGIFactory6"/> when available).
    /// </summary>
    private static IDXGIAdapter1? TrySelectHighPerformanceAdapter()
    {
        try
        {
            using var factory2 = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
            using var factory6 = factory2.QueryInterfaceOrNull<IDXGIFactory6>();
            if (factory6 is not null)
            {
                for (uint idx = 0; ; idx++)
                {
                    Result hr = factory6.EnumAdapterByGpuPreference<IDXGIAdapter1>(
                        idx,
                        GpuPreference.HighPerformance,
                        out IDXGIAdapter1? candidate);

                    if (hr.Failure || candidate is null)
                        break;

                    if ((candidate.Description1.Flags & AdapterFlags.Software) == 0)
                        return candidate;

                    candidate.Dispose();
                }
            }

            for (uint idx = 0; factory2.EnumAdapters1(idx, out IDXGIAdapter1? candidate).Success && candidate is not null; idx++)
            {
                if ((candidate.Description1.Flags & AdapterFlags.Software) == 0)
                    return candidate;

                candidate.Dispose();
            }
        }
        catch
        {
            // Ignore probing errors and allow default D3D11CreateDevice fallback.
        }

        return null;
    }

    /// <summary>
    /// Waits briefly (bounded to <paramref name="timeoutMs"/>) on the DXGI frame-latency waitable object
    /// so NVIDIA/D3D11 never stalls behind a multi-frame backbuffer queue while never deadlocking WPF.
    /// </summary>
    /// <param name="timeoutMs">Maximum wait time in milliseconds (default 16 ms = 1 60 Hz frame).</param>
    protected void WaitForNextFrameSlot(uint timeoutMs = 16)
    {
        if (_frameLatencyWaitableObject != nint.Zero)
            WaitForSingleObjectEx(_frameLatencyWaitableObject, timeoutMs, false);
    }

    /// <summary>
    /// Closes and clears the Win32 waitable handle acquired from <see cref="IDXGISwapChain2.FrameLatencyWaitableObject"/>.
    /// </summary>
    protected void ReleaseFrameLatencyWaitableObject()
    {
        if (_frameLatencyWaitableObject != nint.Zero)
        {
            CloseHandle(_frameLatencyWaitableObject);
            _frameLatencyWaitableObject = nint.Zero;
        }
    }

    /// <summary>
    /// Captures the current D3D11 backbuffer texture (or a supplied texture) and saves it to a PNG image file.
    /// </summary>
    /// <param name="filePath">Destination file path for the PNG image.</param>
    /// <param name="sourceTexture">Optional GPU texture to capture; when <c>null</c>, reads buffer 0 from <see cref="_swapChain"/>.</param>
    /// <returns><c>true</c> if the PNG was written successfully; <c>false</c> if resources or dimensions were invalid.</returns>
    public bool ExportBackBufferToPng(string filePath, ID3D11Texture2D? sourceTexture = null)
    {
        // Guard clause: cannot copy GPU textures without an active Direct3D device and immediate context.
        if (_device is null || _context is null)
            return false;

        // Track whether we fetched the swap-chain backbuffer ourselves so we know whether to Dispose it later.
        ID3D11Texture2D? tex = sourceTexture;
        bool ownTex = false;
        if (tex is null && _swapChain is not null)
        {
            tex = _swapChain.GetBuffer<ID3D11Texture2D>(0);
            ownTex = true;
        }
        // If no texture is available, abort export cleanly.
        if (tex is null)
            return false;

        try
        {
            // Inspect texture dimensions; skip export if width or height is zero.
            var desc = tex.Description;
            int width = (int)desc.Width;
            int height = (int)desc.Height;
            if (width <= 0 || height <= 0)
                return false;

            // GPU render targets cannot be read directly by the CPU, so create a CPU-readable "Staging" texture.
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

            // Copy pixels on the GPU from the render texture into the staging texture, then map it into CPU memory.
            using var staging = _device.CreateTexture2D(stagingDesc);
            _context.CopyResource(staging, tex);
            var mapped = _context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                // Allocate a tightly packed BGRA byte array (4 bytes per pixel).
                int stride = width * 4;
                byte[] pixels = new byte[stride * height];
                // Copy row by row because the GPU row pitch may include extra alignment padding bytes.
                for (int row = 0; row < height; row++)
                {
                    Marshal.Copy(mapped.DataPointer + row * (int)mapped.RowPitch, pixels, row * stride, stride);
                }

                // Wrap the raw BGRA pixel buffer in a WPF BitmapSource and encode it as a PNG.
                var bmp = BitmapSource.Create(
                    width, height, 96, 96,
                    System.Windows.Media.PixelFormats.Bgra32,
                    null, pixels, stride);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                // Ensure the parent directory exists before creating the output file.
                string? dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                using var fs = File.Create(filePath);
                encoder.Save(fs);
                return true;
            }
            finally
            {
                // Always unmap the staging texture so the GPU resource is released cleanly.
                _context.Unmap(staging, 0);
            }
        }
        finally
        {
            // Dispose the backbuffer COM wrapper only if this method acquired it.
            if (ownTex)
                tex.Dispose();
        }
    }

    /// <summary>
    /// Called by WPF when the control enters the visual tree; creates the native child <c>HWND</c>
    /// and notifies subclasses via <see cref="WindowReady"/>.
    /// Uses <c>override</c> to replace <see cref="HwndHost"/>'s abstract window creation hook.
    /// </summary>
    /// <param name="hwndParent">Handle of the parent WPF window that hosts this child window.</param>
    /// <returns>A <see cref="HandleRef"/> wrapping the newly created child <c>HWND</c>.</returns>
    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // Create the Win32 child window inside the WPF parent HWND.
        _hwndHost = CreateHostWindow(hwndParent.Handle);
        // Notify subclasses/listeners (`?.` invokes only if someone subscribed) that Direct3D can now be initialized.
        WindowReady?.Invoke();
        // Return the wrapped handle back to WPF's HwndHost infrastructure.
        return new HandleRef(this, _hwndHost);
    }

    /// <summary>
    /// Called by WPF when the hosted window is torn down; cleans up GPU resources, destroys the native <c>HWND</c>,
    /// and frees the <see cref="GCHandle"/> stored in <c>GWLP_USERDATA</c>.
    /// </summary>
    /// <param name="hwnd">Reference to the native window handle being destroyed.</param>
    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        // Retrieve the GCHandle pointer stored on the window so we can free it after destruction.
        nint instanceHandle = hwnd.Handle != nint.Zero
            ? GetWindowLongPtr(hwnd.Handle, GWLP_USERDATA)
            : nint.Zero;

        // Clear GWLP_USERDATA immediately so any late Win32 messages cannot dereference a dying host.
        if (hwnd.Handle != nint.Zero)
            SetWindowLongPtr(hwnd.Handle, GWLP_USERDATA, nint.Zero);

        try
        {
            // Allow subclasses to release Direct3D/Direct2D COM objects before the HWND disappears.
            Cleanup();
        }
        finally
        {
            try
            {
                // Destroy the native Win32 child window and report an OS error if it fails.
                if (hwnd.Handle != nint.Zero && !DestroyWindow(hwnd.Handle))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally
            {
                // Free the pinned/allocated GCHandle so the garbage collector can reclaim this C# object.
                if (instanceHandle != nint.Zero)
                {
                    var handle = GCHandle.FromIntPtr(instanceHandle);
                    if (handle.IsAllocated)
                        handle.Free();
                }
                // Reset handle and mouse-tracking state.
                _hwndHost = nint.Zero;
                _trackingMouseLeave = false;
            }
        }
    }

    /// <summary>
    /// Implements the standard .NET <see cref="IDisposable"/> pattern on top of <see cref="HwndHost"/>.
    /// </summary>
    /// <param name="disposing"><c>true</c> when called deterministically from <c>Dispose()</c>; <c>false</c> from a finalizer.</param>
    protected override void Dispose(bool disposing)
    {
        try
        {
            // Only touch managed/COM wrapper objects during deterministic disposal.
            if (disposing)
                Cleanup();
        }
        finally
        {
            // Let HwndHost finish its own teardown and suppress finalization if already disposed.
            base.Dispose(disposing);
            if (disposing)
                GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// Overridable (<c>virtual</c>) cleanup hook where derived chart hosts release their Direct3D/Direct2D resources.
    /// </summary>
    protected virtual void Cleanup()
    {
        ReleaseFrameLatencyWaitableObject();
    }

    #region Native Win32 Interop
    // P/Invoke ("Platform Invoke") declarations using [DllImport("user32.dll")] let C# call native Windows C functions directly.
    /// <summary>Stores a pointer-sized integer (such as our <see cref="GCHandle"/>) in the native window's extra metadata slot.</summary>
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint newLong);

    /// <summary>Reads a pointer-sized integer from the native window's metadata slot.</summary>
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    /// <summary>Destroys the specified native Win32 window and releases its OS handle.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint hWnd);

    /// <summary>Converts screen coordinates (used by WM_MOUSEWHEEL) into client-relative coordinates inside <paramref name="hWnd"/>.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ScreenToClient(nint hWnd, ref POINT point);

    /// <summary>Captures mouse input to <paramref name="hWnd"/> so drag gestures continue even if the cursor leaves the window.</summary>
    [DllImport("user32.dll")]
    private static extern nint SetCapture(nint hWnd);

    /// <summary>Releases mouse capture after a button-up event.</summary>
    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    /// <summary>Returns the handle of the window that currently holds mouse capture, if any.</summary>
    [DllImport("user32.dll")]
    private static extern nint GetCapture();

    /// <summary>Gives keyboard focus to <paramref name="hWnd"/> so it receives <c>WM_KEYDOWN</c> messages.</summary>
    [DllImport("user32.dll")]
    private static extern nint SetFocus(nint hWnd);

    /// <summary>Loads a built-in Windows system cursor handle by resource ID.</summary>
    [DllImport("user32.dll")]
    private static extern nint LoadCursor(nint hInstance, int lpCursorName);

    /// <summary>Changes the active mouse cursor shape.</summary>
    [DllImport("user32.dll")]
    private static extern nint SetCursor(nint hCursor);

    /// <summary>Queries whether a virtual key is currently pressed (high bit set when down).</summary>
    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    /// <summary>Registers the window to receive <c>WM_MOUSELEAVE</c> when the cursor exits its client area.</summary>
    [DllImport("user32.dll")]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    /// <summary>Retrieves the client area width and height of <paramref name="hWnd"/> in physical pixels.</summary>
    [DllImport("user32.dll")]
    protected static extern bool GetClientRect(nint hWnd, out RECT rect);

    /// <summary>Returns <c>true</c> if the window is currently minimized (iconic).</summary>
    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    /// <summary>Waits on a Win32 kernel handle (such as DXGI's frame-latency waitable object) up to <paramref name="dwMilliseconds"/>.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObjectEx(nint hHandle, uint dwMilliseconds, bool bAlertable);

    /// <summary>Closes an open Win32 kernel object handle so no handle leaks occur.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);

    /// <summary>Win32 2D integer point structure matching native <c>POINT</c> memory layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    /// <summary>Win32 integer rectangle structure matching native <c>RECT</c> memory layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    protected struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>Configuration structure passed to <see cref="TrackMouseEvent"/> to request mouse-leave notifications.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public nint hwndTrack;
        public uint dwHoverTime;
    }

    /// <summary>Win32 <c>WNDCLASSW</c> structure describing a window class registered via <see cref="RegisterClass"/>.</summary>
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

    /// <summary>Delegate signature matching a Win32 Window Procedure callback (<c>LRESULT CALLBACK WndProc(...)</c>).</summary>
    private new delegate nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam);

    /// <summary>Registers a custom Win32 window class with the operating system.</summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern short RegisterClass([In] ref WNDCLASS lpWndClass);

    /// <summary>Creates an instance of a registered Win32 window and returns its <c>HWND</c>.</summary>
    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern nint CreateWindowEx(
        int dwExStyle, string lpClassName, string lpWindowName,
        int dwStyle, int x, int y, int nWidth, int nHeight,
        nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    /// <summary>Calls the default Win32 window procedure for any messages our custom handler does not consume.</summary>
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nint wParam, nint lParam);

    /// <summary>Thin managed wrapper forwarding unhandled messages to <see cref="DefWindowProcW"/>.</summary>
    private static nint DefWindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
        => DefWindowProcW(hWnd, msg, wParam, lParam);

    /// <summary>Static delegate field pinning <see cref="CustomWndProc"/> so the garbage collector never relocates or frees it while Windows holds the function pointer.</summary>
    private static readonly WndProc s_WndProc = CustomWndProc;

    /// <summary>Checks whether a given Win32 virtual key is currently pressed (bit 15 = 0x8000 is set).</summary>
    private static bool IsKeyDown(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Looks up the managed <see cref="D3DHost"/> instance associated with a native <paramref name="hWnd"/>
    /// by reading the <see cref="GCHandle"/> stored in <c>GWLP_USERDATA</c>.
    /// </summary>
    /// <param name="hWnd">Native Win32 window handle.</param>
    /// <returns>The owning <see cref="D3DHost"/> instance, or <c>null</c> if cleared or invalid.</returns>
    private static D3DHost? GetHostInstance(nint hWnd)
    {
        // Read the raw pointer from the native window's user-data slot.
        nint userData = GetWindowLongPtr(hWnd, GWLP_USERDATA);
        if (userData == nint.Zero)
            return null;

        // Convert the pointer back into a managed GCHandle and safely cast its Target to D3DHost (`as` returns null on mismatch).
        var gcHandle = GCHandle.FromIntPtr(userData);
        return gcHandle.IsAllocated ? gcHandle.Target as D3DHost : null;
    }

    /// <summary>
    /// Central Win32 Window Procedure (<c>WndProc</c>) invoked by Windows whenever input, paint, or cursor messages arrive for our native child window.
    /// </summary>
    /// <param name="hWnd">Target native window handle.</param>
    /// <param name="msg">Win32 message ID (<c>WM_*</c>).</param>
    /// <param name="wParam">Message-specific word parameter (often key/button flags or wheel delta).</param>
    /// <param name="lParam">Message-specific long parameter (often packed X/Y coordinates).</param>
    /// <returns>Message result code, or the result of <see cref="DefWindowProc"/>.</returns>
    private static nint CustomWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_PAINT:
                // Windows asks the window to repaint: notify subscribers (`?.` guards against null host or no listeners).
                GetHostInstance(hWnd)?.PaintRequested?.Invoke();
                break;

            case WM_SETCURSOR:
            {
                // Low 16 bits of lParam hold the hit-test area; only override the cursor inside the client drawing area.
                if ((lParam.ToInt32() & 0xFFFF) == HTCLIENT)
                {
                    var host = GetHostInstance(hWnd);
                    if (host is not null)
                    {
                        SetCursor(LoadCursor(nint.Zero, MapCursorId(host._currentCursor)));
                        // Returning 1 (TRUE) tells Windows we handled the cursor change ourselves.
                        return (nint)1;
                    }
                }
                break;
            }

            case WM_MOUSEMOVE:
            {
                // Unpack signed 16-bit X (low word) and Y (high word) client coordinates from lParam.
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                var host = GetHostInstance(hWnd);
                if (host is not null)
                {
                    // Ask Windows to send WM_MOUSELEAVE once when the cursor leaves this HWND.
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
                    // Forward cursor position to the chart control.
                    host.MouseMove?.Invoke(x, y);
                }
                break;
            }

            case WM_MOUSELEAVE:
            {
                var host = GetHostInstance(hWnd);
                if (host is not null)
                {
                    // Reset tracking flag so the next WM_MOUSEMOVE re-arms TrackMouseEvent.
                    host._trackingMouseLeave = false;
                    host.MouseLeaveHost?.Invoke();
                }
                break;
            }

            case WM_LBUTTONDOWN:
            {
                // Claim keyboard focus and mouse capture so drags work smoothly even outside window bounds.
                SetFocus(hWnd);
                SetCapture(hWnd);
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                // Extract modifier key flags packed in the low 16 bits of wParam plus Alt via GetKeyState.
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
                // Unpack release position, fire event, and release mouse capture if this window holds it.
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseLeftButtonUpAt?.Invoke(x, y);
                if (GetCapture() == hWnd)
                    ReleaseCapture();
                break;
            }

            case WM_LBUTTONDBLCLK:
            {
                // Unpack double-click coordinates and notify listeners.
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseDoubleClickAt?.Invoke(x, y);
                break;
            }

            case WM_RBUTTONDOWN:
            {
                // Focus + capture for right-button drag/context gestures.
                SetFocus(hWnd);
                SetCapture(hWnd);
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseRightButtonDownAt?.Invoke(x, y);
                break;
            }

            case WM_RBUTTONUP:
            {
                // Notify right-button release and drop capture.
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseRightButtonUpAt?.Invoke(x, y);
                if (GetCapture() == hWnd)
                    ReleaseCapture();
                break;
            }

            case WM_MBUTTONDOWN:
            {
                // Focus + capture for middle-mouse panning.
                SetFocus(hWnd);
                SetCapture(hWnd);
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseMiddleButtonDownAt?.Invoke(x, y);
                break;
            }

            case WM_MBUTTONUP:
            {
                // Notify middle-button release and drop capture.
                int x = (short)(lParam.ToInt32() & 0xFFFF);
                int y = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseMiddleButtonUpAt?.Invoke(x, y);
                if (GetCapture() == hWnd)
                    ReleaseCapture();
                break;
            }

            case WM_XBUTTONDOWN:
            {
                // High 16 bits of wParam identify which X-button (X1 or X2) was pressed.
                int xButton = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
                GetHostInstance(hWnd)?.MouseXButtonDown?.Invoke(xButton);
                return (nint)1;
            }

            case WM_MOUSEWHEEL:
            {
                // High 16 bits of wParam carry signed wheel delta (usually multiples of +/-120); low 16 bits carry key flags.
                int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                int keyState = (int)(wParam.ToInt64() & 0xFFFF);
                bool ctrl = (keyState & MK_CONTROL) != 0;
                bool shift = (keyState & MK_SHIFT) != 0;
                // Unlike other mouse messages, WM_MOUSEWHEEL packs SCREEN coordinates in lParam, so convert them to client pixels.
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
                // Forward the virtual-key code and current Ctrl/Shift/Alt states to keyboard subscribers.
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
        // Pass unhandled messages (and fall-through cases) to Windows' default window procedure.
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>
    /// Dispatches the decoded mouse-wheel events to any attached listeners on the host instance.
    /// </summary>
    /// <param name="delta">Signed wheel rotation delta (typically multiples of +/-120).</param>
    /// <param name="x">Client-relative cursor X coordinate in pixels.</param>
    /// <param name="y">Client-relative cursor Y coordinate in pixels.</param>
    /// <param name="screenY">Original screen-space cursor Y coordinate in pixels.</param>
    /// <param name="converted"><c>true</c> if <see cref="ScreenToClient"/> succeeded; otherwise <c>false</c>.</param>
    /// <param name="ctrl"><c>true</c> if the Ctrl key was held during the scroll.</param>
    /// <param name="shift"><c>true</c> if the Shift key was held during the scroll.</param>
    private void OnHostMouseWheel(int delta, int x, int y, int screenY, bool converted, bool ctrl, bool shift)
    {
        // Always raise the legacy wheel event with raw screenY.
        MouseWheel?.Invoke(delta, screenY);
        // Only raise client-coordinate wheel events when ScreenToClient succeeded.
        if (converted)
        {
            MouseWheelAt?.Invoke(delta, x, y);
            MouseWheelWithModifiers?.Invoke(delta, x, y, ctrl, shift);
        }
    }

    /// <summary>
    /// Registers the Win32 window class (if needed) and creates the DPI-scaled native child window under <paramref name="parent"/>.
    /// </summary>
    /// <param name="parent">Parent WPF window <c>HWND</c>.</param>
    /// <returns>The newly created native child <c>HWND</c>.</returns>
    private nint CreateHostWindow(nint parent)
    {
        // Compute DPI scaling factors so the initial native pixel size matches physical display pixels (e.g., 1.5x at 150% DPI).
        double scaleX = 1, scaleY = 1;
        var src = PresentationSource.FromVisual(this);
        if (src is not null)
        {
            scaleX = src.CompositionTarget.TransformToDevice.M11;
            scaleY = src.CompositionTarget.TransformToDevice.M22;
        }
        int width = Math.Max(1, (int)Math.Round(ActualWidth * scaleX));
        int height = Math.Max(1, (int)Math.Round(ActualHeight * scaleY));

        // Thread-safe one-time registration of our custom Win32 window class.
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

        // Allocate a GCHandle referencing `this` so CustomWndProc can recover the C# D3DHost object from the HWND.
        var handle = GCHandle.Alloc(this);
        var hwnd = CreateWindowEx(
            0, HostWindowClass, string.Empty,
            WS_CHILD | WS_VISIBLE,
            0, 0, width, height,
            parent, nint.Zero, nint.Zero,
            (nint)handle);

        // If Win32 window creation failed, free the GCHandle immediately to prevent a memory leak and throw the OS error.
        if (hwnd == nint.Zero)
        {
            handle.Free();
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        // Attach the GCHandle pointer to the HWND's user-data slot for fast lookup in CustomWndProc.
        SetWindowLongPtr(hwnd, GWLP_USERDATA, (nint)handle);
        return hwnd;
    }
    #endregion
}
