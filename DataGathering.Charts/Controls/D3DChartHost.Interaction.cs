// ============================================================================
// File: D3DChartHost.Interaction.cs
// Purpose: Interaction partial class file for the D3DChartHost WPF chart control.
//   This file handles:
//   - Public viewport navigation APIs (ZoomIn, ZoomOut, PanLeft/Right/Up/Down,
//     ResetView, FitYToVisible, UndoZoom/RedoZoom, and ApplySyncedXRange).
//   - Smooth per-frame viewport animation (linear interpolation / lerp toward
//     target zoom and center) and zoom undo/redo history stacks.
//   - Mouse wheel zooming anchored to the cursor position, left-drag panning,
//     right-drag / BoxZoom rubber-band zoom box, axis gutter zoom dragging,
//     overview minimap scrubbing, interactive measurement ruler, pinned
//     annotations, clickable/soloable floating legend, and keyboard shortcuts.
//   - Hover crosshair & tooltip hit-testing using O(log N) binary search on
//     X-sorted series and bounded scanning on unsorted scatter datasets.
// ============================================================================
using DataGathering.Charts.MathUtils;
using DataGathering.Charts.Models;
using DataGathering.Charts.Themes;
using System.Numerics;
using System.Windows;

namespace DataGathering.Charts.Controls;

/// <summary>
/// Interaction partial implementation of <see cref="D3DChartHost"/> covering zoom/pan math,
/// undo/redo history, mouse &amp; keyboard input, cursor feedback, legend toggling, and hover hit-testing.
/// </summary>
public partial class D3DChartHost
{
    /// <summary>
    /// Last known mouse cursor position relative to the chart host (in physical pixels).
    /// </summary>
    private Point _lastMousePosition;

    /// <summary>
    /// True when the mouse cursor is currently inside the inner plot rectangle.
    /// </summary>
    private bool _isMouseInsidePlot;

    /// <summary>
    /// Nearest data point currently under the mouse cursor (or <c>null</c> when nothing is within snap radius).
    /// </summary>
    private ChartPointHit? _hoveredHit;

    /// <summary>
    /// Key of the floating legend row currently under the mouse cursor, or <c>null</c>.
    /// </summary>
    private string? _hoveredLegendKey;

    /// <summary>
    /// Previous mouse position while left-drag panning is active; <c>null</c> when not panning.
    /// <c>Point?</c> is a nullable struct in C#.
    /// </summary>
    private Point? _panStart;

    /// <summary>
    /// Starting pixel corner of an active rubber-band zoom box selection, or <c>null</c>.
    /// </summary>
    private Point? _boxZoomStart;

    /// <summary>
    /// Current live mouse corner of an active rubber-band zoom box selection, or <c>null</c>.
    /// </summary>
    private Point? _boxZoomCurrent;

    /// <summary>
    /// True while the user is dragging horizontally along the bottom X-axis gutter to stretch/compress X zoom.
    /// </summary>
    private bool _axisDragX;

    /// <summary>
    /// True while the user is dragging vertically along the left Y-axis gutter to stretch/compress Y zoom.
    /// </summary>
    private bool _axisDragY;

    /// <summary>
    /// Last pixel position recorded during an axis-gutter drag gesture.
    /// </summary>
    private Point _axisDragStart;

    /// <summary>
    /// True while dragging inside the top overview minimap bar to scrub the zoomed X window.
    /// </summary>
    private bool _minimapDragging;

    /// <summary>
    /// True while dragging the delta measurement ruler across the plot.
    /// </summary>
    private bool _measureDragging;

    /// <summary>
    /// Active measurement ruler coordinates (start/end X and Y), or <c>null</c> when cleared.
    /// </summary>
    private ChartMeasurement? _activeMeasurement;

    #region Public Viewport Navigation & History API
    /// <summary>
    /// Gets or sets a uniform horizontal and vertical zoom factor (clamped between <c>1.0</c> and <see cref="MaxZoomLevel"/>).
    /// Setting a new value records an undo snapshot and updates the viewport immediately.
    /// </summary>
    public float ZoomFactor
    {
        get => _zoomX;
        set
        {
            // Keep zoom within [1x, MaxZoomLevel] and apply only if it actually changes.
            float clamped = Math.Clamp(value, 1f, MaxZoomLevel);
            if (_zoomX != clamped || _zoomY != clamped)
            {
                PushZoomHistory();
                SetViewportImmediate(clamped, clamped, clamped <= 1f ? null : _zoomCenter);
            }
        }
    }

    /// <summary>
    /// Gets whether at least one previous zoom/pan state is available to undo.
    /// The <c>=&gt;</c> syntax defines a read-only expression-bodied property.
    /// </summary>
    public bool CanUndoZoom => _zoomUndoStack.Count > 0;

    /// <summary>
    /// Gets whether at least one undone zoom/pan state is available to redo.
    /// </summary>
    public bool CanRedoZoom => _zoomRedoStack.Count > 0;

    /// <summary>
    /// Zooms in symmetrically by 1.45x around the current viewport center.
    /// </summary>
    public void ZoomIn() => ApplyCenteredZoom(1.45f, 1.45f, animate: EnableSmoothTransitions);

    /// <summary>
    /// Zooms out symmetrically by 1/1.45x around the current viewport center.
    /// </summary>
    public void ZoomOut() => ApplyCenteredZoom(1f / 1.45f, 1f / 1.45f, animate: EnableSmoothTransitions);

    /// <summary>
    /// Pans the visible window left by 25% of the current visible X span.
    /// </summary>
    public void PanLeft() => PanByFraction(-0.25f, 0f);

    /// <summary>
    /// Pans the visible window right by 25% of the current visible X span.
    /// </summary>
    public void PanRight() => PanByFraction(0.25f, 0f);

