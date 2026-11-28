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
public sealed class D3DRadarChartHost : D3DHost
{
    private static readonly BitmapProperties1 TargetBitmapProperties = new(
        new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore),
        dpiX: 96,
        dpiY: 96,
        BitmapOptions.Target | BitmapOptions.CannotDraw);

    private ID3D11Texture2D? _backBufferTexture;
    private ID2D1Bitmap1? _d2dTargetBitmap;
    private ObservableCollection<RadarSeries>? _subscribedSeries;
    private bool _renderLoopAttached;

    private Point _lastMouse;
    private bool _mouseInside;
    private (int SeriesIdx, int AxisIdx)? _hoveredVertex;
    private bool _deviceLost;
    private long _lastRecoveryTicks;

    public IReadOnlyList<string>? AxisLabels
    {
        get => (IReadOnlyList<string>?)GetValue(AxisLabelsProperty);
        set => SetValue(AxisLabelsProperty, value);
    }

    public static readonly DependencyProperty AxisLabelsProperty =
        DependencyProperty.Register(
            nameof(AxisLabels),
            typeof(IReadOnlyList<string>),
            typeof(D3DRadarChartHost),
            new PropertyMetadata(null, OnVisualOptionChanged));

    public ObservableCollection<RadarSeries>? Series
    {
        get => (ObservableCollection<RadarSeries>?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public static readonly DependencyProperty SeriesProperty =
        DependencyProperty.Register(
            nameof(Series),
            typeof(ObservableCollection<RadarSeries>),
            typeof(D3DRadarChartHost),
            new PropertyMetadata(null, OnSeriesChanged));

    public double? MaxValue
    {
        get => (double?)GetValue(MaxValueProperty);
        set => SetValue(MaxValueProperty, value);
    }

    public static readonly DependencyProperty MaxValueProperty =
        DependencyProperty.Register(
            nameof(MaxValue),
            typeof(double?),
            typeof(D3DRadarChartHost),
            new PropertyMetadata(null, OnVisualOptionChanged));

    public int RingCount
    {
        get => (int)GetValue(RingCountProperty);
        set => SetValue(RingCountProperty, value);
    }

    public static readonly DependencyProperty RingCountProperty =
        DependencyProperty.Register(
            nameof(RingCount),
            typeof(int),
            typeof(D3DRadarChartHost),
            new PropertyMetadata(5, OnVisualOptionChanged));

    private static void OnSeriesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DRadarChartHost host)
            host.AttachSeries(e.NewValue as ObservableCollection<RadarSeries>);
    }

    private static void OnVisualOptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is D3DRadarChartHost host)
            host._overlayDirty = true;
    }

    public D3DRadarChartHost()
    {
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ResizeSwapChain));
        MouseMove += HandleMouseMove;
        MouseLeaveHost += () =>
        {
            _mouseInside = false;
            _hoveredVertex = null;
            _overlayDirty = true;
        };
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

    private void AttachSeries(ObservableCollection<RadarSeries>? series)
    {
        if (_subscribedSeries is not null)
            _subscribedSeries.CollectionChanged -= OnSeriesCollectionChanged;
        _subscribedSeries = series;
        if (_subscribedSeries is not null)
            _subscribedSeries.CollectionChanged += OnSeriesCollectionChanged;
        _overlayDirty = true;
    }

    private void OnSeriesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => _overlayDirty = true;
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

        _labelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", 11.5f * scale);
        _labelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
        _labelFormat.ParagraphAlignment = ParagraphAlignment.Center;

        _tooltipLabelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", Vortice.DirectWrite.FontWeight.SemiBold, Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStretch.Normal, 11.5f * scale);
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

    private void ComputeScaleAndGeometry(out Vector2 center, out float radius, out int axisCount, out double maxVal)
    {
        center = new Vector2(_backbufferWidth * 0.5f, _backbufferHeight * 0.5f);
        radius = Math.Max(20f, Math.Min(_backbufferWidth, _backbufferHeight) * 0.38f);

        axisCount = AxisLabels?.Count ?? 0;
        maxVal = MaxValue ?? 0d;

        var series = Series;
        if (series is not null)
        {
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
        if (maxVal <= 0d) maxVal = 1d;
    }

    private void HandleMouseMove(int x, int y)
    {
        _lastMouse = new Point(x, y);
        _mouseInside = true;

        var series = Series;
        ComputeScaleAndGeometry(out var center, out float radius, out int axisCount, out double maxVal);
        (int, int)? best = null;
        double bestD2 = 16d * 16d;

        if (series is not null && axisCount >= 3)
        {
            for (int s = 0; s < series.Count; s++)
            {
                if (!series[s].IsVisible) continue;
                for (int a = 0; a < Math.Min(axisCount, series[s].Values.Length); a++)
                {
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

        if (_hoveredVertex != best)
        {
            _hoveredVertex = best;
            _overlayDirty = true;
        }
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

        if (!_overlayDirty || _swapChain is null || _d2dContext is null || _d2dTargetBitmap is null || _d2dFactory is null)
            return;

        _d2dContext.Target = _d2dTargetBitmap;
        _d2dContext.BeginDraw();

        Vector4 clear = RenderResource.Instance.ClearColor;
        _d2dContext.Clear(new Color4(clear.X, clear.Y, clear.Z, clear.W));

        ComputeScaleAndGeometry(out var center, out float radius, out int axisCount, out double maxVal);
        if (axisCount >= 3)
        {
            Vector4 gridCol = RenderResource.Instance.GridColor;
            Vector4 textCol = RenderResource.Instance.AxisTextColor;
            using var gridBrush = _d2dContext.CreateSolidColorBrush(new Color4(gridCol.X, gridCol.Y, gridCol.Z, Math.Max(gridCol.W, 0.22f)));
            using var textBrush = _d2dContext.CreateSolidColorBrush(new Color4(textCol.X, textCol.Y, textCol.Z, textCol.W));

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
                for (int s = 0; s < series.Count; s++)
                {
                    if (!series[s].IsVisible || series[s].Values.Length == 0) continue;
                    Vector4 col = series[s].Color ?? RenderResource.Instance.GetSeriesVectorColor(s);
                    using var fillBrush = _d2dContext.CreateSolidColorBrush(new Color4(col.X, col.Y, col.Z, 0.24f));
                    using var strokeBrush = _d2dContext.CreateSolidColorBrush(new Color4(col.X, col.Y, col.Z, 0.95f));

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

                    _d2dContext.FillGeometry(poly, fillBrush);
                    _d2dContext.DrawGeometry(poly, strokeBrush, 2f);

                    for (int a = 0; a < Math.Min(axisCount, series[s].Values.Length); a++)
                    {
                        double angle = -Math.PI * 0.5 + (a * 2.0 * Math.PI / axisCount);
                        float rr = (float)(Math.Clamp(series[s].Values[a] / maxVal, 0d, 1d) * radius);
                        Vector2 p = center + new Vector2((float)Math.Cos(angle) * rr, (float)Math.Sin(angle) * rr);
                        bool isHover = _hoveredVertex == (s, a);
                        _d2dContext.FillEllipse(new Ellipse(p, isHover ? 6f : 3.5f, isHover ? 6f : 3.5f), strokeBrush);
                    }
                }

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

                    float tx = Math.Clamp((float)_lastMouse.X + 14f, 6f, Math.Max(6f, _backbufferWidth - 170f));
                    float ty = Math.Clamp((float)_lastMouse.Y - 24f, 6f, Math.Max(6f, _backbufferHeight - 54f));
                    var r = new RawRectF(tx, ty, tx + 164f, ty + 46f);
                    _d2dContext.FillRectangle(r, tipBg);
                    _d2dContext.DrawRectangle(r, tipBrd, 1f);
                    _d2dContext.DrawText(tip, _tooltipLabelFormat, new RawRectF(r.Left + 8f, r.Top + 5f, r.Right - 6f, r.Bottom - 4f), tipTxt);
                }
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
            AttachSeries(null);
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
