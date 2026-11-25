using DataGathering.Charts.MathUtils;
using DataGathering.Charts.Models;
using DataGathering.Charts.Themes;
using System.Numerics;
using System.Windows;

namespace DataGathering.Charts.Controls;

public partial class D3DChartHost
{
    private Point _lastMousePosition;
    private bool _isMouseInsidePlot;
    private ChartPointHit? _hoveredHit;
    private string? _hoveredLegendKey;

    private Point? _panStart;
    private Point? _boxZoomStart;
    private Point? _boxZoomCurrent;

    private bool _axisDragX;
    private bool _axisDragY;
    private Point _axisDragStart;

    private bool _minimapDragging;
    private bool _measureDragging;
    private ChartMeasurement? _activeMeasurement;

    #region Public Viewport Navigation & History API
    public float ZoomFactor
    {
        get => _zoomX;
        set
        {
            float clamped = Math.Clamp(value, 1f, MaxZoomLevel);
            if (_zoomX != clamped || _zoomY != clamped)
            {
                PushZoomHistory();
                SetViewportImmediate(clamped, clamped, clamped <= 1f ? null : _zoomCenter);
            }
        }
    }

    public bool CanUndoZoom => _zoomUndoStack.Count > 0;
    public bool CanRedoZoom => _zoomRedoStack.Count > 0;

    public void ZoomIn() => ApplyCenteredZoom(1.45f, 1.45f, animate: EnableSmoothTransitions);
    public void ZoomOut() => ApplyCenteredZoom(1f / 1.45f, 1f / 1.45f, animate: EnableSmoothTransitions);
    public void PanLeft() => PanByFraction(-0.25f, 0f);
    public void PanRight() => PanByFraction(0.25f, 0f);
    public void PanUp() => PanByFraction(0f, 0.25f);
    public void PanDown() => PanByFraction(0f, -0.25f);

    public void ResetView()
    {
        bool changed = _zoomX != 1f || _zoomY != 1f || _zoomCenter.HasValue || _boxZoomStart.HasValue;
        if (changed)
            PushZoomHistory();

        _boxZoomStart = null;
        _boxZoomCurrent = null;

        if (EnableSmoothTransitions && changed)
        {
            _targetZoomX = 1f;
            _targetZoomY = 1f;
            _targetZoomCenter = null;
            _isAnimatingViewport = true;
            _sceneDirty = true;
            _overlayDirty = true;
        }
        else
        {
            SetViewportImmediate(1f, 1f, null);
        }
    }

    public void ClearMeasurement()
    {
        if (!_activeMeasurement.HasValue && !_measureDragging)
            return;

        _measureDragging = false;
        _activeMeasurement = null;
        MeasurementChanged?.Invoke(this, null);
        _overlayDirty = true;
    }

    /// <summary>
    /// Tightly fits the Y-axis to the min/max values visible inside the current X window (with 5% visual padding).
    /// </summary>
    public void FitYToVisible()
    {
        if (_seriesGpuData.Count == 0)
            return;

        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);

        float visMinY = float.MaxValue;
        float visMaxY = float.MinValue;
        bool any = false;

        foreach (var (key, gpu) in _seriesGpuData)
        {
            if (IsSeriesHidden(key))
                continue;
            if (gpu.TryGetVisibleYBounds(viewMin.X, viewMax.X, out float sMin, out float sMax))
            {
                any = true;
                if (sMin < visMinY) visMinY = sMin;
                if (sMax > visMaxY) visMaxY = sMax;
            }
        }

        if (!any)
            return;

        float visSpanY = Math.Max(1e-5f, visMaxY - visMinY);
        float pad = visSpanY * 0.06f;
        float targetMinY = Math.Max(dataMin.Y, visMinY - pad);
        float targetMaxY = Math.Min(dataMax.Y, visMaxY + pad);
        float dataSpanY = Math.Max(1e-5f, dataMax.Y - dataMin.Y);

        float nextZoomY = Math.Clamp(dataSpanY / Math.Max(1e-5f, targetMaxY - targetMinY), 1f, MaxZoomLevel);
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        center.Y = (targetMinY + targetMaxY) * 0.5f;
        center = ClampZoomCenter(center, dataMin, dataMax, _zoomX, nextZoomY);