    /// <summary>
    /// Pans the visible window up by 25% of the current visible Y span.
    /// </summary>
    public void PanUp() => PanByFraction(0f, 0.25f);

    /// <summary>
    /// Pans the visible window down by 25% of the current visible Y span.
    /// </summary>
    public void PanDown() => PanByFraction(0f, -0.25f);

    /// <summary>
    /// Resets zoom and pan back to 1.0x (full dataset view) and clears any active zoom-box selection.
    /// </summary>
    public void ResetView()
    {
        // Only push an undo entry if the viewport was actually zoomed, panned, or mid-selection.
        bool changed = _zoomX != 1f || _zoomY != 1f || _zoomCenter.HasValue || _boxZoomStart.HasValue;
        if (changed)
            PushZoomHistory();

        _boxZoomStart = null;
        _boxZoomCurrent = null;

        // Smoothly animate back to 1x if transitions are enabled and the view actually moved; otherwise snap immediately.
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

    /// <summary>
    /// Clears the active measurement ruler overlay and notifies <see cref="MeasurementChanged"/> listeners with <c>null</c>.
    /// </summary>
    public void ClearMeasurement()
    {
        // Guard clause: skip work and event firing if no measurement is active.
        if (!_activeMeasurement.HasValue && !_measureDragging)
            return;

        _measureDragging = false;
        _activeMeasurement = null;
        MeasurementChanged?.Invoke(this, null);
        _overlayDirty = true;
    }

    /// <summary>
    /// Tightly fits the Y-axis to the min/max values visible inside the current X window (with 6% visual padding).
    /// </summary>
    public void FitYToVisible()
    {
        // Nothing to fit if no series have been uploaded to the GPU yet.
        if (_seriesGpuData.Count == 0)
            return;

        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);

        float visMinY = float.MaxValue;
        float visMaxY = float.MinValue;
        bool any = false;

        // Scan every visible series for its Y min/max inside [viewMin.X, viewMax.X].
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

        // Expand the visible Y span by 6% padding on top and bottom, clamped to full data bounds.
        float visSpanY = Math.Max(1e-5f, visMaxY - visMinY);
        float pad = visSpanY * 0.06f;
        float targetMinY = Math.Max(dataMin.Y, visMinY - pad);
        float targetMaxY = Math.Min(dataMax.Y, visMaxY + pad);
        float dataSpanY = Math.Max(1e-5f, dataMax.Y - dataMin.Y);

        // Compute the new vertical zoom ratio and recenter Y on the midpoint of [targetMinY, targetMaxY].
        float nextZoomY = Math.Clamp(dataSpanY / Math.Max(1e-5f, targetMaxY - targetMinY), 1f, MaxZoomLevel);
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        center.Y = (targetMinY + targetMaxY) * 0.5f;
        center = ClampZoomCenter(center, dataMin, dataMax, _zoomX, nextZoomY);

        PushZoomHistory();
        SetViewportTarget(_zoomX, nextZoomY, center, animate: EnableSmoothTransitions);
    }

    /// <summary>
    /// Restores the previous viewport zoom/pan state from the undo stack and saves the current state to redo.
    /// </summary>
    public void UndoZoom()
    {
        if (_zoomUndoStack.Count == 0)
            return;

        _zoomRedoStack.Push(new ChartViewportState(_zoomX, _zoomY, _zoomCenter));
        var prev = _zoomUndoStack.Pop();
        SetViewportTarget(prev.ZoomX, prev.ZoomY, prev.Center, animate: EnableSmoothTransitions);
    }

    /// <summary>
    /// Re-applies the next viewport zoom/pan state from the redo stack and saves the current state to undo.
    /// </summary>
    public void RedoZoom()
    {
        if (_zoomRedoStack.Count == 0)
            return;

        _zoomUndoStack.Push(new ChartViewportState(_zoomX, _zoomY, _zoomCenter));
        var next = _zoomRedoStack.Pop();
        SetViewportTarget(next.ZoomX, next.ZoomY, next.Center, animate: EnableSmoothTransitions);
    }

    /// <summary>
    /// Implements <see cref="IChartViewportSyncTarget.ApplySyncedXRange"/> so another chart in the same
    /// <see cref="SyncGroup"/> can synchronize this chart's horizontal window without altering its Y zoom.
    /// </summary>
    /// <param name="absMinX">Requested left edge in absolute (double-precision) X coordinates.</param>
    /// <param name="absMaxX">Requested right edge in absolute (double-precision) X coordinates.</param>
    public void ApplySyncedXRange(double absMinX, double absMaxX)
    {
        // Guard against recursive sync callbacks and uninitialized data bounds.
        if (_isApplyingSyncedViewport || !_hasCachedBounds)
            return;

        _isApplyingSyncedViewport = true;
        // try/finally guarantees _isApplyingSyncedViewport is reset even if an exception occurs.
        try
        {
            GetDataBounds(out var dataMin, out var dataMax);
            float dataSpanX = Math.Max(1e-6f, dataMax.X - dataMin.X);
            // Convert incoming absolute double X bounds into this chart's relative float coordinate space.
            float relMinX = Math.Clamp((float)(absMinX - _chartXOrigin), dataMin.X, dataMax.X);
            float relMaxX = Math.Clamp((float)(absMaxX - _chartXOrigin), dataMin.X, dataMax.X);
            float reqSpan = Math.Max(1e-6f, relMaxX - relMinX);

            // Convert the requested span into an X zoom multiplier, snapping values very close to 1.0 back to 1.0.
            float nextZoomX = Math.Clamp(dataSpanX / reqSpan, 1f, MaxZoomLevel);
            if (nextZoomX <= 1.001f) nextZoomX = 1f;

            Vector2 center = GetZoomCenter(dataMin, dataMax);
            center.X = (relMinX + relMaxX) * 0.5f;
            Vector2? nextCenter = nextZoomX == 1f && _zoomY == 1f
                ? null
                : ClampZoomCenter(center, dataMin, dataMax, nextZoomX, _zoomY);

            // Apply immediately with broadcastSync: false so we don't ping-pong back to the sender chart.
            SetViewportImmediate(nextZoomX, _zoomY, nextCenter, broadcastSync: false);
        }
        finally
        {
            _isApplyingSyncedViewport = false;
        }
    }

