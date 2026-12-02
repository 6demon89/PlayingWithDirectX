// ============================================================================
// File: D3DRadarChartHost.cs
// Purpose:
//   Implements `D3DRadarChartHost`, a hardware-accelerated Polar / Radar
//   (spider-web) multi-axis chart control for WPF built on `D3DHost` and Direct2D.
//
// Key Features Explained:
//   - Polar Axes & Concentric Rings: Arranges N axes evenly around 360 degrees
//     starting at 12 o'clock (-PI/2) and draws nested polygon rings (`RingCount`).
//   - Translucent Series Polygons: Plots each `RadarSeries` as a filled polygon
//     with crisp outlines and circular vertex dots.
//   - Nearest-Vertex Hit-Testing: Finds the closest plotted vertex within a 16 px
//     radius (`bestD2 = 16*16`) to highlight it and show a Direct2D tooltip.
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

namespace DataGathering.Charts.Controls;

/// <summary>
/// Hardware-accelerated Direct2D/D3D11 Polar / Radar multi-axis chart control
/// with concentric web rings, translucent series polygons, interactive vertex tooltips, and theme sync.
/// </summary>
/// <remarks>
/// C# syntax notes: <c>sealed</c> marks this class as non-inheritable, and it builds upon <see cref="D3DHost"/>
/// for Win32 <c>HWND</c> hosting, mouse events, and Direct3D/Direct2D initialization.
/// </remarks>
public sealed class D3DRadarChartHost : D3DHost
{
    /// <summary>
    /// Direct2D bitmap settings for wrapping the DXGI swap-chain backbuffer as a writable 2D render target.
    /// </summary>
    private static readonly BitmapProperties1 TargetBitmapProperties = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
        dpiX: 96,
        dpiY: 96,
        BitmapOptions.Target | BitmapOptions.CannotDraw);

    /// <summary>Direct3D 11 texture for swap-chain backbuffer 0.</summary>
    private ID3D11Texture2D? _backBufferTexture;
    /// <summary>Direct2D bitmap wrapper pointing at <see cref="_backBufferTexture"/>.</summary>
    private ID2D1Bitmap1? _d2dTargetBitmap;
    /// <summary>Currently subscribed <see cref="RadarSeries"/> collection so we can detach <c>CollectionChanged</c> cleanly.</summary>
    private ObservableCollection<RadarSeries>? _subscribedSeries;
    /// <summary>Tracks whether <see cref="OnRenderTick"/> is subscribed to <see cref="CompositionTarget.Rendering"/>.</summary>
    private bool _renderLoopAttached;

    /// <summary>Last known mouse cursor position in client pixels, used to anchor the vertex tooltip.</summary>
    private Point _lastMouse;
    /// <summary><c>true</c> while the mouse cursor is inside the host window.</summary>
    private bool _mouseInside;
    /// <summary>
    /// Nullable tuple <c>(SeriesIdx, AxisIdx)?</c> identifying the hovered data vertex, or <c>null</c> if none is within range.
    /// A C# value tuple groups two integers together without declaring a separate class.
    /// </summary>
    private (int SeriesIdx, int AxisIdx)? _hoveredVertex;
    /// <summary><c>true</c> when the GPU device was lost/reset and needs recreation.</summary>
    private bool _deviceLost;
    /// <summary>High-resolution Stopwatch timestamp of the last device-lost recovery attempt.</summary>
    private long _lastRecoveryTicks;

    /// <summary>
    /// Gets or sets the text labels drawn around the outer perimeter for each radar spoke/axis.
    /// <see cref="IReadOnlyList{T}"/> lets callers pass arrays, <c>List&lt;string&gt;</c>, or read-only collections.
    /// </summary>
    public IReadOnlyList<string>? AxisLabels
    {
        get => (IReadOnlyList<string>?)GetValue(AxisLabelsProperty);
        set => SetValue(AxisLabelsProperty, value);
    }

    /// <summary>Identifies the <see cref="AxisLabels"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty AxisLabelsProperty =
        DependencyProperty.Register(
            nameof(AxisLabels),
            typeof(IReadOnlyList<string>),
            typeof(D3DRadarChartHost),
            new PropertyMetadata(null, OnVisualOptionChanged));

    /// <summary>Gets or sets the collection of <see cref="RadarSeries"/> polygons plotted on the radar web.</summary>
    public ObservableCollection<RadarSeries>? Series
    {
        get => (ObservableCollection<RadarSeries>?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    /// <summary>Identifies the <see cref="Series"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty SeriesProperty =
        DependencyProperty.Register(
            nameof(Series),
            typeof(ObservableCollection<RadarSeries>),
            typeof(D3DRadarChartHost),
            new PropertyMetadata(null, OnSeriesChanged));

    /// <summary>
    /// Gets or sets an optional fixed maximum axis value (<c>double?</c>); when <c>null</c>, the chart auto-scales to the largest value across all series.
    /// </summary>
    public double? MaxValue
    {
        get => (double?)GetValue(MaxValueProperty);
        set => SetValue(MaxValueProperty, value);
    }

    /// <summary>Identifies the <see cref="MaxValue"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty MaxValueProperty =
        DependencyProperty.Register(
            nameof(MaxValue),
            typeof(double?),
            typeof(D3DRadarChartHost),
            new PropertyMetadata(null, OnVisualOptionChanged));

    /// <summary>Gets or sets the number of concentric spider-web rings (clamped between 2 and 10 when drawing).</summary>
    public int RingCount
    {
        get => (int)GetValue(RingCountProperty);
        set => SetValue(RingCountProperty, value);
    }

    /// <summary>Identifies the <see cref="RingCount"/> WPF <see cref="DependencyProperty"/>.</summary>
    public static readonly DependencyProperty RingCountProperty =
        DependencyProperty.Register(
            nameof(RingCount),
            typeof(int),
            typeof(D3DRadarChartHost),
            new PropertyMetadata(5, OnVisualOptionChanged));

    /// <summary>WPF property-changed callback invoked when <see cref="Series"/> is replaced with a new collection.</summary>
    private static void OnSeriesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DRadarChartHost host)
            host.AttachSeries(e.NewValue as ObservableCollection<RadarSeries>);
    }

    /// <summary>WPF property-changed callback shared by visual properties to trigger a redraw on the next frame.</summary>
    private static void OnVisualOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DRadarChartHost host)
            host._overlayDirty = true;
    }

    /// <summary>
    /// Initializes a new <see cref="D3DRadarChartHost"/> and hooks up resize, mouse hover, paint, theme, and window-ready handlers.
    /// </summary>
    public D3DRadarChartHost()
    {
        // Resize the swap chain asynchronously on the UI thread when WPF layout size changes.
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
        // Track cursor position to highlight the nearest radar vertex and show its tooltip.
        MouseMove += HandleMouseMove;
        MouseLeaveHost += () =>
        {
            // Hide tooltip and clear vertex highlight when the cursor exits the control.
            _mouseInside = false;
            _hoveredVertex = null;
            _overlayDirty = true;
        };
        PaintRequested += () => _overlayDirty = true;
        RenderResource.Instance.ThemeChanged += OnThemeChanged;

        // Initialize D3D11/D2D1 once the native Win32 child window has been created.
        WindowReady += () =>
        {
            InitializeD3DCore(_hwndHost);
            CreateBackbufferResources();
            ResizeSwapChain();
            _overlayDirty = true;
            AttachRenderLoop();
        };
    }

    /// <summary>Attaches <see cref="OnRenderTick"/> to WPF's per-frame rendering loop if not already attached.</summary>
    private void AttachRenderLoop()
    {
        if (_renderLoopAttached) return;
        _renderLoopAttached = true;
        CompositionTarget.Rendering += OnRenderTick;
    }

    /// <summary>Detaches <see cref="OnRenderTick"/> from WPF's rendering loop.</summary>
    private void DetachRenderLoop()
    {
        if (!_renderLoopAttached) return;
        _renderLoopAttached = false;
        CompositionTarget.Rendering -= OnRenderTick;
    }

    /// <summary>Unsubscribes from any previous series collection and subscribes to <paramref name="series"/>.</summary>
    private void AttachSeries(ObservableCollection<RadarSeries>? series)
    {
        if (_subscribedSeries is not null)
            _subscribedSeries.CollectionChanged -= OnSeriesCollectionChanged;
        _subscribedSeries = series;
        if (_subscribedSeries is not null)
            _subscribedSeries.CollectionChanged += OnSeriesCollectionChanged;
        _overlayDirty = true;
    }

    /// <summary>Marks the chart dirty whenever items are added, removed, or reset in <see cref="Series"/>.</summary>
    private void OnSeriesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => _overlayDirty = true;

    /// <summary>Requests a redraw on the UI thread when the global color theme changes.</summary>
    private void OnThemeChanged() => Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => _overlayDirty = true));

    /// <summary>
    /// Binds swap-chain backbuffer 0 as a Direct2D target bitmap and creates DPI-scaled DirectWrite text formats.
    /// </summary>
    private void CreateBackbufferResources()
    {
        // Clear previous render target references before re-creating GPU views.
        if (_d2dContext is not null) _d2dContext.Target = null;
        _d2dTargetBitmap?.Dispose(); _d2dTargetBitmap = null;
        _backBufferTexture?.Dispose(); _backBufferTexture = null;

        if (_swapChain is null || _d2dContext is null || _d2dFactory is null || _dwriteFactory is null)
            return;

        // Grab backbuffer 0 and store its pixel dimensions.
        _backBufferTexture = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        var desc = _backBufferTexture.Description;
        _backbufferWidth = (int)desc.Width;
        _backbufferHeight = (int)desc.Height;

        // Wrap the DXGI surface as a Direct2D bitmap target.
        using var surface = _backBufferTexture.QueryInterface<IDXGISurface>();
        _d2dTargetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(surface, TargetBitmapProperties);

        // Recreate DirectWrite fonts scaled by desktop DPI (96 DPI = 100%).
        _labelFormat?.Dispose();
        _tooltipLabelFormat?.Dispose();
        _d2dFactory.GetDesktopDpi(out float dpiX, out _);
        float scale = dpiX / 96f;

        // Centered font for spoke axis labels around the radar perimeter.
        _labelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", 11.5f * scale);
        _labelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
        _labelFormat.ParagraphAlignment = ParagraphAlignment.Center;

        // SemiBold font for floating vertex tooltips.
        _tooltipLabelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", Vortice.DirectWrite.FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStretch.Normal, 11.5f * scale);
    }

    /// <summary>Called by WPF when the host window position or bounds change; resizes the swap chain accordingly.</summary>
    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        ResizeSwapChain();
        _overlayDirty = true;
    }

    /// <summary>
    /// Resizes the DXGI swap-chain buffers to match the native client area and triggers device-lost recovery if needed.
    /// </summary>
    private void ResizeSwapChain()
    {
        if (_swapChain is null || _hwndHost == nint.Zero || _context is null || _deviceLost)
            return;

        // Query physical client dimensions; skip if minimized/zero-sized or unchanged.
        int w = 1, h = 1;
        if (GetClientRect(_hwndHost, out var rc))
        {
            if (rc.Right - rc.Left <= 0 || rc.Bottom - rc.Top <= 0)
                return;
            w = Math.Max(1, rc.Right - rc.Left);
            h = Math.Max(1, rc.Bottom - rc.Top);
        }
        if (w == _backbufferWidth && h == _backbufferHeight)
            return;

        try
        {
            // Release all views referencing the backbuffer before ResizeBuffers.
            if (_d2dContext is not null) _d2dContext.Target = null;
            _d2dTargetBitmap?.Dispose(); _d2dTargetBitmap = null;
            _backBufferTexture?.Dispose(); _backBufferTexture = null;
            _context.ClearState();
            _context.Flush();

            _swapChain.ResizeBuffers(0, (uint)w, (uint)h, Format.Unknown, _swapChainFlags);
            CreateBackbufferResources();
            _overlayDirty = true;
        }
        catch (Exception ex) when (IsDeviceLostException(ex))
        {
            // GPU was removed/reset: mark device lost and let OnRenderTick recover after cooldown.
            _deviceLost = true;
            _lastRecoveryTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            Cleanup();
            AttachRenderLoop();
        }
        catch { }
    }

    /// <summary>
    /// Computes the radar chart's center point, outer radius, total spoke count, and maximum scaling value.
    /// </summary>
    private void ComputeScaleAndGeometry(out Vector2 center, out float radius, out int axisCount, out double maxVal)
    {
        // Place center in the middle of the backbuffer; use 38% of the shorter side as radius to leave room for outer labels.
        center = new Vector2(_backbufferWidth * 0.5f, _backbufferHeight * 0.5f);
        radius = Math.Max(20f, Math.Min(_backbufferWidth, _backbufferHeight) * 0.38f);

        // Start axisCount from AxisLabels and MaxValue from the DependencyProperty (0 if null).
        axisCount = AxisLabels?.Count ?? 0;
        maxVal = MaxValue ?? 0d;

        var series = Series;
        if (series is not null)
        {
            // Expand axisCount to match the longest series and auto-detect maxVal if MaxValue wasn't explicitly set.
            for (int s = 0; s < series.Count; s++)
            {
                if (series[s].Values.Length > axisCount)
                    axisCount = series[s].Values.Length;
                if (!MaxValue.HasValue)
                {
                    foreach (double v in series[s].Values)
                        if (v > maxVal) maxVal = v;
                }
            }
        }
        // Prevent division by zero when all values are 0 or empty.
        if (maxVal <= 0d) maxVal = 1d;
    }

    /// <summary>
    /// Hit-tests all visible series vertices against the mouse position <c>(x, y)</c> using squared Euclidean distance.
    /// </summary>
    private void HandleMouseMove(int x, int y)
    {
        _lastMouse = new Point(x, y);
        _mouseInside = true;

        var series = Series;
        ComputeScaleAndGeometry(out var center, out float radius, out int axisCount, out double maxVal);
        (int, int)? best = null;
        // Compare squared distance against 16^2 = 256 to avoid unnecessary square-root calls inside the loop.
        double bestD2 = 16d * 16d;

        // A polygon radar needs at least 3 axes to form a valid 2D web.
        if (series is not null && axisCount >= 3)
        {
            for (int s = 0; s < series.Count; s++)
            {
                if (!series[s].IsVisible) continue;
                for (int a = 0; a < Math.Min(axisCount, series[s].Values.Length); a++)
                {
                    // Axis 0 points straight up (-PI/2); subsequent axes step evenly clockwise around 2*PI.
                    double angle = -Math.PI * 0.5 + (a * 2.0 * Math.PI / axisCount);
                    float r = (float)(Math.Clamp(series[s].Values[a] / maxVal, 0d, 1d) * radius);
                    float px = center.X + (float)Math.Cos(angle) * r;
                    float py = center.Y + (float)Math.Sin(angle) * r;
                    double d2 = (px - x) * (px - x) + (py - y) * (py - y);
                    if (d2 <= bestD2)
                    {
                        bestD2 = d2;
                        best = (s, a);
                    }
                }
            }
        }

        // Only mark dirty when the hovered vertex actually changes so moving over empty space doesn't redraw unnecessarily.
        if (_hoveredVertex != best)
        {
            _hoveredVertex = best;
            _overlayDirty = true;
        }
    }

    /// <summary>
    /// Per-frame WPF <see cref="CompositionTarget.Rendering"/> callback that handles device-lost recovery
    /// and draws the radar web rings, axis spokes, labels, series polygons, vertices, and hover tooltip.
    /// </summary>
    private void OnRenderTick(object? sender, EventArgs e)
    {
        // Guard clause: skip drawing when minimized, hidden, or zero-sized.
        if (IsHostMinimizedOrHidden())
            return;

        // If GPU device was lost, wait at least 250 ms between recovery attempts.
        if (_deviceLost)
        {
            double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - _lastRecoveryTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (elapsedMs < 250.0 || _hwndHost == nint.Zero)
                return;
            _lastRecoveryTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                InitializeD3DCore(_hwndHost);
                CreateBackbufferResources();
                ResizeSwapChain();
                _deviceLost = false;
                _overlayDirty = true;
            }
            catch
            {
                Cleanup();
                AttachRenderLoop();
                return;
            }
        }

        // Only draw when dirty and all Direct2D/DXGI targets are valid.
        if (!_overlayDirty || _swapChain is null || _d2dContext is null || _d2dTargetBitmap is null || _d2dFactory is null)
            return;

        // Wait briefly on DXGI's waitable object to cap queued frames at 1 for low input latency.
        WaitForNextFrameSlot(16);

        // Begin Direct2D drawing onto the swap-chain backbuffer bitmap.
        _d2dContext.Target = _d2dTargetBitmap;
        _d2dContext.BeginDraw();

        // Clear the background with the active theme's clear color.
        Vector4 clear = RenderResource.Instance.ClearColor;
        _d2dContext.Clear(new Color4(clear.X, clear.Y, clear.Z, clear.W));

        ComputeScaleAndGeometry(out var center, out float radius, out int axisCount, out double maxVal);
        // Only render the radar chart when there are at least 3 axes to form closed polygons.
        if (axisCount >= 3)
        {
            Vector4 gridCol = RenderResource.Instance.GridColor;
            Vector4 textCol = RenderResource.Instance.AxisTextColor;
            using var gridBrush = _d2dContext.CreateSolidColorBrush(new Color4(gridCol.X, gridCol.Y, gridCol.Z, Math.Max(gridCol.W, 0.22f)));
            using var textBrush = _d2dContext.CreateSolidColorBrush(new Color4(textCol.X, textCol.Y, textCol.Z, textCol.W));

            // Draw concentric polygon spider-web rings from innermost (1/rings) to outermost (100%).
            int rings = Math.Clamp(RingCount, 2, 10);
            for (int r = 1; r <= rings; r++)
            {
                float rr = radius * r / rings;
                using var webPath = _d2dFactory.CreatePathGeometry();
                using var sink = webPath.Open();
                for (int a = 0; a < axisCount; a++)
                {
                    double angle = -Math.PI * 0.5 + (a * 2.0 * Math.PI / axisCount);
                    Vector2 p = center + new Vector2((float)Math.Cos(angle) * rr, (float)Math.Sin(angle) * rr);
                    if (a == 0) sink.BeginFigure(p, FigureBegin.Hollow);
                    else sink.AddLine(p);
                }
                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
                _d2dContext.DrawGeometry(webPath, gridBrush, 1f);
            }

            // Draw radial axis spokes from center to the outer ring, plus text labels just outside each spoke tip.
            for (int a = 0; a < axisCount; a++)
            {
                double angle = -Math.PI * 0.5 + (a * 2.0 * Math.PI / axisCount);
                Vector2 end = center + new Vector2((float)Math.Cos(angle) * radius, (float)Math.Sin(angle) * radius);
                _d2dContext.DrawLine(center, end, gridBrush, 1f);

                if (_labelFormat is not null)
                {
                    string lbl = AxisLabels is not null && a < AxisLabels.Count ? AxisLabels[a] : $"Axis {a + 1}";
                    Vector2 lp = center + new Vector2((float)Math.Cos(angle) * (radius + 24f), (float)Math.Sin(angle) * (radius + 20f));
                    _d2dContext.DrawText(lbl, _labelFormat, new RawRectF(lp.X - 48f, lp.Y - 12f, lp.X + 48f, lp.Y + 12f), textBrush);
                }
            }

            var series = Series;
            if (series is not null)
            {
                // Draw each visible data series as a translucent filled polygon with a solid border and vertex dots.
                for (int s = 0; s < series.Count; s++)
                {
                    if (!series[s].IsVisible || series[s].Values.Length == 0) continue;
                    Vector4 col = series[s].Color ?? RenderResource.Instance.GetSeriesVectorColor(s);
                    using var fillBrush = _d2dContext.CreateSolidColorBrush(new Color4(col.X, col.Y, col.Z, 0.24f));
                    using var strokeBrush = _d2dContext.CreateSolidColorBrush(new Color4(col.X, col.Y, col.Z, 0.95f));

                    // Build the closed polygon connecting each axis's normalized value radius.
                    using var poly = _d2dFactory.CreatePathGeometry();
                    using var sink = poly.Open();
                    for (int a = 0; a < axisCount; a++)
                    {
                        double val = a < series[s].Values.Length ? series[s].Values[a] : 0d;
                        double angle = -Math.PI * 0.5 + (a * 2.0 * Math.PI / axisCount);
                        float rr = (float)(Math.Clamp(val / maxVal, 0d, 1d) * radius);
                        Vector2 p = center + new Vector2((float)Math.Cos(angle) * rr, (float)Math.Sin(angle) * rr);
                        if (a == 0) sink.BeginFigure(p, FigureBegin.Filled);
                        else sink.AddLine(p);
                    }
                    sink.EndFigure(FigureEnd.Closed);
                    sink.Close();

                    // Fill interior with 24% opacity and stroke the perimeter at 2 px width.
                    _d2dContext.FillGeometry(poly, fillBrush);
                    _d2dContext.DrawGeometry(poly, strokeBrush, 2f);

                    // Draw circular markers at every plotted vertex; enlarge the hovered vertex from 3.5 px to 6 px.
                    for (int a = 0; a < Math.Min(axisCount, series[s].Values.Length); a++)
                    {
                        double angle = -Math.PI * 0.5 + (a * 2.0 * Math.PI / axisCount);
                        float rr = (float)(Math.Clamp(series[s].Values[a] / maxVal, 0d, 1d) * radius);
                        Vector2 p = center + new Vector2((float)Math.Cos(angle) * rr, (float)Math.Sin(angle) * rr);
                        bool isHover = _hoveredVertex == (s, a);
                        _d2dContext.FillEllipse(new Ellipse(p, isHover ? 6f : 3.5f, isHover ? 6f : 3.5f), strokeBrush);
                    }
                }

                // If hovering a valid vertex, render a floating tooltip showing series name, axis label, and value.
                // `is (int hs, int ha)` pattern-matches and unpacks the nullable tuple in one step.
                if (_mouseInside && _hoveredVertex is (int hs, int ha) && _tooltipLabelFormat is not null
                    && hs < series.Count && ha < series[hs].Values.Length)
                {
                    string axisName = AxisLabels is not null && ha < AxisLabels.Count ? AxisLabels[ha] : $"Axis {ha + 1}";
                    string tip = $"{series[hs].Name}\n{axisName}: {series[hs].Values[ha]:0.##}";
                    Vector4 tipBgC = RenderResource.Instance.TooltipFillColor;
                    Vector4 tipTxtC = RenderResource.Instance.TooltipTextColor;
                    Vector4 tipBrdC = RenderResource.Instance.PlotBorderColor;
                    using var tipBg = _d2dContext.CreateSolidColorBrush(new Color4(tipBgC.X, tipBgC.Y, tipBgC.Z, tipBgC.W));
                    using var tipTxt = _d2dContext.CreateSolidColorBrush(new Color4(tipTxtC.X, tipTxtC.Y, tipTxtC.Z, tipTxtC.W));
                    using var tipBrd = _d2dContext.CreateSolidColorBrush(new Color4(tipBrdC.X, tipBrdC.Y, tipBrdC.Z, tipBrdC.W));

                    // Clamp tooltip rectangle inside the backbuffer bounds so it never clips off-screen.
                    float tx = Math.Clamp((float)_lastMouse.X + 14f, 6f, Math.Max(6f, _backbufferWidth - 170f));
                    float ty = Math.Clamp((float)_lastMouse.Y - 24f, 6f, Math.Max(6f, _backbufferHeight - 54f));
                    var r = new RawRectF(tx, ty, tx + 164f, ty + 46f);
                    _d2dContext.FillRectangle(r, tipBg);
                    _d2dContext.DrawRectangle(r, tipBrd, 1f);
                    _d2dContext.DrawText(tip, _tooltipLabelFormat, new RawRectF(r.Left + 8f, r.Top + 5f, r.Right - 6f, r.Bottom - 4f), tipTxt);
                }
            }
        }

        // End Direct2D batch, release target binding, and present the frame to the window.
        var endRes = _d2dContext.EndDraw();
        _d2dContext.Target = null;
        var presRes = _swapChain.Present(0, PresentFlags.None);
        // Enter device-lost recovery if Direct2D EndDraw or DXGI Present fails.
        if (endRes.Failure || presRes.Failure)
        {
            _deviceLost = true;
            _lastRecoveryTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            Cleanup();
            AttachRenderLoop();
            return;
        }
        _overlayDirty = false;
    }

    /// <summary>Stops the render loop before destroying the native child <c>HWND</c>.</summary>
    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DetachRenderLoop();
        base.DestroyWindowCore(hwnd);
    }

    /// <summary>Unsubscribes from render loop, theme changes, and series collection notifications on disposal.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DetachRenderLoop();
            RenderResource.Instance.ThemeChanged -= OnThemeChanged;
            AttachSeries(null);
        }
        base.Dispose(disposing);
    }

    /// <summary>Disposes all Direct2D, DirectWrite, DXGI, and Direct3D 11 COM objects owned by this radar chart host.</summary>
    protected override void Cleanup()
    {
        DetachRenderLoop();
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
