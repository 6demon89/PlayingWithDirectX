// ============================================================================
// File: D3DPieChartHost.cs
// Purpose:
//   Implements `D3DPieChartHost`, a hardware-accelerated Pie and Donut chart
//   WPF control built on top of `D3DHost` using Direct2D vector geometry and
//   DirectWrite text rendering.
//
// Key Features Explained:
//   - Donut vs. Pie: Controlled by `InnerRadiusRatio` (0 = solid pie, >0 = donut).
//   - Polar Hit-Testing: Converts mouse (x, y) into distance & angle from center
//     to detect which slice is hovered or clicked.
//   - Smooth Explode Animation: Interpolates each slice outward on hover/selection.
//   - SwapChain & Device-Lost Recovery: Resizes backbuffers cleanly and recovers
//     automatically if Windows resets the GPU driver.
// ============================================================================

using DataGathering.Charts.Models;
using DataGathering.Charts.Themes;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using Rect = System.Windows.Rect;
using Size = Vortice.Mathematics.Size;
using ArcSegment = Vortice.Direct2D1.ArcSegment;
using SweepDirection = Vortice.Direct2D1.SweepDirection;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Hardware-accelerated Direct2D/D3D11 Pie &amp; Donut chart control with interactive hover explode,
/// slice click selection, live tooltips, percentage labels, and theme synchronization.
/// </summary>
/// <remarks>
/// C# syntax notes: <c>sealed</c> prevents other classes from inheriting from <see cref="D3DPieChartHost"/>,
/// which enables slight runtime optimizations and signals this is a finished leaf control.
/// It inherits Win32 window hosting and Direct3D/Direct2D setup from <see cref="D3DHost"/>.
/// </remarks>
public sealed class D3DPieChartHost : D3DHost
{
    /// <summary>
    /// Bitmap configuration used to wrap the DXGI swap-chain backbuffer as a Direct2D render target.
    /// <c>static readonly</c> means one shared immutable configuration exists for all instances of this class.
    /// </summary>
    private static readonly BitmapProperties1 TargetBitmapProperties = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
        dpiX: 96,
        dpiY: 96,
        BitmapOptions.Target | BitmapOptions.CannotDraw);

    /// <summary>Direct3D 11 texture representing buffer 0 of the DXGI swap chain.</summary>
    private ID3D11Texture2D? _backBufferTexture;
    /// <summary>Direct2D bitmap view of <see cref="_backBufferTexture"/> that <see cref="D3DHost._d2dContext"/> draws onto.</summary>
    private ID2D1Bitmap1? _d2dTargetBitmap;
    /// <summary>Currently subscribed slice collection so we can detach <c>CollectionChanged</c> when <see cref="Slices"/> changes.</summary>
    private ObservableCollection<PieSlice>? _subscribedSlices;
    /// <summary>Tracks whether <see cref="OnRenderTick"/> is hooked to WPF's per-frame <see cref="CompositionTarget.Rendering"/> event.</summary>
    private bool _renderLoopAttached;

    /// <summary>Index of the slice currently under the mouse cursor, or <c>-1</c> if none.</summary>
    private int _hoveredSliceIndex = -1;
    /// <summary>Index of the slice toggled as selected by clicking, or <c>-1</c> if none.</summary>
    private int _selectedSliceIndex = -1;
    /// <summary>Last recorded mouse position in client pixels, used for positioning the hover tooltip.</summary>
    private Point _lastMouse;
    /// <summary><c>true</c> while the mouse pointer is inside the native host window.</summary>
    private bool _mouseInside;
    /// <summary>Per-slice current outward explode offset in pixels (smoothly animated between 0 and 10).</summary>
    private float[] _explodeAmounts = Array.Empty<float>();
    /// <summary><c>true</c> after a GPU reset/device-lost error until Direct3D/Direct2D resources are recreated.</summary>
    private bool _deviceLost;
    /// <summary>High-resolution timestamp (<see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>) of the last recovery attempt, used to rate-limit retries.</summary>
    private long _lastRecoveryTicks;

    /// <summary>Raised when the user left-clicks a pie slice; passes the clicked <see cref="PieSlice"/>.</summary>
    public event EventHandler<PieSlice>? SliceClicked;
    /// <summary>Raised when the hovered slice changes; passes the hovered <see cref="PieSlice"/> or <c>null</c> when leaving slices.</summary>
    public event EventHandler<PieSlice?>? SliceHovered;

    /// <summary>
    /// Gets or sets the collection of <see cref="PieSlice"/> items rendered by the pie/donut chart.
    /// This CLR property wraps <see cref="SlicesProperty"/> so XAML data-binding and C# code both work seamlessly.
    /// </summary>
    public ObservableCollection<PieSlice>? Slices
    {
        get => (ObservableCollection<PieSlice>?)GetValue(SlicesProperty);
        set => SetValue(SlicesProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="Slices"/> WPF <see cref="DependencyProperty"/> (enables XAML binding, styling, and change callbacks).
    /// </summary>
    public static readonly DependencyProperty SlicesProperty =
        DependencyProperty.Register(
            nameof(Slices),
            typeof(ObservableCollection<PieSlice>),
            typeof(D3DPieChartHost),
            new PropertyMetadata(null, OnSlicesChanged));

    /// <summary>
    /// Gets or sets the inner cutout radius as a fraction of the outer radius (<c>0</c> = full pie, <c>0.45</c> = donut, clamped up to <c>0.85</c>).
    /// </summary>
    public float InnerRadiusRatio
    {
        get => (float)GetValue(InnerRadiusRatioProperty);
        set => SetValue(InnerRadiusRatioProperty, value);
    }

    /// <summary>Identifies the <see cref="InnerRadiusRatio"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty InnerRadiusRatioProperty =
        DependencyProperty.Register(
            nameof(InnerRadiusRatio),
            typeof(float),
            typeof(D3DPieChartHost),
            new PropertyMetadata(0.45f, OnVisualOptionChanged));

    /// <summary>
    /// Gets or sets whether a color-swatch legend with slice percentages is drawn on the right side of the chart.
    /// </summary>
    public bool ShowLegend
    {
        get => (bool)GetValue(ShowLegendProperty);
        set => SetValue(ShowLegendProperty, value);
    }

    /// <summary>Identifies the <see cref="ShowLegend"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty ShowLegendProperty =
        DependencyProperty.Register(
            nameof(ShowLegend),
            typeof(bool),
            typeof(D3DPieChartHost),
            new PropertyMetadata(true, OnVisualOptionChanged));

    /// <summary>
    /// Gets or sets whether percentage labels (e.g., <c>25.0%</c>) are drawn inside sufficiently wide slices.
    /// </summary>
    public bool ShowPercentageLabels
    {
        get => (bool)GetValue(ShowPercentageLabelsProperty);
        set => SetValue(ShowPercentageLabelsProperty, value);
    }

    /// <summary>Identifies the <see cref="ShowPercentageLabels"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty ShowPercentageLabelsProperty =
        DependencyProperty.Register(
            nameof(ShowPercentageLabels),
            typeof(bool),
            typeof(D3DPieChartHost),
            new PropertyMetadata(true, OnVisualOptionChanged));

    /// <summary>
    /// Gets or sets optional text displayed in the hollow center of a donut chart (when the inner radius is large enough).
    /// </summary>
    public string CenterTitle
    {
        get => (string)GetValue(CenterTitleProperty);
        set => SetValue(CenterTitleProperty, value);
    }

    /// <summary>Identifies the <see cref="CenterTitle"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty CenterTitleProperty =
        DependencyProperty.Register(
            nameof(CenterTitle),
            typeof(string),
            typeof(D3DPieChartHost),
            new PropertyMetadata(string.Empty, OnVisualOptionChanged));

    /// <summary>
    /// WPF property-changed callback invoked whenever <see cref="Slices"/> is assigned a new collection instance.
    /// </summary>
    private static void OnSlicesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Pattern-match `d` to D3DPieChartHost (`is`) and wire collection notifications to the new value.
        if (d is D3DPieChartHost host)
            host.AttachSlices(e.NewValue as ObservableCollection<PieSlice>);
    }

    /// <summary>
    /// Shared WPF property-changed callback for visual options that simply require redrawing the Direct2D surface.
    /// </summary>
    private static void OnVisualOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Mark the overlay dirty so the next render tick redraws with the updated property.
        if (d is D3DPieChartHost host)
            host._overlayDirty = true;
    }

    /// <summary>
    /// Initializes a new <see cref="D3DPieChartHost"/> and subscribes to resize, native mouse, paint, theme, and window-ready events.
    /// </summary>
    public D3DPieChartHost()
    {
        // Queue a swap-chain resize on the WPF UI Dispatcher whenever the control's layout size changes.
        // `(_, _) => ...` is a lambda expression using discards (`_`) for unused event parameters.
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
        // Wire native Win32 mouse movement and click events from D3DHost.
        MouseMove += HandleMouseMove;
        MouseLeaveHost += () =>
        {
            // Clear hover highlight and restore standard arrow cursor when the pointer exits.
            _mouseInside = false;
            SetHoveredSlice(-1);
            SetHostCursor(HostCursorKind.Arrow);
        };
        MouseLeftButtonDownAt += HandleLeftClick;
        // Request redraw on OS WM_PAINT and global theme changes.
        PaintRequested += () => _overlayDirty = true;
        RenderResource.Instance.ThemeChanged += OnThemeChanged;

        // Once BuildWindowCore creates `_hwndHost`, initialize Direct3D/Direct2D and start the WPF render loop.
        WindowReady += () =>
        {
            InitializeD3DCore(_hwndHost);
            CreateBackbufferResources();
            ResizeSwapChain();
            _overlayDirty = true;
            AttachRenderLoop();
        };
    }

    /// <summary>Subscribes <see cref="OnRenderTick"/> to WPF's vsync frame callback if not already attached.</summary>
    private void AttachRenderLoop()
    {
        if (_renderLoopAttached) return;
        _renderLoopAttached = true;
        CompositionTarget.Rendering += OnRenderTick;
    }

    /// <summary>Unsubscribes <see cref="OnRenderTick"/> from WPF's frame callback to stop rendering on teardown.</summary>
    private void DetachRenderLoop()
    {
        if (!_renderLoopAttached) return;
        _renderLoopAttached = false;
        CompositionTarget.Rendering -= OnRenderTick;
    }

    /// <summary>
    /// Detaches change notifications from any previous <see cref="ObservableCollection{T}"/> and attaches to <paramref name="slices"/>.
    /// </summary>
    private void AttachSlices(ObservableCollection<PieSlice>? slices)
    {
        // Always unsubscribe from the old collection first to prevent memory leaks.
        if (_subscribedSlices is not null)
            _subscribedSlices.CollectionChanged -= OnSlicesCollectionChanged;
        _subscribedSlices = slices;
        if (_subscribedSlices is not null)
            _subscribedSlices.CollectionChanged += OnSlicesCollectionChanged;

        // Reset interaction indices because slice indices may no longer match the new data.
        _hoveredSliceIndex = -1;
        _selectedSliceIndex = -1;
        _overlayDirty = true;
    }

    /// <summary>Marks the chart dirty whenever slices are added, removed, or replaced in the observable collection.</summary>
    private void OnSlicesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => _overlayDirty = true;

    /// <summary>Schedules a redraw on the UI thread when the application's light/dark theme changes.</summary>
    private void OnThemeChanged() => Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => _overlayDirty = true));

    /// <summary>
    /// Acquires buffer 0 from the DXGI swap chain, wraps it as a Direct2D target bitmap,
    /// and creates DPI-scaled DirectWrite text formats for slice and tooltip labels.
    /// </summary>
    private void CreateBackbufferResources()
    {
        // Release any existing Direct2D target bitmap and backbuffer texture before creating new ones.
        if (_d2dContext is not null) _d2dContext.Target = null;
        _d2dTargetBitmap?.Dispose(); _d2dTargetBitmap = null;
        _backBufferTexture?.Dispose(); _backBufferTexture = null;

        // Guard clause: all core Direct3D/Direct2D/DirectWrite factories must exist.
        if (_swapChain is null || _d2dContext is null || _d2dFactory is null || _dwriteFactory is null)
            return;

        // Fetch swap-chain backbuffer texture 0 and record its physical pixel dimensions.
        _backBufferTexture = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        var desc = _backBufferTexture.Description;
        _backbufferWidth = (int)desc.Width;
        _backbufferHeight = (int)desc.Height;

        // Query the DXGI surface interface and bind it as a Direct2D bitmap render target.
        using var surface = _backBufferTexture.QueryInterface<IDXGISurface>();
        _d2dTargetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(surface, TargetBitmapProperties);

        // Recreate DirectWrite text formats scaled to the current desktop DPI (96 DPI = 1.0x scale).
        _labelFormat?.Dispose();
        _tooltipLabelFormat?.Dispose();
        _d2dFactory.GetDesktopDpi(out float dpiX, out _);
        float scale = dpiX / 96f;

        // Centered SemiBold font for percentage labels inside slices and the donut center title.
        _labelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", Vortice.DirectWrite.FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStretch.Normal, 11.5f * scale);
        _labelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
        _labelFormat.ParagraphAlignment = ParagraphAlignment.Center;

        // Left-aligned SemiBold font for legend entries and hover tooltips.
        _tooltipLabelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", Vortice.DirectWrite.FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStretch.Normal, 12f * scale);
    }

    /// <summary>
    /// Called by WPF when the hosted Win32 child window moves or resizes; keeps the GPU swap chain matched to the window size.
    /// </summary>
    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        ResizeSwapChain();
        _overlayDirty = true;
    }

    /// <summary>
    /// Resizes the DXGI swap-chain buffers to match the native window's current physical pixel size,
    /// entering device-lost recovery if the GPU driver rejects the resize.
    /// </summary>
    private void ResizeSwapChain()
    {
        // Guard clause: skip resizing if D3D isn't ready or we are waiting for device-lost recovery.
        if (_swapChain is null || _hwndHost == nint.Zero || _context is null || _deviceLost)
            return;

        // Read the native client pixel rectangle; bail out if minimized or zero-sized.
        int w = 1, h = 1;
        if (GetClientRect(_hwndHost, out var rc))
        {
            if (rc.Right - rc.Left <= 0 || rc.Bottom - rc.Top <= 0)
                return;
            w = Math.Max(1, rc.Right - rc.Left);
            h = Math.Max(1, rc.Bottom - rc.Top);
        }
        // Skip redundant ResizeBuffers calls when dimensions already match.
        if (w == _backbufferWidth && h == _backbufferHeight)
            return;

        try
        {
            // DXGI requires all COM references to the old backbuffer to be released before calling ResizeBuffers.
            if (_d2dContext is not null) _d2dContext.Target = null;
            _d2dTargetBitmap?.Dispose(); _d2dTargetBitmap = null;
            _backBufferTexture?.Dispose(); _backBufferTexture = null;
            _context.ClearState();
            _context.Flush();

            // Resize the swap chain (preserving active latency flags) and re-acquire the new backbuffer bitmap.
            _swapChain.ResizeBuffers(0, (uint)w, (uint)h, Format.Unknown, _swapChainFlags);
            CreateBackbufferResources();
            _overlayDirty = true;
        }
        catch (Exception ex) when (IsDeviceLostException(ex))
        {
            // C# exception filter (`when`): only enter device-lost recovery for known DXGI/D2D reset errors.
            _deviceLost = true;
            _lastRecoveryTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            Cleanup();
            AttachRenderLoop();
        }
        catch { }
    }

    /// <summary>
    /// Computes the pie/donut center point, outer radius, and inner cutout radius based on the current backbuffer size and legend space.
    /// Uses <c>out</c> parameters to return three computed geometric values at once.
    /// </summary>
    private void GetPieGeometry(out Vector2 center, out float outerRadius, out float innerRadius)
    {
        // Reserve horizontal space on the right if the legend is enabled (up to 190 px or 34% of width).
        float legendReserve = ShowLegend ? Math.Min(190f, _backbufferWidth * 0.34f) : 0f;
        // Compute remaining available width and height with 24 px padding, clamped to at least 40 px.
        float availW = Math.Max(40f, _backbufferWidth - legendReserve - 24f);
        float availH = Math.Max(40f, _backbufferHeight - 24f);
        // Fit the circle inside the smaller dimension (44% of min width/height leaves margin for exploded slices).
        outerRadius = Math.Max(16f, Math.Min(availW, availH) * 0.44f);
        // Clamp inner ratio between 0 (full pie) and 0.85 (thin ring) to avoid an inverted/invisible donut.
        innerRadius = outerRadius * Math.Clamp(InnerRadiusRatio, 0f, 0.85f);
        // Center the pie horizontally inside the non-legend area and vertically in the backbuffer.
        center = new Vector2(12f + availW * 0.5f, _backbufferHeight * 0.5f);
    }

    /// <summary>
    /// Performs polar-coordinate hit-testing to find which pie slice contains pixel <c>(x, y)</c>.
    /// </summary>
    /// <param name="x">Mouse X coordinate in client pixels.</param>
    /// <param name="y">Mouse Y coordinate in client pixels.</param>
    /// <returns>Zero-based index of the hit slice, or <c>-1</c> if outside the pie/donut ring.</returns>
    private int HitTestSlice(int x, int y)
    {
        // Guard clause: no slices means nothing can be hit.
        var slices = Slices;
        if (slices is null || slices.Count == 0)
            return -1;

        // Sum all positive slice values to convert each slice into a fraction of 2*PI radians (360 degrees).
        double total = 0;
        for (int i = 0; i < slices.Count; i++)
            if (slices[i].Value > 0) total += slices[i].Value;
        if (total <= 0) return -1;

        // Convert Cartesian offset (dx, dy) from pie center into radial distance `dist` using Pythagoras.
        GetPieGeometry(out var center, out float outerR, out float innerR);
        float dx = x - center.X;
        float dy = y - center.Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        // Reject points inside the donut hole or beyond the outer edge (+12 px tolerance for exploded slices).
        if (dist < innerR || dist > outerR + 12f)
            return -1;

        // Atan2 returns angle in [-PI, +PI] where 0 is 3 o'clock; add PI/2 so 0 starts at 12 o'clock (top), then wrap negatives to [0, 2*PI).
        double angle = Math.Atan2(dy, dx) + Math.PI * 0.5;
        if (angle < 0) angle += Math.PI * 2.0;

        // Walk slices in clockwise order, accumulating sweep angles until `angle` falls inside a slice's angular range.
        double accum = 0;
        for (int i = 0; i < slices.Count; i++)
        {
            double val = Math.Max(0, slices[i].Value);
            double sweep = (val / total) * Math.PI * 2.0;
            if (angle >= accum && angle < accum + sweep)
                return i;
            accum += sweep;
        }
        return -1;
    }

    /// <summary>
    /// Updates the currently hovered slice index and fires <see cref="SliceHovered"/> if it changed.
    /// </summary>
    private void SetHoveredSlice(int index)
    {
        // Skip work if hover state didn't change.
        if (_hoveredSliceIndex == index)
            return;
        _hoveredSliceIndex = index;
        var slices = Slices;
        // Pass the hovered PieSlice (or null if index is -1 / out of range) to subscribers.
        SliceHovered?.Invoke(this, (slices is not null && index >= 0 && index < slices.Count) ? slices[index] : null);
        _overlayDirty = true;
    }

    /// <summary>Handles native mouse-move coordinates to update tooltip position, slice hover highlight, and hand cursor.</summary>
    private void HandleMouseMove(int x, int y)
    {
        _lastMouse = new Point(x, y);
        _mouseInside = true;
        int hit = HitTestSlice(x, y);
        SetHoveredSlice(hit);
        // Show a pointing hand cursor over slices and the default arrow cursor over empty background.
        SetHostCursor(hit >= 0 ? HostCursorKind.Hand : HostCursorKind.Arrow);
        // Always mark overlay dirty while hovering a slice so the tooltip follows the cursor smoothly.
        if (hit >= 0) _overlayDirty = true;
    }

    /// <summary>Handles left mouse clicks by toggling slice selection and raising <see cref="SliceClicked"/>.</summary>
    private void HandleLeftClick(int x, int y)
    {
        int hit = HitTestSlice(x, y);
        // Clicking the already-selected slice deselects it (-1); clicking another selects it.
        _selectedSliceIndex = (_selectedSliceIndex == hit) ? -1 : hit;
        if (Slices is not null && hit >= 0 && hit < Slices.Count)
            SliceClicked?.Invoke(this, Slices[hit]);
        _overlayDirty = true;
    }

    /// <summary>
    /// Per-frame WPF <see cref="CompositionTarget.Rendering"/> callback that handles GPU device-lost recovery,
    /// animates slice explode offsets, and draws the entire pie/donut chart with Direct2D.
    /// </summary>
    private void OnRenderTick(object? sender, EventArgs e)
    {
        // Guard clause: skip rendering while the control is hidden, collapsed, or minimized.
        if (IsHostMinimizedOrHidden())
            return;

        // If the GPU device was lost earlier, throttle recovery attempts to once every 250 ms.
        if (_deviceLost)
        {
            double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - _lastRecoveryTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (elapsedMs < 250.0 || _hwndHost == nint.Zero)
                return;
            _lastRecoveryTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                // Recreate D3D11/D2D1 resources and backbuffer bitmap from scratch.
                InitializeD3DCore(_hwndHost);
                CreateBackbufferResources();
                ResizeSwapChain();
                _deviceLost = false;
                _overlayDirty = true;
            }
            catch
            {
                // Recovery failed (driver may still be resetting); clean up and retry on a later tick.
                Cleanup();
                AttachRenderLoop();
                return;
            }
        }

        // Guard clause: ensure swap chain and Direct2D objects are ready before drawing.
        if (_swapChain is null || _d2dContext is null || _d2dTargetBitmap is null || _d2dFactory is null)
            return;

        // Resize the per-slice explode offset array if the slice count changed.
        var slices = Slices;
        int count = slices?.Count ?? 0;
        if (_explodeAmounts.Length != count)
            _explodeAmounts = new float[count];

        // Smoothly ease each slice's outward explode distance toward 10 px (hovered/selected) or 0 px (resting).
        bool animating = false;
        for (int i = 0; i < count; i++)
        {
            float target = (i == _hoveredSliceIndex || i == _selectedSliceIndex) ? 10f : 0f;
            float diff = target - _explodeAmounts[i];
            if (MathF.Abs(diff) > 0.15f)
            {
                // Move 25% of the remaining distance each frame for an exponential ease-out effect.
                _explodeAmounts[i] += diff * 0.25f;
                animating = true;
            }
            else
            {
                _explodeAmounts[i] = target;
            }
        }

        // Skip GPU drawing if nothing changed and no explode animation is still moving.
        if (!_overlayDirty && !animating)
            return;

        // Wait briefly on DXGI's waitable object to cap queued frames at 1 for low input latency.
        WaitForNextFrameSlot(16);

        // Bind the swap-chain bitmap as Direct2D's active target and start a 2D drawing batch.
        _d2dContext.Target = _d2dTargetBitmap;
        _d2dContext.BeginDraw();

        // Clear the entire canvas with the current theme's background color.
        Vector4 clear = RenderResource.Instance.ClearColor;
        _d2dContext.Clear(new Color4(clear.X, clear.Y, clear.Z, clear.W));

        // Compute sum of all positive slice values for percentage and sweep-angle math.
        double total = 0;
        if (slices is not null)
        {
            for (int i = 0; i < slices.Count; i++)
                if (slices[i].Value > 0) total += slices[i].Value;
        }

        // Calculate pie geometry and create reusable Direct2D brushes for text and slice borders.
        GetPieGeometry(out var center, out float outerR, out float innerR);
        Vector4 textCol = RenderResource.Instance.AxisTextColor;
        using var textBrush = _d2dContext.CreateSolidColorBrush(new Color4(textCol.X, textCol.Y, textCol.Z, textCol.W));
        Vector4 bgCol = RenderResource.Instance.ClearColor;
        using var separatorBrush = _d2dContext.CreateSolidColorBrush(new Color4(bgCol.X, bgCol.Y, bgCol.Z, 1f));

        if (slices is not null && total > 0)
        {
            // Start drawing at -PI/2 radians (12 o'clock / straight up).
            double startAngle = -Math.PI * 0.5;
            for (int i = 0; i < slices.Count; i++)
            {
                PieSlice slice = slices[i];
                double val = Math.Max(0, slice.Value);
                // Skip zero or negative slices so they don't occupy visual space.
                if (val <= 0) continue;

                // Slice angular width in radians and its midpoint angle for exploding/labeling.
                double sweep = (val / total) * Math.PI * 2.0;
                double midAngle = startAngle + sweep * 0.5;
                float explode = _explodeAmounts[i];
                // Offset this slice's center along its bisector direction by `_explodeAmounts[i]` pixels.
                Vector2 sliceCenter = center + new Vector2((float)Math.Cos(midAngle) * explode, (float)Math.Sin(midAngle) * explode);

                // Pick custom slice color or fallback palette color (`??` returns right side when left is null); dim non-hovered slices when hovering.
                Vector4 col = slice.Color ?? RenderResource.Instance.GetSeriesVectorColor(i);
                if (_hoveredSliceIndex >= 0 && _hoveredSliceIndex != i)
                    col.W *= 0.72f;

                // Build the slice wedge/ring geometry and draw both its fill and a crisp background-colored separator outline.
                using var fillBrush = _d2dContext.CreateSolidColorBrush(new Color4(col.X, col.Y, col.Z, col.W));
                using var path = BuildSliceGeometry(_d2dFactory, sliceCenter, outerR, innerR, startAngle, sweep);
                _d2dContext.FillGeometry(path, fillBrush);
                _d2dContext.DrawGeometry(path, separatorBrush, 1.5f);

                // Draw percentage text centered inside the slice only if the arc is wide enough (> ~13.7 degrees) to avoid crowding.
                if (ShowPercentageLabels && sweep > 0.24 && _labelFormat is not null)
                {
                    float labelR = innerR > 1f ? (innerR + outerR) * 0.5f : outerR * 0.65f;
                    Vector2 lp = sliceCenter + new Vector2((float)Math.Cos(midAngle) * labelR, (float)Math.Sin(midAngle) * labelR);
                    using var whiteBrush = _d2dContext.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.96f));
                    _d2dContext.DrawText($"{val / total * 100.0:0.0}%", _labelFormat, new RawRectF(lp.X - 30f, lp.Y - 12f, lp.X + 30f, lp.Y + 12f), whiteBrush);
                }

                // Advance starting angle for the next slice.
                startAngle += sweep;
            }

            // If this is a donut chart with a large enough hole (> 24 px radius), draw CenterTitle in the middle.
            if (innerR > 24f && !string.IsNullOrWhiteSpace(CenterTitle) && _labelFormat is not null)
            {
                _d2dContext.DrawText(CenterTitle, _labelFormat, new RawRectF(center.X - innerR, center.Y - 22f, center.X + innerR, center.Y + 22f), textBrush);
            }

            // Draw up to 14 legend rows on the right edge showing color swatch, label, and percentage.
            if (ShowLegend && _tooltipLabelFormat is not null)
            {
                float lx = _backbufferWidth - Math.Min(185f, _backbufferWidth * 0.32f);
                float ly = 18f;
                for (int i = 0; i < Math.Min(14, slices.Count); i++)
                {
                    Vector4 col = slices[i].Color ?? RenderResource.Instance.GetSeriesVectorColor(i);
                    using var sw = _d2dContext.CreateSolidColorBrush(new Color4(col.X, col.Y, col.Z, 1f));
                    _d2dContext.FillRectangle(new RawRectF(lx, ly + 4f, lx + 12f, ly + 16f), sw);
                    double pct = total > 0 ? Math.Max(0, slices[i].Value) / total * 100.0 : 0;
                    _d2dContext.DrawText($"{slices[i].Label} ({pct:0.0}%)", _tooltipLabelFormat, new RawRectF(lx + 18f, ly, _backbufferWidth - 6f, ly + 22f), textBrush);
                    ly += 24f;
                }
            }

            // Draw a floating tooltip box near the mouse cursor when hovering over a valid slice.
            if (_mouseInside && _hoveredSliceIndex >= 0 && _hoveredSliceIndex < slices.Count && _tooltipLabelFormat is not null)
            {
                PieSlice hs = slices[_hoveredSliceIndex];
                double pct = Math.Max(0, hs.Value) / total * 100.0;
                string tip = $"{hs.Label}\n{hs.Value:N2} ({pct:0.1}%)";
                Vector4 tipBgC = RenderResource.Instance.TooltipFillColor;
                Vector4 tipTxtC = RenderResource.Instance.TooltipTextColor;
                Vector4 tipBrdC = RenderResource.Instance.PlotBorderColor;
                using var tipBg = _d2dContext.CreateSolidColorBrush(new Color4(tipBgC.X, tipBgC.Y, tipBgC.Z, tipBgC.W));
                using var tipTxt = _d2dContext.CreateSolidColorBrush(new Color4(tipTxtC.X, tipTxtC.Y, tipTxtC.Z, tipTxtC.W));
                using var tipBrd = _d2dContext.CreateSolidColorBrush(new Color4(tipBrdC.X, tipBrdC.Y, tipBrdC.Z, tipBrdC.W));

                // Clamp tooltip coordinates so the box stays inside the visible backbuffer edges.
                float tx = Math.Clamp((float)_lastMouse.X + 14f, 6f, Math.Max(6f, _backbufferWidth - 170f));
                float ty = Math.Clamp((float)_lastMouse.Y - 24f, 6f, Math.Max(6f, _backbufferHeight - 54f));
                var r = new RawRectF(tx, ty, tx + 164f, ty + 46f);
                _d2dContext.FillRectangle(r, tipBg);
                _d2dContext.DrawRectangle(r, tipBrd, 1f);
                _d2dContext.DrawText(tip, _tooltipLabelFormat, new RawRectF(r.Left + 8f, r.Top + 5f, r.Right - 6f, r.Bottom - 4f), tipTxt);
            }
        }

        // Flush Direct2D commands, detach target bitmap, and present the finished frame to the swap chain.
        var endRes = _d2dContext.EndDraw();
        _d2dContext.Target = null;
        var presRes = _swapChain.Present(0, PresentFlags.None);
        // If either EndDraw or Present indicates a GPU device loss/reset, tear down and trigger recovery on the next ticks.
        if (endRes.Failure || presRes.Failure)
        {
            _deviceLost = true;
            _lastRecoveryTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            Cleanup();
            AttachRenderLoop();
            return;
        }
        // Clear dirty flag so static frames don't re-render unnecessarily.
        _overlayDirty = false;
    }

    /// <summary>
    /// Constructs a Direct2D <see cref="ID2D1PathGeometry"/> representing either a pie wedge (<paramref name="innerR"/> &lt;= 1)
    /// or a donut arc segment (<paramref name="innerR"/> &gt; 1).
    /// </summary>
    private static ID2D1PathGeometry BuildSliceGeometry(
        ID2D1Factory1 factory,
        Vector2 center,
        float outerR,
        float innerR,
        double startAngle,
        double sweep)
    {
        var path = factory.CreatePathGeometry();
        using var sink = path.Open();

        // Clamp full circle slightly below 2*PI so Direct2D arc start/end do not coincide
        double clampedSweep = Math.Min(sweep, Math.PI * 1.9999);
        double endAngle = startAngle + clampedSweep;
        // Direct2D needs ArcSize.Large when the arc spans more than 180 degrees (PI radians).
        ArcSize arcSize = clampedSweep > Math.PI ? ArcSize.Large : ArcSize.Small;

        // Compute the outer arc endpoints using polar-to-Cartesian conversion: (cos(a)*R, sin(a)*R).
        Vector2 outerStart = center + new Vector2((float)Math.Cos(startAngle) * outerR, (float)Math.Sin(startAngle) * outerR);
        Vector2 outerEnd = center + new Vector2((float)Math.Cos(endAngle) * outerR, (float)Math.Sin(endAngle) * outerR);

        // Start a filled figure at outerStart and trace the outer circular arc clockwise to outerEnd.
        sink.BeginFigure(outerStart, FigureBegin.Filled);
        sink.AddArc(new ArcSegment(outerEnd, new Size(outerR, outerR), 0f, SweepDirection.Clockwise, arcSize));

        if (innerR > 1f)
        {
            // Donut slice: connect down to innerEnd, then trace the inner arc counter-clockwise back to innerStart.
            Vector2 innerEnd = center + new Vector2((float)Math.Cos(endAngle) * innerR, (float)Math.Sin(endAngle) * innerR);
            Vector2 innerStart = center + new Vector2((float)Math.Cos(startAngle) * innerR, (float)Math.Sin(startAngle) * innerR);
            sink.AddLine(innerEnd);
            sink.AddArc(new ArcSegment(innerStart, new Size(innerR, innerR), 0f, SweepDirection.CounterClockwise, arcSize));
        }
        else
        {
            // Solid pie slice: connect straight back to the circle center.
            sink.AddLine(center);
        }

        // Close the path figure (connects back to outerStart) and finalize the geometry sink.
        sink.EndFigure(FigureEnd.Closed);
        sink.Close();
        return path;
    }

    /// <summary>Detaches the per-frame render loop before the native <c>HWND</c> is destroyed.</summary>
    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DetachRenderLoop();
        base.DestroyWindowCore(hwnd);
    }

    /// <summary>Unsubscribes from WPF render loop, theme notifications, and slice collection events when disposed.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DetachRenderLoop();
            RenderResource.Instance.ThemeChanged -= OnThemeChanged;
            AttachSlices(null);
        }
        base.Dispose(disposing);
    }

    /// <summary>Releases all Direct2D, DirectWrite, DXGI, and Direct3D 11 COM resources owned by this pie chart host.</summary>
    protected override void Cleanup()
    {
        DetachRenderLoop();
        // Detach Direct2D's target before disposing bitmaps/textures, then dispose in reverse dependency order.
        if (_d2dContext is not null) _d2dContext.Target = null;
        _d2dTargetBitmap?.Dispose(); _d2dTargetBitmap = null;
        _backBufferTexture?.Dispose(); _backBufferTexture = null;
        _labelFormat?.Dispose(); _labelFormat = null;
        _tooltipLabelFormat?.Dispose(); _tooltipLabelFormat = null;
        _d2dContext?.Dispose(); _d2dContext = null;
        _d2dFactory?.Dispose(); _d2dFactory = null;
        _dwriteFactory?.Dispose(); _dwriteFactory = null;
        ReleaseFrameLatencyWaitableObject();
        _swapChain?.Dispose(); _swapChain = null;
        _context?.Dispose(); _context = null;
        _device?.Dispose(); _device = null;
    }
}