    /// <summary>
    /// Saves the current zoom/pan state onto <see cref="_zoomUndoStack"/> (capping history at <see cref="MaxZoomHistory"/>)
    /// and clears the redo stack because a new navigation branch started.
    /// </summary>
    private void PushZoomHistory()
    {
        var current = new ChartViewportState(_zoomX, _zoomY, _zoomCenter);
        // Avoid pushing duplicate consecutive entries onto the undo stack.
        if (_zoomUndoStack.Count > 0 && _zoomUndoStack.Peek() == current)
            return;

        // If at capacity, rebuild the stack keeping only the newest (MaxZoomHistory - 1) entries.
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

    /// <summary>
    /// Updates the viewport to (<paramref name="zoomX"/>, <paramref name="zoomY"/>, <paramref name="center"/>),
    /// either smoothly animating over subsequent frames or snapping immediately.
    /// </summary>
    /// <param name="zoomX">Target horizontal zoom factor.</param>
    /// <param name="zoomY">Target vertical zoom factor.</param>
    /// <param name="center">Target center in relative data coordinates, or <c>null</c>.</param>
    /// <param name="animate"><c>true</c> to interpolate across frames; <c>false</c> to apply immediately.</param>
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

    /// <summary>
    /// Snaps the viewport immediately to the specified zoom/center without animation,
    /// updates the zoom badge text, marks scene/overlay dirty, and notifies listeners/sync bus.
    /// </summary>
    /// <param name="zoomX">New horizontal zoom factor.</param>
    /// <param name="zoomY">New vertical zoom factor.</param>
    /// <param name="center">New relative data center, or <c>null</c>.</param>
    /// <param name="broadcastSync">Whether to broadcast the new X range to <see cref="ChartSyncBus"/>.</param>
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

    /// <summary>
    /// Advances smooth viewport zoom/pan animation by one frame using exponential linear interpolation (lerp),
    /// snapping cleanly to the final target once within epsilon thresholds.
    /// </summary>
    private void StepViewportAnimation()
    {
        // Move 28% of the remaining distance toward the target each frame for a smooth ease-out feel.
        const float lerpFactor = 0.28f;
        GetDataBounds(out var dataMin, out var dataMax);
        Vector2 curCenter = GetZoomCenter(dataMin, dataMax);
        Vector2 tgtCenter = _targetZoomCenter ?? (dataMin + dataMax) * 0.5f;

        _zoomX += (_targetZoomX - _zoomX) * lerpFactor;
        _zoomY += (_targetZoomY - _zoomY) * lerpFactor;
        Vector2 nextCenter = Vector2.Lerp(curCenter, tgtCenter, lerpFactor);

        // Check whether zoom X, zoom Y, and center are close enough to snap to the exact targets.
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

    /// <summary>
    /// Raises <see cref="ViewportChanged"/> with absolute double-precision X bounds and optionally broadcasts
    /// the X range to peer charts in the same <see cref="SyncGroup"/>.
    /// </summary>
    /// <param name="broadcastSync">True to publish to <see cref="ChartSyncBus"/>.</param>
    private void NotifyViewportChanged(bool broadcastSync)
    {
        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        double absMinX = _chartXOrigin + viewMin.X;
        double absMaxX = _chartXOrigin + viewMax.X;

        ViewportChanged?.Invoke(this, new ChartViewportChangedEventArgs(absMinX, absMaxX, viewMin.Y, viewMax.Y, _zoomX, _zoomY));

        // Only broadcast if initiated locally (not while applying an incoming sync) and a SyncGroup is active.
        if (broadcastSync && !_isApplyingSyncedViewport && !string.IsNullOrWhiteSpace(_registeredSyncGroup))
            ChartSyncBus.BroadcastXRange(_registeredSyncGroup, this, absMinX, absMaxX);
    }

    /// <summary>
    /// Pans the viewport center by a fraction of the currently visible X/Y spans, clamped within data bounds.
    /// </summary>
    /// <param name="fractionX">Horizontal shift as a fraction of visible width (negative = left, positive = right).</param>
    /// <param name="fractionY">Vertical shift as a fraction of visible height (negative = down, positive = up).</param>
    private void PanByFraction(float fractionX, float fractionY)
    {
        // At 1x zoom there is no off-screen data along that axis to pan toward.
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

    /// <summary>
    /// Multiplies the current (or in-flight animated target) zoom factors by <paramref name="factorX"/> and <paramref name="factorY"/>
    /// around the viewport center, pushes undo history, and optionally auto-fits Y.
    /// </summary>
    /// <param name="factorX">Multiplier applied to X zoom (&gt; 1 zooms in, &lt; 1 zooms out).</param>
    /// <param name="factorY">Multiplier applied to Y zoom.</param>
    /// <param name="animate">Whether to smoothly animate to the new zoom.</param>
    private void ApplyCenteredZoom(float factorX, float factorY, bool animate)
    {
        GetDataBounds(out var dataMin, out var dataMax);
        // Chain rapid button/key presses onto the target zoom if an animation is already running.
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

    /// <summary>
    /// Updates the <see cref="ZoomLevelDisplay"/> DependencyProperty with a formatted zoom string
    /// (showing one number when X/Y zoom match, or <c>"X× · Y×"</c> when zoomed asymmetrically).
    /// </summary>
    private void UpdateZoomDisplayText()
    {
        // Use string interpolation ($"...") to format zoom multipliers to one decimal place.
        string text = MathF.Abs(_zoomX - _zoomY) < 0.05f
            ? $"{_zoomX:0.0}×"
            : $"{_zoomX:0.0}× · {_zoomY:0.0}×";

        // Only update the DependencyProperty when the string actually changed so WPF bindings aren't spammed.
        if (!string.Equals(ZoomLevelDisplay, text, StringComparison.Ordinal))
            SetCurrentValue(ZoomLevelDisplayProperty, text);
    }
    #endregion

    #region Mouse & Keyboard Handlers
    /// <summary>
    /// Zooms the viewport in or out around the current mouse cursor position so the data point
    /// directly under the pointer stays anchored in place.
    /// <para>
    /// Modifier keys: default zooms both X &amp; Y; <c>Ctrl</c> zooms X only; <c>Shift</c> zooms Y only.
    /// </para>
    /// </summary>
    /// <param name="delta">Signed mouse wheel scroll delta (positive = scroll up/zoom in, negative = scroll down/zoom out).</param>
    /// <param name="x">Cursor X coordinate in physical host pixels.</param>
    /// <param name="y">Cursor Y coordinate in physical host pixels.</param>
    /// <param name="ctrl"><c>true</c> if the Ctrl key is held (locks zoom to X axis unless Shift is also held).</param>
    /// <param name="shift"><c>true</c> if the Shift key is held (locks zoom to Y axis unless Ctrl is also held).</param>
    protected virtual void HandleMouseWheelZoom(int delta, int x, int y, bool ctrl, bool shift)
    {
        // Ignore zero-delta wheel events.
        if (delta == 0)
            return;

        GetDataBounds(out var dataMin, out var dataMax);
        Rect plot = GetPlotRect();
        // Normalize cursor position into [0..1] fractions across the plot width (left->right) and height (top->bottom).
        float xFraction = Math.Clamp((float)((x - plot.Left) / Math.Max(1d, plot.Width)), 0f, 1f);
        float yFraction = Math.Clamp((float)((y - plot.Top) / Math.Max(1d, plot.Height)), 0f, 1f);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);

        // Determine zoom step (1.24x per wheel notch) and apply axis-locking modifiers.
        float factor = delta > 0 ? 1.24f : 1f / 1.24f;
        float factorX = shift && !ctrl ? 1f : factor;
        float factorY = ctrl && !shift ? 1f : factor;

        // Compute new zoom factors clamped to [1, MaxZoomLevel] and snap near-1x back to exact 1x.
        float nextZoomX = Math.Clamp(_zoomX * factorX, 1f, MaxZoomLevel);
        float nextZoomY = Math.Clamp(_zoomY * factorY, 1f, MaxZoomLevel);
        if (nextZoomX <= 1.001f) nextZoomX = 1f;
        if (nextZoomY <= 1.001f) nextZoomY = 1f;

        Vector2? nextCenter;
        if (nextZoomX == 1f && nextZoomY == 1f)
        {
            // Back at full 1x view; no custom pan center needed.
            nextCenter = null;
        }
        else
        {
            // Convert cursor fraction to the data coordinate currently under the pointer (anchor).
            float anchorX = viewMin.X + xFraction * (viewMax.X - viewMin.X);
            float anchorY = viewMax.Y - yFraction * (viewMax.Y - viewMin.Y);
            float nextWidth = (dataMax.X - dataMin.X) / nextZoomX;
            float nextHeight = (dataMax.Y - dataMin.Y) / nextZoomY;
            // Shift the new center so the anchor data coordinate remains at the exact same pixel fraction.
            Vector2 desiredCenter = new(
                anchorX + (0.5f - xFraction) * nextWidth,
                anchorY + (yFraction - 0.5f) * nextHeight);
            nextCenter = ClampZoomCenter(desiredCenter, dataMin, dataMax, nextZoomX, nextZoomY);
        }

        SetViewportImmediate(nextZoomX, nextZoomY, nextCenter);
        // Auto-fit Y only when X actually changed (skip if Shift-only Y zoom was requested).
        if (AutoFitYOnZoom && !(shift && !ctrl))
            FitYToVisible();
        UpdateHoverTargets();
    }

    /// <summary>
    /// Handles left mouse button press across all hit-test regions in priority order:
    /// legend item click, minimap scrub, X/Y axis gutter drag zoom, measurement ruler,
    /// box-zoom selection, pinned annotation drop, point click event, and plot panning.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    /// <param name="ctrl">True if Ctrl is held.</param>
    /// <param name="shift">True if Shift is held.</param>
    /// <param name="alt">True if Alt is held.</param>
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

        // Ignore clicks outside the plot area (e.g. top-right corner margins).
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

    /// <summary>
    /// Completes any active left-button drag gesture (minimap scrub, axis drag, measurement,
    /// rubber-band box zoom, or pan) and restores the appropriate cursor.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    private void HandleLeftButtonUp(int x, int y)
    {
        // End minimap scrubbing if active.
        if (_minimapDragging)
        {
            _minimapDragging = false;
            UpdateCursorForPosition(x, y);
            return;
        }

        // End X/Y axis gutter zoom dragging if active.
        if (_axisDragX || _axisDragY)
        {
            _axisDragX = false;
            _axisDragY = false;
            UpdateCursorForPosition(x, y);
            return;
        }

        // End measurement ruler drag (leaving the final measurement visible on screen).
        if (_measureDragging)
        {
            _measureDragging = false;
            UpdateCursorForPosition(x, y);
            return;
        }

        // If dragging a box zoom in BoxZoom mode, apply the selected rectangle zoom.
        if (InteractionMode == ChartInteractionMode.BoxZoom && _boxZoomStart.HasValue)
        {
            CommitBoxZoom(x, y);
            UpdateCursorForPosition(x, y);
            return;
        }

        // Otherwise stop panning and refresh cursor shape.
        _panStart = null;
        UpdateCursorForPosition(x, y);
    }

    /// <summary>
    /// Handles left double-click: solos a legend series, resets X or Y zoom when double-clicking
    /// the corresponding axis gutter, fires <see cref="PointClicked"/> (double-click), or resets the full view.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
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

        // Notify subscribers if a data point was double-clicked, then reset the viewport.
        if (_hoveredHit is ChartPointHit hit)
            PointClicked?.Invoke(this, new ChartPointEventArgs(hit, isDoubleClick: true));

        ResetView();
    }

    /// <summary>
    /// Starts a right-drag rubber-band box-zoom rectangle inside the plot area.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    private void HandleRightButtonDown(int x, int y)
    {
        Rect plot = GetPlotRect();
        // Only start box zoom when the right-press begins inside the plot bounds.
        if (!plot.Contains(new Point(x, y)))
            return;

        _boxZoomStart = new Point(x, y);
        _boxZoomCurrent = _boxZoomStart;
        SetHostCursor(HostCursorKind.Cross);
        _overlayDirty = true;
    }

    /// <summary>
    /// Commits the right-drag rubber-band box-zoom selection on button release.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    private void HandleRightButtonUp(int x, int y)
    {
        CommitBoxZoom(x, y);
        UpdateCursorForPosition(x, y);
    }

    /// <summary>
    /// Starts a delta measurement ruler when the middle mouse button is pressed inside the plot.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    private void HandleMiddleButtonDown(int x, int y)
    {
        Rect plot = GetPlotRect();
        Point pt = new(x, y);
        if (!plot.Contains(pt))
            return;

        StartMeasurement(pt);
        SetHostCursor(HostCursorKind.Cross);
    }

    /// <summary>
    /// Ends active dragging of the middle-button measurement ruler while keeping the measurement visible.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    private void HandleMiddleButtonUp(int x, int y)
    {
        _measureDragging = false;
        UpdateCursorForPosition(x, y);
    }

    /// <summary>
    /// Maps mouse Back (XButton1) and Forward (XButton2) side buttons to Undo Zoom and Redo Zoom.
    /// </summary>
    /// <param name="xButton">1 for mouse Back button, 2 for mouse Forward button.</param>
    private void HandleXButtonDown(int xButton)
    {
        if (xButton == 1) UndoZoom();
        else if (xButton == 2) RedoZoom();
    }

    /// <summary>
    /// Clears hover/crosshair/legend-hover state when the cursor leaves the native chart window.
    /// </summary>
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

    /// <summary>
    /// Handles mouse motion: updates active drag tools (minimap scrub, axis zoom, measurement ruler,
    /// rubber-band box zoom, pan), tests legend hover, updates the cursor, and refreshes crosshair hit-testing.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    private void HandleMouseMove(int x, int y)
    {
        _lastMousePosition = new Point(x, y);
        Rect plot = GetPlotRect();
        bool wasInside = _isMouseInsidePlot;
        _isMouseInsidePlot = plot.Contains(_lastMousePosition);

        // 1. Active minimap scrub drag.
        if (_minimapDragging)
        {
            ApplyMinimapScrub(x);
            return;
        }

        // 2. Active X or Y axis gutter zoom drag.
        if (_axisDragX || _axisDragY)
        {
            ApplyAxisGutterDrag(x, y);
            return;
        }

        // 3. Active delta measurement ruler drag: update end coordinates in data space.
        if (_measureDragging && _activeMeasurement is ChartMeasurement m)
        {
            GetDataBounds(out var dataMin, out var dataMax);
            GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
            Point clamped = new(Math.Clamp(x, plot.Left, plot.Right), Math.Clamp(y, plot.Top, plot.Bottom));
            var (relX, dataY) = _screenPixelMath.PixelToData(clamped, viewMin, viewMax, plot);
            // Create an updated immutable record copy using C#'s "with" expression.
            _activeMeasurement = m with { EndX = _chartXOrigin + relX, EndY = dataY };
            MeasurementChanged?.Invoke(this, _activeMeasurement);
            _overlayDirty = true;
            return;
        }

        // 4. Active rubber-band box-zoom drag: clamp corner inside plot and redraw overlay box.
        if (_boxZoomStart.HasValue)
        {
            _boxZoomCurrent = new Point(
                Math.Clamp(x, plot.Left, plot.Right),
                Math.Clamp(y, plot.Top, plot.Bottom));
            _overlayDirty = true;
            return;
        }

        // 5. Active left-button pan drag: translate pixel deltas into data-space center offsets.
        if (_panStart is Point previous)
        {
            if (_zoomX > 1f || _zoomY > 1f)
            {
                GetDataBounds(out var dataMin, out var dataMax);
                GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
                float deltaX = (float)(x - previous.X);
                float deltaY = (float)(y - previous.Y);

                Vector2 center = GetZoomCenter(dataMin, dataMax);
                // Moving mouse right drags data right, which shifts the view center left (-deltaX).
                if (_zoomX > 1f)
                    center.X -= deltaX * (viewMax.X - viewMin.X) / (float)Math.Max(1d, plot.Width);
                // Screen Y increases downward, so moving mouse down (+deltaY) increases data Y center.
                if (_zoomY > 1f)
                    center.Y += deltaY * (viewMax.Y - viewMin.Y) / (float)Math.Max(1d, plot.Height);

                SetViewportImmediate(_zoomX, _zoomY, ClampZoomCenter(center, dataMin, dataMax, _zoomX, _zoomY));
            }
            _panStart = new Point(x, y);
            return;
        }

        // 6. Idle hover: check if pointer is over a floating legend row.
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

        // 7. Refresh cursor icon, nearest-point hover hits, and crosshair overlay.
        UpdateCursorForPosition(x, y);
        UpdateHoverTargets();
        if (ShowCrosshair && (_isMouseInsidePlot || wasInside))
            _overlayDirty = true;
    }

    /// <summary>
    /// Processes keyboard shortcuts (using Win32 virtual key codes) for panning, zooming, undo/redo,
    /// resetting view, fitting Y, toggling grid/crosshair/legend/measure/FPS overlays, and clearing annotations.
    /// </summary>
    /// <param name="vk">Win32 virtual-key code (<c>VK_*</c>).</param>
    /// <param name="ctrl">True if Ctrl is held.</param>
    /// <param name="shift">True if Shift is held (fine 5% pan step instead of 18%).</param>
    /// <param name="alt">True if Alt is held (Alt+Left/Right triggers Undo/Redo Zoom).</param>
    private void HandleKeyPressed(int vk, bool ctrl, bool shift, bool alt)
    {
        // Win32 virtual key constants used by the switch statement below.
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

        // Hold Shift for fine 5% pan steps; default is 18% per key press.
        float panStep = shift ? 0.05f : 0.18f;

        switch (vk)
        {
            case VK_ESCAPE:
                // Escape cancels box zoom first, then measurement ruler, otherwise resets the whole view.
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
                // Toggle DependencyProperties via SetCurrentValue so existing XAML bindings stay intact.
                SetCurrentValue(ShowGridProperty, !ShowGrid);
                break;

            case VK_C:
                SetCurrentValue(ShowCrosshairProperty, !ShowCrosshair);
                break;

            case VK_L:
                SetCurrentValue(ShowLegendProperty, !ShowLegend);
                break;

            case VK_M:
                // Toggle between Measure mode and Navigate mode.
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
    /// <summary>
    /// Chooses the appropriate mouse cursor shape (Hand over legend, horizontal/vertical resize arrows
    /// over minimap or axis gutters, Crosshair in Measure/BoxZoom mode, or standard Arrow).
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    private void UpdateCursorForPosition(int x, int y)
    {
        Rect plot = GetPlotRect();
        Point pt = new(x, y);

        // Show pointing hand when hovering an interactive legend row.
        if (ShowLegend && _hoveredLegendKey is not null)
        {
            SetHostCursor(HostCursorKind.Hand);
            return;
        }
        // Show horizontal resize arrows over the minimap scrubber bar.
        if (ShowMinimap && GetMinimapRect().Contains(pt))
        {
            SetHostCursor(HostCursorKind.SizeWE);
            return;
        }
        // Show horizontal resize arrows along the bottom X-axis gutter.
        if (y > plot.Bottom && x >= plot.Left && x <= plot.Right)
        {
            SetHostCursor(HostCursorKind.SizeWE);
            return;
        }
        // Show vertical resize arrows along the left Y-axis gutter.
        if (x < plot.Left && y >= plot.Top && y <= plot.Bottom)
        {
            SetHostCursor(HostCursorKind.SizeNS);
            return;
        }
        // Show precision crosshair inside the plot when Measure or BoxZoom tool is active.
        if (plot.Contains(pt) && InteractionMode is ChartInteractionMode.Measure or ChartInteractionMode.BoxZoom)
        {
            SetHostCursor(HostCursorKind.Cross);
            return;
        }
        SetHostCursor(HostCursorKind.Arrow);
    }

    /// <summary>
    /// Finalizes a rubber-band box-zoom drag rectangle, converting the pixel selection into new X/Y
    /// zoom multipliers and center coordinates if the box is at least 8x8 pixels.
    /// </summary>
    /// <param name="x">Release pointer X coordinate in physical pixels.</param>
    /// <param name="y">Release pointer Y coordinate in physical pixels.</param>
    private void CommitBoxZoom(int x, int y)
    {
        // Guard against firing when no box-zoom drag was started.
        if (_boxZoomStart is not Point start)
            return;

        Rect plot = GetPlotRect();
        // Clamp the ending corner inside the plot rectangle and clear active selection state.
        Point end = new(Math.Clamp(x, plot.Left, plot.Right), Math.Clamp(y, plot.Top, plot.Bottom));
        _boxZoomStart = null;
        _boxZoomCurrent = null;

        // Normalize corners so left <= right and top <= bottom regardless of drag direction.
        double leftPx = Math.Min(start.X, end.X);
        double rightPx = Math.Max(start.X, end.X);
        double topPx = Math.Min(start.Y, end.Y);
        double bottomPx = Math.Max(start.Y, end.Y);

        // Require at least an 8x8 pixel drag so accidental tiny clicks do not zoom wildly.
        if (rightPx - leftPx >= 8d && bottomPx - topPx >= 8d && plot.Width > 0 && plot.Height > 0)
        {
            GetDataBounds(out var dataMin, out var dataMax);
            GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);

            // Convert pixel edges into [0..1] fractions across the current plot rectangle.
            float fracLeft = (float)((leftPx - plot.Left) / plot.Width);
            float fracRight = (float)((rightPx - plot.Left) / plot.Width);
            float fracTop = (float)((topPx - plot.Top) / plot.Height);
            float fracBottom = (float)((bottomPx - plot.Top) / plot.Height);

            // Map those fractions into relative data coordinates (note Y is inverted: topPx = viewMax.Y).
            float newMinX = viewMin.X + fracLeft * (viewMax.X - viewMin.X);
            float newMaxX = viewMin.X + fracRight * (viewMax.X - viewMin.X);
            float newMaxY = viewMax.Y - fracTop * (viewMax.Y - viewMin.Y);
            float newMinY = viewMax.Y - fracBottom * (viewMax.Y - viewMin.Y);

            float dataSpanX = Math.Max(1e-6f, dataMax.X - dataMin.X);
            float dataSpanY = Math.Max(1e-6f, dataMax.Y - dataMin.Y);

            // Derive new zoom multipliers as (total data span / selected box span) and clamp.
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
            // Box was too small; just erase the rubber-band rectangle from the overlay.
            _overlayDirty = true;
        }
    }

    /// <summary>
    /// Initializes a new interactive delta measurement ruler anchored at screen point <paramref name="pt"/>.
    /// </summary>
    /// <param name="pt">Starting pixel coordinate inside the plot.</param>
    private void StartMeasurement(Point pt)
    {
        Rect plot = GetPlotRect();
        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        // Convert starting pixel to relative data coordinates, then restore absolute double X.
        var (relX, dataY) = _screenPixelMath.PixelToData(pt, viewMin, viewMax, plot);
        double absX = _chartXOrigin + relX;

        _measureDragging = true;
        _activeMeasurement = new ChartMeasurement(absX, dataY, absX, dataY);
        MeasurementChanged?.Invoke(this, _activeMeasurement);
        _overlayDirty = true;
    }

    /// <summary>
    /// Creates a pinned <see cref="ChartAnnotation"/> at the currently hovered data point (if snapping to one)
    /// or at the raw cursor data coordinate otherwise.
    /// </summary>
    /// <param name="pt">Click pixel coordinate inside the plot.</param>
    private void DropAnnotationAt(Point pt)
    {
        // Prefer snapping the annotation directly onto a nearby hovered data point when available.
        if (_hoveredHit is ChartPointHit hit)
        {
            string yVal = YValueDisplayFormat?.DataToText(hit.Y) ?? hit.Y.ToString("0.##");
            string xVal = XValueDisplayFormat?.DataToText(hit.X) ?? hit.X.ToString("0.##");
            AddAnnotation(new ChartAnnotation(hit.X, hit.Y, $"{hit.SeriesKey}: {yVal}", xVal, hit.SeriesKey, hit.SeriesColor));
            return;
        }

        // Otherwise place the annotation at the exact data coordinate under the mouse pointer.
        Rect plot = GetPlotRect();
        GetDataBounds(out var dataMin, out var dataMax);
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        var (relX, dataY) = _screenPixelMath.PixelToData(pt, viewMin, viewMax, plot);
        double absX = _chartXOrigin + relX;
        string yText = YValueDisplayFormat?.DataToText(dataY) ?? dataY.ToString("0.##");
        string xText = XValueDisplayFormat?.DataToText(absX) ?? absX.ToString("0.##");
        AddAnnotation(new ChartAnnotation(absX, dataY, yText, xText));
    }

    /// <summary>
    /// Applies exponential zoom scaling when dragging along the X-axis or Y-axis gutter.
    /// </summary>
    /// <param name="x">Current pointer X coordinate in physical pixels.</param>
    /// <param name="y">Current pointer Y coordinate in physical pixels.</param>
    private void ApplyAxisGutterDrag(int x, int y)
    {
        GetDataBounds(out var dataMin, out var dataMax);
        Vector2 center = GetZoomCenter(dataMin, dataMax);

        // Dragging right along the bottom gutter zooms X in; dragging left zooms X out.
        if (_axisDragX)
        {
            float dx = (float)(x - _axisDragStart.X);
            float scale = MathF.Exp(dx * 0.008f);
            float nextZoomX = Math.Clamp(_zoomX * scale, 1f, MaxZoomLevel);
            if (nextZoomX <= 1.001f) nextZoomX = 1f;
            SetViewportImmediate(nextZoomX, _zoomY, nextZoomX == 1f && _zoomY == 1f ? null : ClampZoomCenter(center, dataMin, dataMax, nextZoomX, _zoomY));
        }
        // Dragging up along the left gutter zooms Y in; dragging down zooms Y out.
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

    /// <summary>
    /// Recenters the zoomed horizontal viewport to match the user's scrub position inside the top minimap bar.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    private void ApplyMinimapScrub(int x)
    {
        // Minimap scrubbing only moves the window when zoomed in horizontally.
        if (_zoomX <= 1f)
            return;

        Rect mm = GetMinimapRect();
        float frac = Math.Clamp((float)((x - mm.Left) / Math.Max(1d, mm.Width)), 0f, 1f);
        GetDataBounds(out var dataMin, out var dataMax);
        Vector2 center = GetZoomCenter(dataMin, dataMax);
        center.X = dataMin.X + frac * (dataMax.X - dataMin.X);
        SetViewportImmediate(_zoomX, _zoomY, ClampZoomCenter(center, dataMin, dataMax, _zoomX, _zoomY));
    }

    /// <summary>
    /// Returns the series key of the floating legend row under (<paramref name="x"/>, <paramref name="y"/>),
    /// or <c>null</c> if the pointer is not over any legend item.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    /// <returns>The hit legend series key, or <c>null</c>.</returns>
    private string? HitTestLegend(int x, int y)
    {
        // Check each cached legend row rectangle computed during the last overlay draw.
        for (int i = 0; i < _legendHitRects.Count; i++)
        {
            var (key, rect) = _legendHitRects[i];
            if (x >= rect.Left && x <= rect.Right && y >= rect.Top && y <= rect.Bottom)
                return key;
        }
        return null;
    }

    /// <summary>
    /// Handles a single click on a floating legend item: toggles that series' visibility,
    /// or solos it if <paramref name="ctrl"/> is held.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    /// <param name="ctrl"><c>true</c> if Ctrl is held (triggers solo behavior).</param>
    /// <returns><c>true</c> if a legend row consumed the click; otherwise <c>false</c>.</returns>
    private bool TryHandleLegendClick(int x, int y, bool ctrl)
    {
        string? key = HitTestLegend(x, y);
        if (key is null)
            return false;

        if (ctrl)
            return TrySoloLegendSeries(x, y);

        // HashSet.Remove returns false when absent, so add it to hide; otherwise removing unhides it.
        if (!_interactiveHiddenSeries.Remove(key))
            _interactiveHiddenSeries.Add(key);

        _sceneDirty = true;
        _overlayDirty = true;
        return true;
    }

    /// <summary>
    /// Solos the clicked/double-clicked legend series (hiding all other series), or un-solos
    /// to show all series again if it was already the sole visible series.
    /// </summary>
    /// <param name="x">Pointer X coordinate in physical pixels.</param>
    /// <param name="y">Pointer Y coordinate in physical pixels.</param>
    /// <returns><c>true</c> if a legend row was hit and toggled; otherwise <c>false</c>.</returns>
    private bool TrySoloLegendSeries(int x, int y)
    {
        string? key = HitTestLegend(x, y);
        if (key is null)
            return false;

        // Detect whether every series except this one is already hidden.
        bool alreadySoloed = _interactiveHiddenSeries.Count == Math.Max(0, _seriesDrawOrder.Count - 1)
            && !_interactiveHiddenSeries.Contains(key);

        _interactiveHiddenSeries.Clear();
        // If not already soloed, hide every other series in _seriesDrawOrder.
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

    /// <summary>
    /// Finds the nearest data point to the cursor within a 14-pixel snap radius across all visible series,
    /// as well as all series points along the vertical crosshair slice (within 48 pixels horizontally),
    /// and raises <see cref="PointHovered"/> whenever the nearest hovered point changes.
    /// </summary>
    private void UpdateHoverTargets()
    {
        ChartPointHit? previousHit = _hoveredHit;
        ChartPointHit? nextHit = null;
        _activeSliceHits.Clear();

        // Only hit-test when the pointer is inside the plot area and at least one series exists.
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
                    // Convert cursor X pixel into relative data X for binary-search lookup.
                    float targetRelX = (float)(viewMin.X + ((mouseX - plot.Left) / plot.Width) * spanX);
                    double scaleX = plot.Width / spanX;
                    double scaleY = plot.Height / spanY;

                    // Snap radius in pixels; compare squared distances (d2) to avoid sqrt inside inner loops.
                    const double radiusPx = 14d;
                    double bestDistSq = radiusPx * radiusPx;

                    for (int s = 0; s < _seriesDrawOrder.Count; s++)
                    {
                        string key = _seriesDrawOrder[s];
                        if (IsSeriesHidden(key) || !_seriesGpuData.TryGetValue(key, out var gpu) || gpu.Count == 0)
                            continue;

                        // Use the series' explicit color if available, or fall back to the theme palette color.
                        Vector4 seriesColor = gpu.BoundSeries?.Color ?? RenderResource.Instance.GetSeriesVectorColor(s);

                        if (gpu.IsSortedByX)
                        {
                            // O(log N) lookup per series - instant even at 500,000+ points!
                            int nearestIdx = ScreenPixelMath.FindNearestIndexSorted(gpu.RawRelativeX, gpu.Count, targetRelX);
                            if (nearestIdx >= 0)
                            {
                                // Project the candidate data point back to screen pixels to measure Euclidean distance.
                                double px = (gpu.RawRelativeX[nearestIdx] - viewMin.X) * scaleX + plot.Left;
                                double py = plot.Bottom - (gpu.RawY[nearestIdx] - viewMin.Y) * scaleY;
                                double dx = px - mouseX;
                                double dy = py - mouseY;
                                double d2 = dx * dx + dy * dy;

                                var sliceHit = new ChartPointHit(key, nearestIdx, gpu.RawAbsX[nearestIdx], gpu.RawY[nearestIdx], seriesColor, Math.Sqrt(d2));
                                // Collect into multi-series vertical slice hits if horizontally within 48 px of the cursor.
                                if (Math.Abs(dx) <= 48d)
                                    _activeSliceHits.Add(sliceHit);

                                // Track the single closest point within the 14 px snap circle.
                                if (d2 <= bestDistSq)
                                {
                                    bestDistSq = d2;
                                    nextHit = sliceHit;
                                }
                            }
                        }
                        else
                        {
                            // Bounded scan for unsorted scatter datasets (caps loop at ~20,000 samples for responsiveness).
                            int step = Math.Max(1, gpu.Count / 20_000);
                            for (int i = 0; i < gpu.Count; i += step)
                            {
                                double px = (gpu.RawRelativeX[i] - viewMin.X) * scaleX + plot.Left;
                                double dx = px - mouseX;
                                // Early horizontal reject before computing Y projection.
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

                    // Sort multi-series slice hits so the closest series appears first in tooltips.
                    if (_activeSliceHits.Count > 1)
                        _activeSliceHits.Sort((a, b) => a.DistancePixels.CompareTo(b.DistancePixels));
                }
            }
        }

        // Update cached hovered hit and notify subscribers + repaint overlay only when the hit actually changed.
        _hoveredHit = nextHit;
        if (!Nullable.Equals(previousHit, nextHit))
        {
            PointHovered?.Invoke(this, nextHit);
            _overlayDirty = true;
        }
    }
    #endregion
}