        PushZoomHistory();
        SetViewportTarget(_zoomX, nextZoomY, center, animate: EnableSmoothTransitions);
    }

    public void UndoZoom()
    {
        if (_zoomUndoStack.Count == 0)
            return;

        _zoomRedoStack.Push(new ChartViewportState(_zoomX, _zoomY, _zoomCenter));
        var prev = _zoomUndoStack.Pop();
        SetViewportTarget(prev.ZoomX, prev.ZoomY, prev.Center, animate: EnableSmoothTransitions);
    }

    public void RedoZoom()
    {
        if (_zoomRedoStack.Count == 0)
            return;

        _zoomUndoStack.Push(new ChartViewportState(_zoomX, _zoomY, _zoomCenter));
        var next = _zoomRedoStack.Pop();
        SetViewportTarget(next.ZoomX, next.ZoomY, next.Center, animate: EnableSmoothTransitions);
    }

    public void ApplySyncedXRange(double absMinX, double absMaxX)
    {
        if (_isApplyingSyncedViewport || !_hasCachedBounds)
            return;

        _isApplyingSyncedViewport = true;
        try
        {
            GetDataBounds(out var dataMin, out var dataMax);
            float dataSpanX = Math.Max(1e-6f, dataMax.X - dataMin.X);
            float relMinX = Math.Clamp((float)(absMinX - _chartXOrigin), dataMin.X, dataMax.X);
            float relMaxX = Math.Clamp((float)(absMaxX - _chartXOrigin), dataMin.X, dataMax.X);
            float reqSpan = Math.Max(1e-6f, relMaxX - relMinX);

            float nextZoomX = Math.Clamp(dataSpanX / reqSpan, 1f, MaxZoomLevel);
            if (nextZoomX <= 1.001f) nextZoomX = 1f;

            Vector2 center = GetZoomCenter(dataMin, dataMax);
            center.X = (relMinX + relMaxX) * 0.5f;
            Vector2? nextCenter = nextZoomX == 1f && _zoomY == 1f
                ? null
                : ClampZoomCenter(center, dataMin, dataMax, nextZoomX, _zoomY);

            SetViewportImmediate(nextZoomX, _zoomY, nextCenter, broadcastSync: false);
        }
        finally
        {
            _isApplyingSyncedViewport = false;
        }
    }

    private void PushZoomHistory()
    {
        var current = new ChartViewportState(_zoomX, _zoomY, _zoomCenter);
        if (_zoomUndoStack.Count > 0 && _zoomUndoStack.Peek() == current)
            return;

        if (_zoomUndoStack.Count >= MaxZoomHistory)
        {
            var items = _zoomUndoStack.ToArray();
            _zoomUndoStack.Clear();
            for (int i = Math.Min(items.Length - 1, MaxZoomHistory - 2); i >= 0; i--)
                _zoomUndoStack.Push(items[i]);
        }
        _zoomUndoStack.Push(current);
        _zoomRedoStack.Clear();
    }

    private void SetViewportTarget(float zoomX, float zoomY, Vector2? center, bool animate)
    {
        if (!animate)
        {
            SetViewportImmediate(zoomX, zoomY, center);
            return;
        }

        _targetZoomX = zoomX;
        _targetZoomY = zoomY;
        _targetZoomCenter = center;
        _isAnimatingViewport = true;
        _sceneDirty = true;
        _overlayDirty = true;
    }

    private void SetViewportImmediate(float zoomX, float zoomY, Vector2? center, bool broadcastSync = true)
    {
        _isAnimatingViewport = false;
        _zoomX = zoomX;
        _zoomY = zoomY;
        _zoomCenter = center;
        _targetZoomX = zoomX;
        _targetZoomY = zoomY;
        _targetZoomCenter = center;

        UpdateZoomDisplayText();
        _sceneDirty = true;
        _overlayDirty = true;
        NotifyViewportChanged(broadcastSync);
    }

    private void StepViewportAnimation()
    {
        const float lerpFactor = 0.28f;
        GetDataBounds(out var dataMin, out var dataMax);
        Vector2 curCenter = GetZoomCenter(dataMin, dataMax);
        Vector2 tgtCenter = _targetZoomCenter ?? (dataMin + dataMax) * 0.5f;

        _zoomX += (_targetZoomX - _zoomX) * lerpFactor;
        _zoomY += (_targetZoomY - _zoomY) * lerpFactor;
        Vector2 nextCenter = Vector2.Lerp(curCenter, tgtCenter, lerpFactor);

        bool doneX = MathF.Abs(_targetZoomX - _zoomX) < 0.005f;
        bool doneY = MathF.Abs(_targetZoomY - _zoomY) < 0.005f;
        float spanScale = MathF.Max(1e-4f, (dataMax - dataMin).Length());
        bool doneC = Vector2.Distance(nextCenter, tgtCenter) < spanScale * 0.0005f;

        if (doneX && doneY && doneC)
        {
            SetViewportImmediate(_targetZoomX, _targetZoomY, _targetZoomCenter);
        }
        else
        {
            _zoomCenter = (_zoomX <= 1.001f && _zoomY <= 1.001f)
                ? null
                : ClampZoomCenter(nextCenter, dataMin, dataMax, _zoomX, _zoomY);
            UpdateZoomDisplayText();
            _sceneDirty = true;
            _overlayDirty = true;
            NotifyViewportChanged(broadcastSync: true);
        }
    }

    private void NotifyViewportChanged(bool broadcastSync)
    {
        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        double absMinX = _chartXOrigin + viewMin.X;
        double absMaxX = _chartXOrigin + viewMax.X;

        ViewportChanged?.Invoke(this, new ChartViewportChangedEventArgs(absMinX, absMaxX, viewMin.Y, viewMax.Y, _zoomX, _zoomY));

        if (broadcastSync && !_isApplyingSyncedViewport && !string.IsNullOrWhiteSpace(_registeredSyncGroup))
            ChartSyncBus.BroadcastXRange(_registeredSyncGroup, this, absMinX, absMaxX);
    }

    private void PanByFraction(float fractionX, float fractionY)
    {
        if ((fractionX != 0f && _zoomX <= 1f) && (fractionY != 0f && _zoomY <= 1f))
            return;

        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        if (_zoomX > 1f) center.X += (viewMax.X - viewMin.X) * fractionX;
        if (_zoomY > 1f) center.Y += (viewMax.Y - viewMin.Y) * fractionY;
        center = ClampZoomCenter(center, dataMin, dataMax, _zoomX, _zoomY);
        SetViewportTarget(_zoomX, _zoomY, center, animate: EnableSmoothTransitions);
    }

    private void ApplyCenteredZoom(float factorX, float factorY, bool animate)
    {
        GetDataBounds(out var dataMin, out var dataMax);
        float baseZoomX = _isAnimatingViewport ? _targetZoomX : _zoomX;
        float baseZoomY = _isAnimatingViewport ? _targetZoomY : _zoomY;

        float nextZoomX = Math.Clamp(baseZoomX * factorX, 1f, MaxZoomLevel);
        float nextZoomY = Math.Clamp(baseZoomY * factorY, 1f, MaxZoomLevel);
        if (nextZoomX <= 1.001f) nextZoomX = 1f;
        if (nextZoomY <= 1.001f) nextZoomY = 1f;

        Vector2? nextCenter = nextZoomX == 1f && nextZoomY == 1f
            ? null
            : ClampZoomCenter(_targetZoomCenter ?? GetZoomCenter(dataMin, dataMax), dataMin, dataMax, nextZoomX, nextZoomY);

        PushZoomHistory();
        SetViewportTarget(nextZoomX, nextZoomY, nextCenter, animate);
        if (AutoFitYOnZoom)
            FitYToVisible();
    }

    private void UpdateZoomDisplayText()
    {
        string text = MathF.Abs(_zoomX - _zoomY) < 0.05f
            ? $"{_zoomX:0.0}×"
            : $"{_zoomX:0.0}× · {_zoomY:0.0}×";

        if (!string.Equals(ZoomLevelDisplay, text, StringComparison.Ordinal))
            SetCurrentValue(ZoomLevelDisplayProperty, text);
    }
    #endregion

    #region Mouse & Keyboard Handlers
    protected virtual void HandleMouseWheelZoom(int delta, int x, int y, bool ctrl, bool shift)
    {
        if (delta == 0)
            return;

        GetDataBounds(out var dataMin, out var dataMax);
        Rect plot = GetPlotRect();
        float xFraction = Math.Clamp((float)((x - plot.Left) / Math.Max(1d, plot.Width)), 0f, 1f);
        float yFraction = Math.Clamp((float)((y - plot.Top) / Math.Max(1d, plot.Height)), 0f, 1f);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);

        float factor = delta > 0 ? 1.24f : 1f / 1.24f;
        float factorX = shift && !ctrl ? 1f : factor;
        float factorY = ctrl && !shift ? 1f : factor;

        float nextZoomX = Math.Clamp(_zoomX * factorX, 1f, MaxZoomLevel);
        float nextZoomY = Math.Clamp(_zoomY * factorY, 1f, MaxZoomLevel);
        if (nextZoomX <= 1.001f) nextZoomX = 1f;
        if (nextZoomY <= 1.001f) nextZoomY = 1f;

        Vector2? nextCenter;
        if (nextZoomX == 1f && nextZoomY == 1f)
        {
            nextCenter = null;
        }
        else
        {
            float anchorX = viewMin.X + xFraction * (viewMax.X - viewMin.X);
            float anchorY = viewMax.Y - yFraction * (viewMax.Y - viewMin.Y);
            float nextWidth = (dataMax.X - dataMin.X) / nextZoomX;
            float nextHeight = (dataMax.Y - dataMin.Y) / nextZoomY;
            Vector2 desiredCenter = new(
                anchorX + (0.5f - xFraction) * nextWidth,
                anchorY + (yFraction - 0.5f) * nextHeight);
            nextCenter = ClampZoomCenter(desiredCenter, dataMin, dataMax, nextZoomX, nextZoomY);
        }

        SetViewportImmediate(nextZoomX, nextZoomY, nextCenter);
        if (AutoFitYOnZoom && !(shift && !ctrl))
            FitYToVisible();
        UpdateHoverTargets();
    }

    private void HandleLeftButtonDown(int x, int y, bool ctrl, bool shift, bool alt)
    {
        Point pt = new(x, y);
        Rect plot = GetPlotRect();

        // 1. Check interactive clickable floating legend first
        if (ShowLegend && TryHandleLegendClick(x, y, ctrl))
            return;

        // 2. Check overview minimap scrubber drag
        if (ShowMinimap && GetMinimapRect().Contains(pt))
        {
            _minimapDragging = true;
            ApplyMinimapScrub(x);
            SetHostCursor(HostCursorKind.SizeWE);
            return;
        }

        // 3. Check X-axis or Y-axis gutter drag zoom
        if (y > plot.Bottom && x >= plot.Left && x <= plot.Right)
        {
            _axisDragX = true;
            _axisDragStart = pt;
            PushZoomHistory();
            SetHostCursor(HostCursorKind.SizeWE);
            return;
        }
        if (x < plot.Left && y >= plot.Top && y <= plot.Bottom)
        {
            _axisDragY = true;
            _axisDragStart = pt;
            PushZoomHistory();
            SetHostCursor(HostCursorKind.SizeNS);
            return;
        }

        if (!plot.Contains(pt))
            return;

        // 4. Measurement ruler tool (Alt+Drag or InteractionMode == Measure)
        if (alt || InteractionMode == ChartInteractionMode.Measure)
        {
            StartMeasurement(pt);
            SetHostCursor(HostCursorKind.Cross);
            return;
        }

        // 5. BoxZoom interaction mode
        if (InteractionMode == ChartInteractionMode.BoxZoom)
        {
            _boxZoomStart = pt;
            _boxZoomCurrent = pt;
            SetHostCursor(HostCursorKind.Cross);
            _overlayDirty = true;
            return;
        }

        // 6. Pinned annotation mode (Ctrl+Click or InteractionMode == Annotate)
        if (ctrl || InteractionMode == ChartInteractionMode.Annotate)
        {
            DropAnnotationAt(pt);
            return;
        }

        // 7. Fire PointClicked if hovering a point, and initiate panning
        if (_hoveredHit is ChartPointHit hit)
            PointClicked?.Invoke(this, new ChartPointEventArgs(hit, isDoubleClick: false, ctrlPressed: ctrl));

        _panStart = pt;
        if (_zoomX > 1f || _zoomY > 1f)
            SetHostCursor(HostCursorKind.SizeAll);
    }

    private void HandleLeftButtonUp(int x, int y)
    {
        if (_minimapDragging)
        {
            _minimapDragging = false;
            UpdateCursorForPosition(x, y);
            return;
        }

        if (_axisDragX || _axisDragY)
        {
            _axisDragX = false;
            _axisDragY = false;
            UpdateCursorForPosition(x, y);
            return;
        }

        if (_measureDragging)
        {
            _measureDragging = false;
            UpdateCursorForPosition(x, y);
            return;
        }

        if (InteractionMode == ChartInteractionMode.BoxZoom && _boxZoomStart.HasValue)
        {
            CommitBoxZoom(x, y);
            UpdateCursorForPosition(x, y);
            return;
        }

        _panStart = null;
        UpdateCursorForPosition(x, y);
    }

    private void HandleDoubleClick(int x, int y)
    {
        Rect plot = GetPlotRect();

        // Double-click legend item -> solo series
        if (ShowLegend && TrySoloLegendSeries(x, y))
            return;

        // Double-click X-axis gutter -> reset X zoom only
        if (y > plot.Bottom && x >= plot.Left && x <= plot.Right)
        {
            PushZoomHistory();
            GetDataBounds(out var dataMin, out var dataMax);
            Vector2 center = GetZoomCenter(dataMin, dataMax);
            center.X = (dataMin.X + dataMax.X) * 0.5f;
            SetViewportTarget(1f, _zoomY, _zoomY <= 1f ? null : center, EnableSmoothTransitions);
            return;
        }

        // Double-click Y-axis gutter -> reset Y zoom only
        if (x < plot.Left && y >= plot.Top && y <= plot.Bottom)
        {
            PushZoomHistory();
            GetDataBounds(out var dataMin, out var dataMax);
            Vector2 center = GetZoomCenter(dataMin, dataMax);
            center.Y = (dataMin.Y + dataMax.Y) * 0.5f;
            SetViewportTarget(_zoomX, 1f, _zoomX <= 1f ? null : center, EnableSmoothTransitions);
            return;
        }

        if (_hoveredHit is ChartPointHit hit)
            PointClicked?.Invoke(this, new ChartPointEventArgs(hit, isDoubleClick: true));

        ResetView();
    }

    private void HandleRightButtonDown(int x, int y)
    {
        Rect plot = GetPlotRect();
        if (!plot.Contains(new Point(x, y)))
            return;

        _boxZoomStart = new Point(x, y);
        _boxZoomCurrent = _boxZoomStart;
        SetHostCursor(HostCursorKind.Cross);
        _overlayDirty = true;
    }

    private void HandleRightButtonUp(int x, int y)
    {
        CommitBoxZoom(x, y);
        UpdateCursorForPosition(x, y);
    }

    private void HandleMiddleButtonDown(int x, int y)
    {
        Rect plot = GetPlotRect();
        Point pt = new(x, y);
        if (!plot.Contains(pt))
            return;

        StartMeasurement(pt);
        SetHostCursor(HostCursorKind.Cross);
    }

    private void HandleMiddleButtonUp(int x, int y)
    {
        _measureDragging = false;
        UpdateCursorForPosition(x, y);
    }

    private void HandleXButtonDown(int xButton)
    {
        if (xButton == 1) UndoZoom();
        else if (xButton == 2) RedoZoom();
    }

    private void HandleMouseLeave()
    {
        _isMouseInsidePlot = false;
        _hoveredHit = null;
        _hoveredLegendKey = null;
        _activeSliceHits.Clear();
        PointHovered?.Invoke(this, null);
        SetHostCursor(HostCursorKind.Arrow);
        _overlayDirty = true;
    }

    private void HandleMouseMove(int x, int y)
    {
        _lastMousePosition = new Point(x, y);
        Rect plot = GetPlotRect();
        bool wasInside = _isMouseInsidePlot;
        _isMouseInsidePlot = plot.Contains(_lastMousePosition);

        if (_minimapDragging)
        {
            ApplyMinimapScrub(x);
            return;
        }

        if (_axisDragX || _axisDragY)
        {
            ApplyAxisGutterDrag(x, y);
            return;
        }

        if (_measureDragging && _activeMeasurement is ChartMeasurement m)
        {
            GetDataBounds(out var dataMin, out var dataMax);
            GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
            Point clamped = new(Math.Clamp(x, plot.Left, plot.Right), Math.Clamp(y, plot.Top, plot.Bottom));
            var (relX, dataY) = _screenPixelMath.PixelToData(clamped, viewMin, viewMax, plot);
            _activeMeasurement = m with { EndX = _chartXOrigin + relX, EndY = dataY };
            MeasurementChanged?.Invoke(this, _activeMeasurement);
            _overlayDirty = true;
            return;
        }

        if (_boxZoomStart.HasValue)
        {
            _boxZoomCurrent = new Point(
                Math.Clamp(x, plot.Left, plot.Right),
                Math.Clamp(y, plot.Top, plot.Bottom));
            _overlayDirty = true;
            return;
        }

        if (_panStart is Point previous)
        {
            if (_zoomX > 1f || _zoomY > 1f)
            {
                GetDataBounds(out var dataMin, out var dataMax);
                GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
                float deltaX = (float)(x - previous.X);
                float deltaY = (float)(y - previous.Y);

                Vector2 center = GetZoomCenter(dataMin, dataMax);
                if (_zoomX > 1f)
                    center.X -= deltaX * (viewMax.X - viewMin.X) / (float)Math.Max(1d, plot.Width);
                if (_zoomY > 1f)
                    center.Y += deltaY * (viewMax.Y - viewMin.Y) / (float)Math.Max(1d, plot.Height);

                SetViewportImmediate(_zoomX, _zoomY, ClampZoomCenter(center, dataMin, dataMax, _zoomX, _zoomY));
            }
            _panStart = new Point(x, y);
            return;
        }

        if (ShowLegend)
        {
            string? nextLegendHover = HitTestLegend(x, y);
            if (!string.Equals(_hoveredLegendKey, nextLegendHover, StringComparison.Ordinal))
            {
                _hoveredLegendKey = nextLegendHover;
                _sceneDirty = true;
                _overlayDirty = true;
            }
        }

        UpdateCursorForPosition(x, y);
        UpdateHoverTargets();
        if (ShowCrosshair && (_isMouseInsidePlot || wasInside))
            _overlayDirty = true;
    }

    private void HandleKeyPressed(int vk, bool ctrl, bool shift, bool alt)
    {
        const int VK_BACK = 0x08;
        const int VK_ESCAPE = 0x1B;
        const int VK_HOME = 0x24;
        const int VK_LEFT = 0x25;
        const int VK_UP = 0x26;
        const int VK_RIGHT = 0x27;
        const int VK_DOWN = 0x28;
        const int VK_DELETE = 0x2E;
        const int VK_C = 0x43;
        const int VK_F = 0x46;
        const int VK_G = 0x47;
        const int VK_L = 0x4C;
        const int VK_M = 0x4D;
        const int VK_P = 0x50;
        const int VK_R = 0x52;
        const int VK_OEM_PLUS = 0xBB;
        const int VK_OEM_MINUS = 0xBD;
        const int VK_ADD = 0x6B;
        const int VK_SUBTRACT = 0x6D;

        float panStep = shift ? 0.05f : 0.18f;

        switch (vk)
        {
            case VK_ESCAPE:
                if (_boxZoomStart.HasValue)
                {
                    _boxZoomStart = null;
                    _boxZoomCurrent = null;
                    _overlayDirty = true;
                }
                else if (_activeMeasurement.HasValue)
                {
                    ClearMeasurement();
                }
                else
                {
                    ResetView();
                }
                break;

            case VK_HOME:
            case VK_R:
                ResetView();
                break;

            case VK_BACK:
                UndoZoom();
                break;

            case VK_LEFT:
                if (alt) UndoZoom();
                else PanByFraction(-panStep, 0f);
                break;

            case VK_RIGHT:
                if (alt) RedoZoom();
                else PanByFraction(panStep, 0f);
                break;

            case VK_UP:
                PanByFraction(0f, panStep);
                break;

            case VK_DOWN:
                PanByFraction(0f, -panStep);
                break;

            case VK_OEM_PLUS:
            case VK_ADD:
                ZoomIn();
                break;

            case VK_OEM_MINUS:
            case VK_SUBTRACT:
                ZoomOut();
                break;

            case VK_F:
                FitYToVisible();
                break;

            case VK_G:
                SetCurrentValue(ShowGridProperty, !ShowGrid);
                break;

            case VK_C:
                SetCurrentValue(ShowCrosshairProperty, !ShowCrosshair);
                break;

            case VK_L:
                SetCurrentValue(ShowLegendProperty, !ShowLegend);
                break;

            case VK_M:
                SetCurrentValue(
                    InteractionModeProperty,
                    InteractionMode == ChartInteractionMode.Measure
                        ? ChartInteractionMode.Navigate
                        : ChartInteractionMode.Measure);
                break;

            case VK_P:
                SetCurrentValue(ShowPerformanceOverlayProperty, !ShowPerformanceOverlay);
                break;

            case VK_DELETE:
                ClearMeasurement();
                ClearAnnotations();
                break;
        }
    }
    #endregion

    #region Interaction Helpers
    private void UpdateCursorForPosition(int x, int y)
    {
        Rect plot = GetPlotRect();
        Point pt = new(x, y);

        if (ShowLegend && _hoveredLegendKey is not null)
        {
            SetHostCursor(HostCursorKind.Hand);
            return;
        }
        if (ShowMinimap && GetMinimapRect().Contains(pt))
        {
            SetHostCursor(HostCursorKind.SizeWE);
            return;
        }
        if (y > plot.Bottom && x >= plot.Left && x <= plot.Right)
        {
            SetHostCursor(HostCursorKind.SizeWE);
            return;
        }
        if (x < plot.Left && y >= plot.Top && y <= plot.Bottom)
        {
            SetHostCursor(HostCursorKind.SizeNS);
            return;
        }
        if (plot.Contains(pt) && InteractionMode is ChartInteractionMode.Measure or ChartInteractionMode.BoxZoom)
        {
            SetHostCursor(HostCursorKind.Cross);
            return;
        }
        SetHostCursor(HostCursorKind.Arrow);
    }

    private void CommitBoxZoom(int x, int y)
    {
        if (_boxZoomStart is not Point start)
            return;

        Rect plot = GetPlotRect();
        Point end = new(Math.Clamp(x, plot.Left, plot.Right), Math.Clamp(y, plot.Top, plot.Bottom));
        _boxZoomStart = null;
        _boxZoomCurrent = null;

        double leftPx = Math.Min(start.X, end.X);
        double rightPx = Math.Max(start.X, end.X);
        double topPx = Math.Min(start.Y, end.Y);
        double bottomPx = Math.Max(start.Y, end.Y);

        if (rightPx - leftPx >= 8d && bottomPx - topPx >= 8d && plot.Width > 0 && plot.Height > 0)
        {
            GetDataBounds(out var dataMin, out var dataMax);
            GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);

            float fracLeft = (float)((leftPx - plot.Left) / plot.Width);
            float fracRight = (float)((rightPx - plot.Left) / plot.Width);
            float fracTop = (float)((topPx - plot.Top) / plot.Height);
            float fracBottom = (float)((bottomPx - plot.Top) / plot.Height);

            float newMinX = viewMin.X + fracLeft * (viewMax.X - viewMin.X);
            float newMaxX = viewMin.X + fracRight * (viewMax.X - viewMin.X);
            float newMaxY = viewMax.Y - fracTop * (viewMax.Y - viewMin.Y);
            float newMinY = viewMax.Y - fracBottom * (viewMax.Y - viewMin.Y);

            float dataSpanX = Math.Max(1e-6f, dataMax.X - dataMin.X);
            float dataSpanY = Math.Max(1e-6f, dataMax.Y - dataMin.Y);

            float nextZoomX = Math.Clamp(dataSpanX / Math.Max(1e-6f, newMaxX - newMinX), 1f, MaxZoomLevel);
            float nextZoomY = Math.Clamp(dataSpanY / Math.Max(1e-6f, newMaxY - newMinY), 1f, MaxZoomLevel);
            Vector2 nextCenter = ClampZoomCenter(
                new Vector2((newMinX + newMaxX) * 0.5f, (newMinY + newMaxY) * 0.5f),
                dataMin, dataMax, nextZoomX, nextZoomY);

            PushZoomHistory();
            SetViewportTarget(nextZoomX, nextZoomY, nextCenter, animate: EnableSmoothTransitions);
        }
        else
        {
            _overlayDirty = true;
        }
    }

    private void StartMeasurement(Point pt)
    {
        Rect plot = GetPlotRect();
        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        var (relX, dataY) = _screenPixelMath.PixelToData(pt, viewMin, viewMax, plot);
        double absX = _chartXOrigin + relX;

        _measureDragging = true;
        _activeMeasurement = new ChartMeasurement(absX, dataY, absX, dataY);
        MeasurementChanged?.Invoke(this, _activeMeasurement);
        _overlayDirty = true;
    }

    private void DropAnnotationAt(Point pt)
    {
        if (_hoveredHit is ChartPointHit hit)
        {
            string yVal = YValueDisplayFormat?.DataToText(hit.Y) ?? hit.Y.ToString("0.##");
            string xVal = XValueDisplayFormat?.DataToText(hit.X) ?? hit.X.ToString("0.##");
            AddAnnotation(new ChartAnnotation(hit.X, hit.Y, $"{hit.SeriesKey}: {yVal}", xVal, hit.SeriesKey, hit.SeriesColor));
            return;
        }

        Rect plot = GetPlotRect();
        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        var (relX, dataY) = _screenPixelMath.PixelToData(pt, viewMin, viewMax, plot);
        double absX = _chartXOrigin + relX;
        string yText = YValueDisplayFormat?.DataToText(dataY) ?? dataY.ToString("0.##");
        string xText = XValueDisplayFormat?.DataToText(absX) ?? absX.ToString("0.##");
        AddAnnotation(new ChartAnnotation(absX, dataY, yText, xText));
    }

    private void ApplyAxisGutterDrag(int x, int y)
    {
        GetDataBounds(out var dataMin, out var dataMax);
        Vector2 center = GetZoomCenter(dataMin, dataMax);

        if (_axisDragX)
        {
            float dx = (float)(x - _axisDragStart.X);
            float scale = MathF.Exp(dx * 0.008f);
            float nextZoomX = Math.Clamp(_zoomX * scale, 1f, MaxZoomLevel);
            if (nextZoomX <= 1.001f) nextZoomX = 1f;
            SetViewportImmediate(nextZoomX, _zoomY, nextZoomX == 1f && _zoomY == 1f ? null : ClampZoomCenter(center, dataMin, dataMax, nextZoomX, _zoomY));
        }
        else if (_axisDragY)
        {
            float dy = (float)(_axisDragStart.Y - y);
            float scale = MathF.Exp(dy * 0.008f);
            float nextZoomY = Math.Clamp(_zoomY * scale, 1f, MaxZoomLevel);
            if (nextZoomY <= 1.001f) nextZoomY = 1f;
            SetViewportImmediate(_zoomX, nextZoomY, _zoomX == 1f && nextZoomY == 1f ? null : ClampZoomCenter(center, dataMin, dataMax, _zoomX, nextZoomY));
        }

        _axisDragStart = new Point(x, y);
    }

    private void ApplyMinimapScrub(int x)
    {
        if (_zoomX <= 1f)
            return;

        Rect mm = GetMinimapRect();
        float frac = Math.Clamp((float)((x - mm.Left) / Math.Max(1d, mm.Width)), 0f, 1f);
        GetDataBounds(out var dataMin, out var dataMax);
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        center.X = dataMin.X + frac * (dataMax.X - dataMin.X);
        SetViewportImmediate(_zoomX, _zoomY, ClampZoomCenter(center, dataMin, dataMax, _zoomX, _zoomY));
    }

    private string? HitTestLegend(int x, int y)
    {
        for (int i = 0; i < _legendHitRects.Count; i++)
        {
            var (key, rect) = _legendHitRects[i];
            if (x >= rect.Left && x <= rect.Right && y >= rect.Top && y <= rect.Bottom)
                return key;
        }
        return null;
    }

    private bool TryHandleLegendClick(int x, int y, bool ctrl)
    {
        string? key = HitTestLegend(x, y);
        if (key is null)
            return false;

        if (ctrl)
            return TrySoloLegendSeries(x, y);

        if (!_interactiveHiddenSeries.Remove(key))
            _interactiveHiddenSeries.Add(key);

        _sceneDirty = true;
        _overlayDirty = true;
        return true;
    }

    private bool TrySoloLegendSeries(int x, int y)
    {
        string? key = HitTestLegend(x, y);
        if (key is null)
            return false;

        bool alreadySoloed = _interactiveHiddenSeries.Count == Math.Max(0, _seriesDrawOrder.Count - 1)
            && !_interactiveHiddenSeries.Contains(key);

        _interactiveHiddenSeries.Clear();
        if (!alreadySoloed)
        {
            for (int i = 0; i < _seriesDrawOrder.Count; i++)
            {
                if (!string.Equals(_seriesDrawOrder[i], key, StringComparison.Ordinal))
                    _interactiveHiddenSeries.Add(_seriesDrawOrder[i]);
            }
        }

        _sceneDirty = true;
        _overlayDirty = true;
        return true;
    }

    private void UpdateHoverTargets()
    {
        ChartPointHit? previousHit = _hoveredHit;
        ChartPointHit? nextHit = null;
        _activeSliceHits.Clear();

        if (_isMouseInsidePlot && _seriesDrawOrder.Count > 0)
        {
            Rect plot = GetPlotRect();
            if (plot.Width > 0 && plot.Height > 0)
            {
                GetDataBounds(out var dataMin, out var dataMax);
                GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
                double spanX = viewMax.X - viewMin.X;
                double spanY = viewMax.Y - viewMin.Y;

                if (spanX > 0 && spanY > 0)
                {
                    double mouseX = _lastMousePosition.X;
                    double mouseY = _lastMousePosition.Y;
                    float targetRelX = (float)(viewMin.X + ((mouseX - plot.Left) / plot.Width) * spanX);
                    double scaleX = plot.Width / spanX;
                    double scaleY = plot.Height / spanY;

                    const double radiusPx = 14d;
                    double bestDistSq = radiusPx * radiusPx;

                    for (int s = 0; s < _seriesDrawOrder.Count; s++)
                    {
                        string key = _seriesDrawOrder[s];
                        if (IsSeriesHidden(key) || !_seriesGpuData.TryGetValue(key, out var gpu) || gpu.Count == 0)
                            continue;

                        Vector4 seriesColor = gpu.BoundSeries?.Color ?? RenderResource.Instance.GetSeriesVectorColor(s);

                        if (gpu.IsSortedByX)
                        {
                            // O(log N) lookup per series - instant even at 500,000+ points!
                            int nearestIdx = ScreenPixelMath.FindNearestIndexSorted(gpu.RawRelativeX, gpu.Count, targetRelX);
                            if (nearestIdx >= 0)
                            {
                                double px = (gpu.RawRelativeX[nearestIdx] - viewMin.X) * scaleX + plot.Left;
                                double py = plot.Bottom - (gpu.RawY[nearestIdx] - viewMin.Y) * scaleY;
                                double dx = px - mouseX;
                                double dy = py - mouseY;
                                double d2 = dx * dx + dy * dy;

                                var sliceHit = new ChartPointHit(key, nearestIdx, gpu.RawAbsX[nearestIdx], gpu.RawY[nearestIdx], seriesColor, Math.Sqrt(d2));
                                if (Math.Abs(dx) <= 48d)
                                    _activeSliceHits.Add(sliceHit);

                                if (d2 <= bestDistSq)
                                {
                                    bestDistSq = d2;
                                    nextHit = sliceHit;
                                }
                            }
                        }
                        else
                        {
                            // Bounded scan for unsorted scatter datasets
                            int step = Math.Max(1, gpu.Count / 20_000);
                            for (int i = 0; i < gpu.Count; i += step)
                            {
                                double px = (gpu.RawRelativeX[i] - viewMin.X) * scaleX + plot.Left;
                                double dx = px - mouseX;
                                if (Math.Abs(dx) > radiusPx) continue;
                                double py = plot.Bottom - (gpu.RawY[i] - viewMin.Y) * scaleY;
                                double dy = py - mouseY;
                                double d2 = dx * dx + dy * dy;
                                if (d2 <= bestDistSq)
                                {
                                    bestDistSq = d2;
                                    nextHit = new ChartPointHit(key, i, gpu.RawAbsX[i], gpu.RawY[i], seriesColor, Math.Sqrt(d2));
                                }
                            }
                        }
                    }

                    if (_activeSliceHits.Count > 1)
                        _activeSliceHits.Sort((a, b) => a.DistancePixels.CompareTo(b.DistancePixels));
                }
            }
        }

        _hoveredHit = nextHit;
        if (!Nullable.Equals(previousHit, nextHit))
        {
            PointHovered?.Invoke(this, nextHit);
            _overlayDirty = true;
        }
    }
    #endregion
}

