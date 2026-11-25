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
public sealed class D3DPieChartHost : D3DHost
{
    private static readonly BitmapProperties1 TargetBitmapProperties = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
        dpiX: 96,
        dpiY: 96,
        BitmapOptions.Target | BitmapOptions.CannotDraw);

    private ID3D11Texture2D? _backBufferTexture;
    private ID2D1Bitmap1? _d2dTargetBitmap;
    private ObservableCollection<PieSlice>? _subscribedSlices;
    private bool _renderLoopAttached;

    private int _hoveredSliceIndex = -1;
    private int _selectedSliceIndex = -1;
    private Point _lastMouse;
    private bool _mouseInside;
    private float[] _explodeAmounts = Array.Empty<float>();
    private bool _deviceLost;
    private long _lastRecoveryTicks;

    public event EventHandler<PieSlice>? SliceClicked;
    public event EventHandler<PieSlice?>? SliceHovered;

    public ObservableCollection<PieSlice>? Slices
    {
        get => (ObservableCollection<PieSlice>?)GetValue(SlicesProperty);
        set => SetValue(SlicesProperty, value);
    }

    public static readonly DependencyProperty SlicesProperty =
        DependencyProperty.Register(
            nameof(Slices),
            typeof(ObservableCollection<PieSlice>),
            typeof(D3DPieChartHost),
            new PropertyMetadata(null, OnSlicesChanged));

    public float InnerRadiusRatio
    {
        get => (float)GetValue(InnerRadiusRatioProperty);
        set => SetValue(InnerRadiusRatioProperty, value);
    }

    public static readonly DependencyProperty InnerRadiusRatioProperty =
        DependencyProperty.Register(
            nameof(InnerRadiusRatio),
            typeof(float),
            typeof(D3DPieChartHost),
            new PropertyMetadata(0.45f, OnVisualOptionChanged));

    public bool ShowLegend
    {
        get => (bool)GetValue(ShowLegendProperty);
        set => SetValue(ShowLegendProperty, value);
    }

    public static readonly DependencyProperty ShowLegendProperty =
        DependencyProperty.Register(
            nameof(ShowLegend),
            typeof(bool),
            typeof(D3DPieChartHost),
            new PropertyMetadata(true, OnVisualOptionChanged));

    public bool ShowPercentageLabels
    {
        get => (bool)GetValue(ShowPercentageLabelsProperty);
        set => SetValue(ShowPercentageLabelsProperty, value);
    }

    public static readonly DependencyProperty ShowPercentageLabelsProperty =
        DependencyProperty.Register(
            nameof(ShowPercentageLabels),
            typeof(bool),
            typeof(D3DPieChartHost),
            new PropertyMetadata(true, OnVisualOptionChanged));

    public string CenterTitle
    {
        get => (string)GetValue(CenterTitleProperty);
        set => SetValue(CenterTitleProperty, value);
    }

    public static readonly DependencyProperty CenterTitleProperty =
        DependencyProperty.Register(
            nameof(CenterTitle),
            typeof(string),
            typeof(D3DPieChartHost),
            new PropertyMetadata(string.Empty, OnVisualOptionChanged));

    private static void OnSlicesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DPieChartHost host)
            host.AttachSlices(e.NewValue as ObservableCollection<PieSlice>);
    }

    private static void OnVisualOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DPieChartHost host)
            host._overlayDirty = true;
    }

    public D3DPieChartHost()
    {
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
        MouseMove += HandleMouseMove;
        MouseLeaveHost += () =>
        {
            _mouseInside = false;
            SetHoveredSlice(-1);
            SetHostCursor(HostCursorKind.Arrow);
        };
        MouseLeftButtonDownAt += HandleLeftClick;
        PaintRequested += () => _overlayDirty = true;
        RenderResource.Instance.ThemeChanged += OnThemeChanged;

        WindowReady += () =>
        {
            InitializeD3DCore(_hwndHost);
            CreateBackbufferResources();
            ResizeSwapChain();
            _overlayDirty = true;
            AttachRenderLoop();
        };
    }

    private void AttachRenderLoop()
    {
        if (_renderLoopAttached) return;
        _renderLoopAttached = true;
        CompositionTarget.Rendering += OnRenderTick;
    }

    private void DetachRenderLoop()
    {
        if (!_renderLoopAttached) return;
        _renderLoopAttached = false;
        CompositionTarget.Rendering -= OnRenderTick;
    }

    private void AttachSlices(ObservableCollection<PieSlice>? slices)
    {
        if (_subscribedSlices is not null)
            _subscribedSlices.CollectionChanged -= OnSlicesCollectionChanged;
        _subscribedSlices = slices;
        if (_subscribedSlices is not null)
            _subscribedSlices.CollectionChanged += OnSlicesCollectionChanged;

        _hoveredSliceIndex = -1;
        _selectedSliceIndex = -1;
        _overlayDirty = true;
    }

    private void OnSlicesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => _overlayDirty = true;
    private void OnThemeChanged() => Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => _overlayDirty = true));

    private void CreateBackbufferResources()
    {
        if (_d2dContext is not null) _d2dContext.Target = null;
        _d2dTargetBitmap?.Dispose(); _d2dTargetBitmap = null;
        _backBufferTexture?.Dispose(); _backBufferTexture = null;

        if (_swapChain is null || _d2dContext is null || _d2dFactory is null || _dwriteFactory is null)
            return;

        _backBufferTexture = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        var desc = _backBufferTexture.Description;
        _backbufferWidth = (int)desc.Width;
        _backbufferHeight = (int)desc.Height;

        using var surface = _backBufferTexture.QueryInterface<IDXGISurface>();
        _d2dTargetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(surface, TargetBitmapProperties);

        _labelFormat?.Dispose();
        _tooltipLabelFormat?.Dispose();
        _d2dFactory.GetDesktopDpi(out float dpiX, out _);
        float scale = dpiX / 96f;

        _labelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", Vortice.DirectWrite.FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStretch.Normal, 11.5f * scale);
        _labelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
        _labelFormat.ParagraphAlignment = ParagraphAlignment.Center;

        _tooltipLabelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", Vortice.DirectWrite.FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStretch.Normal, 12f * scale);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        ResizeSwapChain();
        _overlayDirty = true;
    }

    private void ResizeSwapChain()
    {
        if (_swapChain is null || _hwndHost == nint.Zero || _context is null || _deviceLost)
            return;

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
            if (_d2dContext is not null) _d2dContext.Target = null;
            _d2dTargetBitmap?.Dispose(); _d2dTargetBitmap = null;
            _backBufferTexture?.Dispose(); _backBufferTexture = null;
            _context.ClearState();
            _context.Flush();

            _swapChain.ResizeBuffers(0, (uint)w, (uint)h, Format.Unknown, SwapChainFlags.None);
            CreateBackbufferResources();
            _overlayDirty = true;
        }
        catch (Exception ex) when (IsDeviceLostException(ex))
        {
            _deviceLost = true;
            _lastRecoveryTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            Cleanup();
            AttachRenderLoop();
        }
        catch { }
    }

    private void GetPieGeometry(out Vector2 center, out float outerRadius, out float innerRadius)
    {
        float legendReserve = ShowLegend ? Math.Min(190f, _backbufferWidth * 0.34f) : 0f;
        float availW = Math.Max(40f, _backbufferWidth - legendReserve - 24f);
        float availH = Math.Max(40f, _backbufferHeight - 24f);
        outerRadius = Math.Max(16f, Math.Min(availW, availH) * 0.44f);
        innerRadius = outerRadius * Math.Clamp(InnerRadiusRatio, 0f, 0.85f);
        center = new Vector2(12f + availW * 0.5f, _backbufferHeight * 0.5f);
    }

    private int HitTestSlice(int x, int y)
    {
        var slices = Slices;
        if (slices is null || slices.Count == 0)
            return -1;

        double total = 0;
        for (int i = 0; i < slices.Count; i++)
            if (slices[i].Value > 0) total += slices[i].Value;
        if (total <= 0) return -1;

        GetPieGeometry(out var center, out float outerR, out float innerR);
        float dx = x - center.X;
        float dy = y - center.Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist < innerR || dist > outerR + 12f)
            return -1;

        double angle = Math.Atan2(dy, dx) + Math.PI * 0.5;
        if (angle < 0) angle += Math.PI * 2.0;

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

    private void SetHoveredSlice(int index)
    {
        if (_hoveredSliceIndex == index)
            return;
        _hoveredSliceIndex = index;
        var slices = Slices;
        SliceHovered?.Invoke(this, (slices is not null && index >= 0 && index < slices.Count) ? slices[index] : null);
        _overlayDirty = true;
    }

    private void HandleMouseMove(int x, int y)
    {
        _lastMouse = new Point(x, y);
        _mouseInside = true;
        int hit = HitTestSlice(x, y);
        SetHoveredSlice(hit);
        SetHostCursor(hit >= 0 ? HostCursorKind.Hand : HostCursorKind.Arrow);
        if (hit >= 0) _overlayDirty = true;
    }

    private void HandleLeftClick(int x, int y)
    {
        int hit = HitTestSlice(x, y);
        _selectedSliceIndex = (_selectedSliceIndex == hit) ? -1 : hit;
        if (Slices is not null && hit >= 0 && hit < Slices.Count)
            SliceClicked?.Invoke(this, Slices[hit]);
        _overlayDirty = true;
    }

    private void OnRenderTick(object? sender, EventArgs e)
    {
        if (IsHostMinimizedOrHidden())
            return;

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

        if (_swapChain is null || _d2dContext is null || _d2dTargetBitmap is null || _d2dFactory is null)
            return;

        var slices = Slices;
        int count = slices?.Count ?? 0;
        if (_explodeAmounts.Length != count)
            _explodeAmounts = new float[count];

        bool animating = false;
        for (int i = 0; i < count; i++)
        {
            float target = (i == _hoveredSliceIndex || i == _selectedSliceIndex) ? 10f : 0f;
            float diff = target - _explodeAmounts[i];
            if (MathF.Abs(diff) > 0.15f)
            {
                _explodeAmounts[i] += diff * 0.25f;
                animating = true;
            }
            else
            {
                _explodeAmounts[i] = target;
            }
        }

        if (!_overlayDirty && !animating)
            return;

        _d2dContext.Target = _d2dTargetBitmap;
        _d2dContext.BeginDraw();

        Vector4 clear = RenderResource.Instance.ClearColor;
        _d2dContext.Clear(new Color4(clear.X, clear.Y, clear.Z, clear.W));

        double total = 0;
        if (slices is not null)
        {
            for (int i = 0; i < slices.Count; i++)
                if (slices[i].Value > 0) total += slices[i].Value;
        }

        GetPieGeometry(out var center, out float outerR, out float innerR);
        Vector4 textCol = RenderResource.Instance.AxisTextColor;
        using var textBrush = _d2dContext.CreateSolidColorBrush(new Color4(textCol.X, textCol.Y, textCol.Z, textCol.W));
        Vector4 bgCol = RenderResource.Instance.ClearColor;
        using var separatorBrush = _d2dContext.CreateSolidColorBrush(new Color4(bgCol.X, bgCol.Y, bgCol.Z, 1f));

        if (slices is not null && total > 0)
        {
            double startAngle = -Math.PI * 0.5;
            for (int i = 0; i < slices.Count; i++)
            {
                PieSlice slice = slices[i];
                double val = Math.Max(0, slice.Value);
                if (val <= 0) continue;

                double sweep = (val / total) * Math.PI * 2.0;
                double midAngle = startAngle + sweep * 0.5;
                float explode = _explodeAmounts[i];
                Vector2 sliceCenter = center + new Vector2((float)Math.Cos(midAngle) * explode, (float)Math.Sin(midAngle) * explode);

                Vector4 col = slice.Color ?? RenderResource.Instance.GetSeriesVectorColor(i);
                if (_hoveredSliceIndex >= 0 && _hoveredSliceIndex != i)
                    col.W *= 0.72f;

                using var fillBrush = _d2dContext.CreateSolidColorBrush(new Color4(col.X, col.Y, col.Z, col.W));
                using var path = BuildSliceGeometry(_d2dFactory, sliceCenter, outerR, innerR, startAngle, sweep);
                _d2dContext.FillGeometry(path, fillBrush);
                _d2dContext.DrawGeometry(path, separatorBrush, 1.5f);

                if (ShowPercentageLabels && sweep > 0.24 && _labelFormat is not null)
                {
                    float labelR = innerR > 1f ? (innerR + outerR) * 0.5f : outerR * 0.65f;
                    Vector2 lp = sliceCenter + new Vector2((float)Math.Cos(midAngle) * labelR, (float)Math.Sin(midAngle) * labelR);
                    using var whiteBrush = _d2dContext.CreateSolidColorBrush(new Color4(1f, 1f, 1f, 0.96f));
                    _d2dContext.DrawText($"{val / total * 100.0:0.0}%", _labelFormat, new RawRectF(lp.X - 30f, lp.Y - 12f, lp.X + 30f, lp.Y + 12f), whiteBrush);
                }

                startAngle += sweep;
            }

            if (innerR > 24f && !string.IsNullOrWhiteSpace(CenterTitle) && _labelFormat is not null)
            {
                _d2dContext.DrawText(CenterTitle, _labelFormat, new RawRectF(center.X - innerR, center.Y - 22f, center.X + innerR, center.Y + 22f), textBrush);
            }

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

                float tx = Math.Clamp((float)_lastMouse.X + 14f, 6f, Math.Max(6f, _backbufferWidth - 170f));
                float ty = Math.Clamp((float)_lastMouse.Y - 24f, 6f, Math.Max(6f, _backbufferHeight - 54f));
                var r = new RawRectF(tx, ty, tx + 164f, ty + 46f);
                _d2dContext.FillRectangle(r, tipBg);
                _d2dContext.DrawRectangle(r, tipBrd, 1f);
                _d2dContext.DrawText(tip, _tooltipLabelFormat, new RawRectF(r.Left + 8f, r.Top + 5f, r.Right - 6f, r.Bottom - 4f), tipTxt);
            }
        }

        var endRes = _d2dContext.EndDraw();
        _d2dContext.Target = null;
        var presRes = _swapChain.Present(0, PresentFlags.None);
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
        ArcSize arcSize = clampedSweep > Math.PI ? ArcSize.Large : ArcSize.Small;

        Vector2 outerStart = center + new Vector2((float)Math.Cos(startAngle) * outerR, (float)Math.Sin(startAngle) * outerR);
        Vector2 outerEnd = center + new Vector2((float)Math.Cos(endAngle) * outerR, (float)Math.Sin(endAngle) * outerR);

        sink.BeginFigure(outerStart, FigureBegin.Filled);
        sink.AddArc(new ArcSegment(outerEnd, new Size(outerR, outerR), 0f, SweepDirection.Clockwise, arcSize));

        if (innerR > 1f)
        {
            Vector2 innerEnd = center + new Vector2((float)Math.Cos(endAngle) * innerR, (float)Math.Sin(endAngle) * innerR);
            Vector2 innerStart = center + new Vector2((float)Math.Cos(startAngle) * innerR, (float)Math.Sin(startAngle) * innerR);
            sink.AddLine(innerEnd);
            sink.AddArc(new ArcSegment(innerStart, new Size(innerR, innerR), 0f, SweepDirection.CounterClockwise, arcSize));
        }
        else
        {
            sink.AddLine(center);
        }

        sink.EndFigure(FigureEnd.Closed);
        sink.Close();
        return path;
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DetachRenderLoop();
        base.DestroyWindowCore(hwnd);
    }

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
        _swapChain?.Dispose(); _swapChain = null;
        _context?.Dispose(); _context = null;
        _device?.Dispose(); _device = null;
    }
}
