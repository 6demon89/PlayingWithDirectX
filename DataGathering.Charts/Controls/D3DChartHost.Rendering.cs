using DataGathering.Charts.Models;
using DataGathering.Charts.Rendering;
using DataGathering.Charts.Themes;
using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Threading;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using Rect = System.Windows.Rect;
using InputElementDescription = Vortice.Direct3D11.InputElementDescription;
using FillMode = Vortice.Direct3D11.FillMode;
using Blend = Vortice.Direct3D11.Blend;
using BlendOperation = Vortice.Direct3D11.BlendOperation;
using BlendDescription = Vortice.Direct3D11.BlendDescription;

namespace DataGathering.Charts.Controls;

public partial class D3DChartHost
{
    private ID3D11VertexShader? _gridVertexShader;
    private ID3D11PixelShader? _colorPixelShader;

    private ID3D11VertexShader? _lineThinVertexShader;
    private ID3D11VertexShader? _lineThickVertexShader;
    private ID3D11VertexShader? _stepLineVertexShader;
    private ID3D11VertexShader? _stemVertexShader;
    private ID3D11VertexShader? _splineVertexShader;
    private ID3D11PixelShader? _lineThickPixelShader;

    private ID3D11VertexShader? _areaVertexShader;
    private ID3D11VertexShader? _stepAreaVertexShader;
    private ID3D11VertexShader? _rangeBandVertexShader;
    private ID3D11PixelShader? _areaPixelShader;

    private ID3D11VertexShader? _scatterVertexShader;
    private ID3D11PixelShader? _scatterPixelShader;

    private ID3D11VertexShader? _barVertexShader;
    private ID3D11PixelShader? _barPixelShader;

    private ID3D11Texture2D? _backBufferTexture;
    private ID3D11Texture2D? _cachedSceneTexture;
    private ID3D11RenderTargetView? _cachedSceneRtv;
    private ID2D1Bitmap1? _d2dTargetBitmap;
    private ID2D1StrokeStyle? _dashedStrokeStyle;

    private readonly Dictionary<BrushesEnum, ID2D1SolidColorBrush> _brushesCache = new();
    private ID2D1SolidColorBrush[]? _seriesBrushes;
    private ID2D1SolidColorBrush? _scratchBrush;
    private long _lastRecoveryAttemptTicks;
    private long _lastSharedMemRetryTicks;
    private bool _deviceLost;

    private void InitializeD3D(nint hwnd)
    {
        InitializeD3DCore(hwnd);
        CreateBackbufferResources();
        try
        {
            CreatePipeline();
        }
        catch (Exception e)
        {
            Debug.WriteLine("Error creating chart D3D11 pipeline: " + e.Message);
        }
    }

    protected virtual void CreatePipeline()
    {
        if (_device is null)
            return;

        byte[] gridVsBytes = ShaderLibrary.GetBytecode("Grid.hlsl", "VSGrid", "vs_5_0");
        byte[] colorPsBytes = ShaderLibrary.GetBytecode("Grid.hlsl", "PSColor", "ps_5_0");

        _gridVertexShader = _device.CreateVertexShader(gridVsBytes);
        _colorPixelShader = _device.CreatePixelShader(colorPsBytes);
        _vertexShader = _gridVertexShader;
        _pixelShader = _colorPixelShader;

        _lineThinVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSLineThin", "vs_5_0"));
        _lineThickVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSLineThick", "vs_5_0"));
        _stepLineVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSStepLine", "vs_5_0"));
        _stemVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSStem", "vs_5_0"));
        _splineVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSSpline", "vs_5_0"));
        _lineThickPixelShader = _device.CreatePixelShader(ShaderLibrary.GetBytecode("Lines.hlsl", "PSLineThick", "ps_5_0"));

        _areaVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Area.hlsl", "VSArea", "vs_5_0"));
        _stepAreaVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Area.hlsl", "VSStepArea", "vs_5_0"));
        _rangeBandVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Area.hlsl", "VSRangeBand", "vs_5_0"));
        _areaPixelShader = _device.CreatePixelShader(ShaderLibrary.GetBytecode("Area.hlsl", "PSArea", "ps_5_0"));

        _scatterVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Scatter.hlsl", "VSScatter", "vs_5_0"));
        _scatterPixelShader = _device.CreatePixelShader(ShaderLibrary.GetBytecode("Scatter.hlsl", "PSScatter", "ps_5_0"));

        _barVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Bar.hlsl", "VSBar", "vs_5_0"));
        _barPixelShader = _device.CreatePixelShader(ShaderLibrary.GetBytecode("Bar.hlsl", "PSBar", "ps_5_0"));

        var elems = new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0)
        };
        _inputLayout = _device.CreateInputLayout(elems, gridVsBytes);

        _constBuffer = _device.CreateBuffer(new BufferDescription(
            ChartConstantBuffer.SizeInBytes,
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
        _singleConstBuffer[0] = _constBuffer;

        var rsDesc = RasterizerDescription.CullNone;
        rsDesc.FillMode = FillMode.Solid;
        rsDesc.ScissorEnable = true;
        rsDesc.MultisampleEnable = false;
        rsDesc.AntialiasedLineEnable = true;
        _rasterizerState = _device.CreateRasterizerState(rsDesc);

        var renderTarget = new RenderTargetBlendDescription
        {
            BlendEnable = true,
            SourceBlend = Blend.SourceAlpha,
            DestinationBlend = Blend.InverseSourceAlpha,
            BlendOperation = BlendOperation.Add,
            SourceBlendAlpha = Blend.One,
            DestinationBlendAlpha = Blend.InverseSourceAlpha,
            BlendOperationAlpha = BlendOperation.Add,
            RenderTargetWriteMask = ColorWriteEnable.All
        };
        var blendDesc = new BlendDescription { IndependentBlendEnable = false };
        blendDesc.RenderTarget[0] = renderTarget;
        _blend = _device.CreateBlendState(blendDesc);

        if (_d2dFactory is not null)
        {
            var strokeProps = new StrokeStyleProperties
            {
                DashStyle = DashStyle.Custom,
                DashCap = CapStyle.Flat,
                StartCap = CapStyle.Flat,
                EndCap = CapStyle.Flat
            };
            _dashedStrokeStyle = _d2dFactory.CreateStrokeStyle(strokeProps, [4f, 4f]);
        }
    }

    private void CreateTextResources()
    {
        if (_dwriteFactory is null || _d2dFactory is null)
            return;

        _labelFormat?.Dispose();
        _yLabelFormat?.Dispose();
        _tooltipLabelFormat?.Dispose();
        _smallFormat?.Dispose();

        _d2dFactory.GetDesktopDpi(out float dpiX, out _);
        float scaleFactor = dpiX / 96f;

        _labelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", 11.5f * scaleFactor);
        _labelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
        _labelFormat.ParagraphAlignment = ParagraphAlignment.Near;
        _labelFormat.WordWrapping = WordWrapping.NoWrap;

        _yLabelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", 11.5f * scaleFactor);
        _yLabelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Trailing;
        _yLabelFormat.ParagraphAlignment = ParagraphAlignment.Center;
        _yLabelFormat.WordWrapping = WordWrapping.NoWrap;

        _tooltipLabelFormat = _dwriteFactory.CreateTextFormat(
            "Segoe UI",
            Vortice.DirectWrite.FontWeight.SemiBold,
            Vortice.DirectWrite.FontStyle.Normal,
            Vortice.DirectWrite.FontStretch.Normal,
            11.5f * scaleFactor);

        _smallFormat = _dwriteFactory.CreateTextFormat(
            "Consolas",
            Vortice.DirectWrite.FontWeight.SemiBold,
            Vortice.DirectWrite.FontStyle.Normal,
            Vortice.DirectWrite.FontStretch.Normal,
            10.5f * scaleFactor);
        _smallFormat.WordWrapping = WordWrapping.NoWrap;
    }

    private void ReleaseBackbufferResources()
    {
        if (_d2dContext is not null)
            _d2dContext.Target = null;
        _d2dTargetBitmap?.Dispose();
        _d2dTargetBitmap = null;

        _cachedSceneRtv?.Dispose();
        _cachedSceneRtv = null;

        _cachedSceneTexture?.Dispose();
        _cachedSceneTexture = null;

        _renderTargetView?.Dispose();
        _renderTargetView = null;

        _backBufferTexture?.Dispose();
        _backBufferTexture = null;
    }

    private void CreateBackbufferResources()
    {
        ReleaseBackbufferResources();

        if (_d2dFactory is null || _swapChain is null || _device is null || _context is null)
            return;

        _backBufferTexture = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        var bbDesc = _backBufferTexture.Description;
        _renderTargetView = _device.CreateRenderTargetView(_backBufferTexture);
        _backbufferWidth = (int)bbDesc.Width;
        _backbufferHeight = (int)bbDesc.Height;

        var sceneDesc = new Texture2DDescription
        {
            Width = bbDesc.Width,
            Height = bbDesc.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = bbDesc.Format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None
        };
        _cachedSceneTexture = _device.CreateTexture2D(sceneDesc);
        _cachedSceneRtv = _device.CreateRenderTargetView(_cachedSceneTexture);

        if (_d2dContext is not null)
        {
            using var surface = _backBufferTexture.QueryInterface<IDXGISurface>();
            _d2dTargetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(surface, TargetBitmapProperties);
        }

        _singleViewport[0] = new Vortice.Mathematics.Viewport(0, 0, _backbufferWidth, _backbufferHeight, 0, 1);
        _context.RSSetViewports(_singleViewport);
        CreateTextResources();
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

        int width = 1, height = 1;
        if (GetClientRect(_hwndHost, out var rc))
        {
            if (rc.Right - rc.Left <= 0 || rc.Bottom - rc.Top <= 0)
                return; // Minimized/collapsed; defer resize until restored
            width = Math.Max(1, rc.Right - rc.Left);
            height = Math.Max(1, rc.Bottom - rc.Top);
        }

        if (width == _backbufferWidth && height == _backbufferHeight)
            return;

        try
        {
            _context.ClearState();
            ReleaseBackbufferResources();
            _context.Flush();

            _swapChain.ResizeBuffers(0, (uint)width, (uint)height, Format.Unknown, SwapChainFlags.None);
            CreateBackbufferResources();

            _gridDirty = true;
            _sceneDirty = true;
            _overlayDirty = true;
        }
        catch (Exception ex) when (IsDeviceLostException(ex))
        {
            HandleDeviceLost();
        }
        catch (Exception ex)
        {
            Debug.WriteLine("ResizeSwapChain error: " + ex.Message);
        }
    }

    private void UploadGridToVb()
    {
        if (_device is null || _context is null)
            return;

        Rect plot = GetPlotRect();
        float L = (float)plot.Left;
        float T = (float)plot.Top;
        float R = (float)plot.Right;
        float B = (float)plot.Bottom;

        if (R <= L || B <= T)
        {
            _gridVisualBuffer?.Dispose();
            _gridVisualBuffer = null;
            return;
        }

        int n = Math.Max(1, _gridLines);
        int lines = (n + 1) * 2;
        int verts = lines * 2;
        int sizeBytes = verts * VertexStrideBytes;

        if (_gridVisualBuffer is null || _gridVisualBuffer.Description.ByteWidth < sizeBytes)
        {
            _gridVisualBuffer?.Dispose();
            _gridVisualBuffer = _device.CreateBuffer(new BufferDescription(
                (uint)sizeBytes,
                BindFlags.VertexBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write));
        }

        var box = _context.Map(_gridVisualBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            float* v = (float*)box.DataPointer;
            for (int i = 0; i <= n; i++)
            {
                float x = L + i * (R - L) / n;
                *v++ = x; *v++ = T;
                *v++ = x; *v++ = B;
            }
            for (int i = 0; i <= n; i++)
            {
                float y = T + i * (B - T) / n;
                *v++ = L; *v++ = y;
                *v++ = R; *v++ = y;
            }
        }
        _context.Unmap(_gridVisualBuffer, 0);
    }

    private void WriteConstantBuffer(in ChartConstantBuffer cb)
    {
        if (_constBuffer is null || _context is null)
            return;

        var map = _context.Map(_constBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            *(ChartConstantBuffer*)map.DataPointer = cb;
        }
        _context.Unmap(_constBuffer, 0);
    }

    private void HandleDeviceLost()
    {
        _deviceLost = true;
        _lastRecoveryAttemptTicks = Stopwatch.GetTimestamp();
        Cleanup();
        AttachRenderLoop(); // Keep polling CompositionTarget.Rendering to auto-recover
    }

    private bool TryRecoverDevice()
    {
        if (_hwndHost == nint.Zero)
            return false;

        double elapsedMs = (Stopwatch.GetTimestamp() - _lastRecoveryAttemptTicks) * 1000.0 / Stopwatch.Frequency;
        if (elapsedMs < 250.0)
            return false;

        _lastRecoveryAttemptTicks = Stopwatch.GetTimestamp();
        try
        {
            InitializeD3D(_hwndHost);
            ResizeSwapChain();
            _deviceLost = false;
            _chartDataNeedsFullUpload = true;
            _hasCachedBounds = false;
            _chartDirty = true;
            _gridDirty = true;
            _sceneDirty = true;
            _overlayDirty = true;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("GPU device recovery attempt failed (will retry): " + ex.Message);
            Cleanup();
            AttachRenderLoop();
            return false;
        }
    }

    protected virtual void RenderFrame()
    {
        if (IsHostMinimizedOrHidden())
            return;

        if (_deviceLost)
        {
            if (!TryRecoverDevice())
                return;
        }

        if (_swapChain is null || _renderTargetView is null || _context is null
            || _backBufferTexture is null || _cachedSceneTexture is null || _cachedSceneRtv is null)
            return;

        PollSharedMemory();

        if (_isAnimatingViewport)
            StepViewportAnimation();

        bool needsSceneRedraw = _chartDirty || _gridDirty || _sceneDirty;
        if (!_ignoreDirty && !needsSceneRedraw && !_overlayDirty)
            return;

        long frameStartTicks = _frameTimer.ElapsedTicks;

        try
        {
            EnsureGpuBuffers();
            GetDataBounds(out var min, out var max);

            if (needsSceneRedraw || _ignoreDirty)
            {
                RenderSceneToCache(min, max);
                _sceneDirty = false;
            }

            // Ultra-fast VRAM-to-VRAM copy of cached GPU chart scene
            _context.CopyResource(_backBufferTexture, _cachedSceneTexture);

            if (_d2dContext is not null && _d2dTargetBitmap is not null)
            {
                _d2dContext.Target = _d2dTargetBitmap;
                _d2dContext.BeginDraw();

                GetViewBounds(min, max, out var viewMin, out var viewMax);
                RenderOverlayWithLabels(min, max, viewMin, viewMax);
                RenderReferenceLines(viewMin, viewMax);
                RenderAnnotations(viewMin, viewMax);

                if (ShowMinimap)
                    RenderMinimap(min, max, viewMin, viewMax);

                if (ShowCrosshair && _isMouseInsidePlot && !_boxZoomStart.HasValue && !_measureDragging)
                    RenderCrosshairAndTooltip(viewMin, viewMax);

                if (_activeMeasurement is ChartMeasurement m)
                    RenderMeasurementOverlay(viewMin, viewMax, m);

                if (_boxZoomStart is Point boxStart && _boxZoomCurrent is Point boxEnd)
                    RenderBoxZoomSelection(boxStart, boxEnd);

                if (ShowLegend)
                    RenderLegend(GetPlotRect());

                if (ShowPerformanceOverlay)
                    RenderPerformanceHud();

                var endDrawResult = _d2dContext.EndDraw();
                _d2dContext.Target = null;
                if (endDrawResult.Failure)
                    endDrawResult.CheckError();
            }

            // Present immediately since CompositionTarget.Rendering is already VSync-paced by DWM
            var presentResult = _swapChain.Present(0, PresentFlags.None);
            if (presentResult.Failure)
                presentResult.CheckError();

            _overlayDirty = false;
        }
        catch (Exception ex) when (IsDeviceLostException(ex))
        {
            HandleDeviceLost();
            return;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Chart RenderFrame error: " + ex.Message);
            return;
        }

        long frameElapsedTicks = _frameTimer.ElapsedTicks - frameStartTicks;
        LastFrameTimeMs = frameElapsedTicks * 1000.0 / Stopwatch.Frequency;
        _fpsFrameCount++;
        if (_fpsWindowTimer.ElapsedMilliseconds >= 400)
        {
            CurrentFps = _fpsFrameCount * 1000.0 / Math.Max(1.0, _fpsWindowTimer.Elapsed.TotalMilliseconds);
            _fpsFrameCount = 0;
            _fpsWindowTimer.Restart();
            if (ShowPerformanceOverlay)
                _overlayDirty = true;
        }
    }

    private void PollSharedMemory()
    {
        string? memName = SharedMemoryName;
        if (string.IsNullOrWhiteSpace(memName))
            return;

        if (_sharedChartDataReader is null)
        {
            double sinceRetryMs = (Stopwatch.GetTimestamp() - _lastSharedMemRetryTicks) * 1000.0 / Stopwatch.Frequency;
            if (sinceRetryMs < 500.0)
                return;
            _lastSharedMemRetryTicks = Stopwatch.GetTimestamp();
            AttachSharedMemory();
            if (_sharedChartDataReader is null)
                return;
        }

        ChartItem[] items;
        try
        {
            if (!_sharedChartDataReader.TryReadSnapshot(out items, mutexTimeoutMs: 4))
                return;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Shared chart memory read failed (will auto-reattach): {ex.Message}");
            _sharedChartDataReader.Dispose();
            _sharedChartDataReader = null;
            _lastSharedMemRetryTicks = Stopwatch.GetTimestamp();
            return;
        }

        if (ChartItemCollection is null)
        {
            var batch = new BatchObservableCollection<ChartItem>();
            batch.ReplaceAll(items);
            ChartItemCollection = batch;
        }
        else if (ChartItemCollection is BatchObservableCollection<ChartItem> batch)
        {
            batch.ReplaceAll(items);
        }
        else
        {
            ChartItemCollection.Clear();
            foreach (var item in items)
                ChartItemCollection.Add(item);
        }
    }

    private void RenderSceneToCache(Vector2 dataMin, Vector2 dataMax)
    {
        if (_context is null || _cachedSceneRtv is null || _constBuffer is null)
            return;

        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        Rect plot = GetPlotRect();

        _context.OMSetRenderTargets(_cachedSceneRtv);
        Vector4 clear = RenderResource.Instance.ClearColor;
        _context.ClearRenderTargetView(_cachedSceneRtv, new Color4(clear.X, clear.Y, clear.Z, clear.W));

        _context.RSSetState(_rasterizerState);
        _context.OMSetBlendState(_blend);
        _context.RSSetViewports(_singleViewport);

        var cb = new ChartConstantBuffer
        {
            DataMin = viewMin,
            DataMax = viewMax,
            ChartRectPx = new Vector4((float)plot.Left, (float)plot.Top, (float)plot.Width, (float)plot.Height),
            TargetSize = new Vector2(_backbufferWidth, _backbufferHeight),
            LineThickness = LineThickness,
            MarkerSize = MarkerSize,
            PrimaryColor = RenderResource.Instance.GetSeriesVectorColor(0),
            SecondaryColor = RenderResource.Instance.GridColor,
            FillOpacity = Math.Clamp(FillOpacity, 0.02f, 1f),
            BaselineY = BaselineY ?? viewMin.Y
        };

        if (ShowGrid && _gridVisualBuffer is not null)
        {
            WriteConstantBuffer(in cb);
            _singleScissorRect[0] = new RawRect(0, 0, _backbufferWidth, _backbufferHeight);
            _context.RSSetScissorRects(_singleScissorRect);

            _context.IASetInputLayout(_inputLayout);
            _singleVertexBuffer[0] = _gridVisualBuffer;
            _context.IASetVertexBuffers(0, _singleVertexBuffer, _singleStride, _singleOffset);
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineList);
            _context.VSSetShader(_gridVertexShader);
            _context.PSSetShader(_colorPixelShader);
            _context.VSSetConstantBuffers(0, _singleConstBuffer);
            _context.PSSetConstantBuffers(0, _singleConstBuffer);

            int gridLineCount = (Math.Max(1, _gridLines) + 1) * 2;
            _context.Draw((uint)(gridLineCount * 2), 0);
        }

        int clipLeft = Math.Clamp((int)Math.Floor(plot.Left), 0, _backbufferWidth);
        int clipTop = Math.Clamp((int)Math.Floor(plot.Top), 0, _backbufferHeight);
        int clipRight = Math.Clamp((int)Math.Ceiling(plot.Right), clipLeft, _backbufferWidth);
        int clipBottom = Math.Clamp((int)Math.Ceiling(plot.Bottom), clipTop, _backbufferHeight);

        int totalRenderedPoints = 0;
        if (clipRight > clipLeft && clipBottom > clipTop)
        {
            _singleScissorRect[0] = new RawRect(clipLeft, clipTop, clipRight, clipBottom);
            _context.RSSetScissorRects(_singleScissorRect);
            totalRenderedPoints = DrawAllSeries(ref cb, viewMin, viewMax, plot);
        }

        LastRenderedPointCount = totalRenderedPoints;
    }

    private int DrawAllSeries(ref ChartConstantBuffer cb, Vector2 viewMin, Vector2 viewMax, Rect plot)
    {
        if (_context is null)
            return 0;

        // Count visible bar series for grouped multi-series bar offset calculation
        int visibleBarSeriesCount = 0;
        for (int i = 0; i < _seriesDrawOrder.Count; i++)
        {
            string key = _seriesDrawOrder[i];
            if (IsSeriesHidden(key) || !_seriesGpuData.TryGetValue(key, out var s) || s.Count == 0)
                continue;
            ChartSeriesType st = s.BoundSeries?.ChartType ?? ChartType;
            if (st == ChartSeriesType.Bar)
                visibleBarSeriesCount++;
        }

        // Vertex pulling needs NO vertex buffer or input layout
        _context.IASetInputLayout(null);
        _context.VSSetConstantBuffers(0, _singleConstBuffer);
        _context.PSSetConstantBuffers(0, _singleConstBuffer);

        int barSeriesOrdinal = 0;
        int totalPointsDrawn = 0;
        float defaultBaseline = BaselineY ?? (viewMin.Y <= 0f && viewMax.Y >= 0f ? 0f : viewMin.Y);

        for (int colorIndex = 0; colorIndex < _seriesDrawOrder.Count; colorIndex++)
        {
            string key = _seriesDrawOrder[colorIndex];
            if (IsSeriesHidden(key))
                continue;

            if (!_seriesGpuData.TryGetValue(key, out var series) || series.Count == 0)
                continue;

            series.SelectVisibleRange(viewMin.X, viewMax.X, out int startVertex, out int count);
            if (count <= 0)
                continue;

            totalPointsDrawn += count;

            ChartSeries? bound = series.BoundSeries;
            ChartSeriesType seriesType = bound?.ChartType ?? ChartType;
            Vector4 color = bound?.Color ?? RenderResource.Instance.GetSeriesVectorColor(colorIndex);
            float thickness = bound?.LineThickness ?? LineThickness;
            LineStyle lineStyle = bound?.LineStyle ?? LineStyle;
            MarkerShape markerShape = bound?.MarkerShape ?? MarkerShape;
            float markerSize = bound?.MarkerSize ?? MarkerSize;
            float fillOpacity = bound?.FillOpacity ?? FillOpacity;

            // Highlight hovered legend series subtly
            if (_hoveredLegendKey is not null && !string.Equals(_hoveredLegendKey, key, StringComparison.Ordinal))
                color.W *= 0.25f;

            cb.PrimaryColor = color;
            cb.LineThickness = thickness;
            cb.MarkerSize = markerSize;
            cb.StartIndex = (uint)startVertex;
            cb.PointCount = (uint)count;
            cb.FillOpacity = Math.Clamp(fillOpacity, 0.02f, 1f);
            cb.BaselineY = defaultBaseline;

            _singleSrv[0] = series.PointsSrv;
            _context.VSSetShaderResources(0, _singleSrv);

            switch (seriesType)
            {
                case ChartSeriesType.Line:
                    DrawLineSeries(ref cb, count, thickness, lineStyle);
                    if ((bound?.ShowMarkers == true && count <= 25_000) || count == 1)
                        DrawScatterPass(ref cb, count, markerShape);
                    break;

                case ChartSeriesType.Area:
                    if (count >= 2)
                    {
                        WriteConstantBuffer(in cb);
                        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
                        _context.VSSetShader(_areaVertexShader);
                        _context.PSSetShader(_areaPixelShader);
                        _context.DrawInstanced(4, (uint)(count - 1), 0, 0);
                        DrawLineSeries(ref cb, count, thickness, lineStyle);
                    }
                    else if (count == 1)
                    {
                        DrawScatterPass(ref cb, count, markerShape);
                    }
                    break;

                case ChartSeriesType.StepLine:
                    if (count >= 2)
                    {
                        cb.StyleFlags = ((uint)lineStyle) << 8;
                        WriteConstantBuffer(in cb);
                        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
                        _context.VSSetShader(_stepLineVertexShader);
                        _context.PSSetShader(_lineThickPixelShader);
                        _context.DrawInstanced(4, (uint)((count - 1) * 2), 0, 0);
                    }
                    else if (count == 1)
                    {
                        DrawScatterPass(ref cb, count, markerShape);
                    }
                    break;

                case ChartSeriesType.StepArea:
                    if (count >= 2)
                    {
                        WriteConstantBuffer(in cb);
                        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
                        _context.VSSetShader(_stepAreaVertexShader);
                        _context.PSSetShader(_areaPixelShader);
                        _context.DrawInstanced(4, (uint)(count - 1), 0, 0);

                        cb.StyleFlags = ((uint)lineStyle) << 8;
                        WriteConstantBuffer(in cb);
                        _context.VSSetShader(_stepLineVertexShader);
                        _context.PSSetShader(_lineThickPixelShader);
                        _context.DrawInstanced(4, (uint)((count - 1) * 2), 0, 0);
                    }
                    else if (count == 1)
                    {
                        DrawScatterPass(ref cb, count, markerShape);
                    }
                    break;

                case ChartSeriesType.Scatter:
                    DrawScatterPass(ref cb, count, markerShape);
                    break;

                case ChartSeriesType.Bar:
                    DrawBarPass(ref cb, count, plot, visibleBarSeriesCount, barSeriesOrdinal++);
                    break;

                case ChartSeriesType.Stem:
                    cb.StyleFlags = 0u;
                    WriteConstantBuffer(in cb);
                    _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
                    _context.VSSetShader(_stemVertexShader);
                    _context.PSSetShader(_lineThickPixelShader);
                    _context.DrawInstanced(4, (uint)count, 0, 0);
                    DrawScatterPass(ref cb, count, markerShape);
                    break;

                case ChartSeriesType.Spline:
                    if (count >= 2)
                    {
                        // Adaptive GPU subdivisions keep 500k+ points locked at 60 FPS with zero aggregation
                        uint subs = count <= 25_000 ? 8u
                            : count <= 80_000 ? 4u
                            : count <= 200_000 ? 2u
                            : 1u;
                        cb.StyleFlags = subs | (((uint)lineStyle) << 8);
                        WriteConstantBuffer(in cb);
                        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
                        _context.VSSetShader(_splineVertexShader);
                        _context.PSSetShader(_lineThickPixelShader);
                        _context.DrawInstanced(4, (uint)(count - 1) * subs, 0, 0);
                    }
                    else if (count == 1)
                    {
                        DrawScatterPass(ref cb, count, markerShape);
                    }
                    break;

                case ChartSeriesType.RangeBand:
                    if (count >= 2)
                    {
                        if (series.LowValuesSrv is not null)
                        {
                            _dualSrvs[0] = series.PointsSrv;
                            _dualSrvs[1] = series.LowValuesSrv;
                            _context.VSSetShaderResources(0, _dualSrvs);
                            WriteConstantBuffer(in cb);
                            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
                            _context.VSSetShader(_rangeBandVertexShader);
                            _context.PSSetShader(_areaPixelShader);
                            _context.DrawInstanced(4, (uint)(count - 1), 0, 0);
                            _dualSrvs[1] = null!;
                            _context.VSSetShaderResources(0, _dualSrvs);
                        }
                        DrawLineSeries(ref cb, count, thickness, lineStyle);
                    }
                    else if (count == 1)
                    {
                        DrawScatterPass(ref cb, count, markerShape);
                    }
                    break;
            }
        }

        _singleSrv[0] = null!;
        _context.VSSetShaderResources(0, _singleSrv);
        return totalPointsDrawn;
    }

    private void DrawLineSeries(ref ChartConstantBuffer cb, int count, float thickness, LineStyle lineStyle)
    {
        if (_context is null || count < 2)
            return;

        if (thickness <= 1.05f && lineStyle == LineStyle.Solid)
        {
            WriteConstantBuffer(in cb);
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            _context.VSSetShader(_lineThinVertexShader);
            _context.PSSetShader(_colorPixelShader);
            _context.Draw((uint)count, 0);
        }
        else
        {
            cb.StyleFlags = ((uint)lineStyle) << 8;
            WriteConstantBuffer(in cb);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            _context.VSSetShader(_lineThickVertexShader);
            _context.PSSetShader(_lineThickPixelShader);
            _context.DrawInstanced(4, (uint)(count - 1), 0, 0);
        }
    }

    private void DrawScatterPass(ref ChartConstantBuffer cb, int count, MarkerShape shape)
    {
        if (_context is null || count <= 0)
            return;

        cb.StyleFlags = (uint)shape;
        WriteConstantBuffer(in cb);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
        _context.VSSetShader(_scatterVertexShader);
        _context.PSSetShader(_scatterPixelShader);
        _context.DrawInstanced(4, (uint)count, 0, 0);
    }

    private void DrawBarPass(ref ChartConstantBuffer cb, int count, Rect plot, int barGroupCount, int barOrdinal)
    {
        if (_context is null || count <= 0)
            return;

        float slotWidthPx = (float)(plot.Width / Math.Max(1, count));
        float groupWidthPx = slotWidthPx * Math.Clamp(BarWidthFraction, 0.1f, 0.98f);
        float singleBarWidthPx = Math.Clamp(groupWidthPx / Math.Max(1, barGroupCount), 1.5f, 48f);
        float offsetPx = barGroupCount > 1
            ? (barOrdinal - (barGroupCount - 1) * 0.5f) * singleBarWidthPx
            : 0f;

        cb.BarHalfWidthPx = singleBarWidthPx * 0.5f;
        cb.BarOffsetPx = offsetPx;
        cb.FillOpacity = Math.Clamp(Math.Max(FillOpacity, 0.78f), 0.1f, 1f);
        WriteConstantBuffer(in cb);

        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
        _context.VSSetShader(_barVertexShader);
        _context.PSSetShader(_barPixelShader);
        _context.DrawInstanced(4, (uint)count, 0, 0);
    }

    #region Direct2D Overlays (Axes, Reference Lines, Annotations, Crosshair, Measurement, Legend, Minimap, HUD)
    private ID2D1SolidColorBrush GetScratchBrush(Vector4 color)
    {
        var c4 = new Color4(color.X, color.Y, color.Z, color.W);
        if (_scratchBrush is null)
            _scratchBrush = _d2dContext!.CreateSolidColorBrush(c4);
        else
            _scratchBrush.Color = c4;
        return _scratchBrush;
    }

    private ID2D1SolidColorBrush GetOrCreateBrush(BrushesEnum key, Vector4 color)
    {
        if (!_brushesCache.TryGetValue(key, out var brush))
        {
            brush = _d2dContext!.CreateSolidColorBrush(new Color4(color.X, color.Y, color.Z, color.W));
            _brushesCache[key] = brush;
        }
        return brush;
    }

    private ID2D1SolidColorBrush[] GetOrCreateSeriesBrushes()
    {
        if (_seriesBrushes is not null)
            return _seriesBrushes;

        var colors = RenderResource.Instance.LineColors;
        _seriesBrushes = new ID2D1SolidColorBrush[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            Vector4 c = colors[i];
            _seriesBrushes[i] = _d2dContext!.CreateSolidColorBrush(new Color4(c.X, c.Y, c.Z, c.W));
        }
        return _seriesBrushes;
    }

    private void RenderOverlayWithLabels(Vector2 dataMin, Vector2 dataMax, Vector2 viewMin, Vector2 viewMax)
    {
        if (_d2dContext is null || _d2dTargetBitmap is null)
            return;

        Rect plot = GetPlotRect();
        var plotRectF = new RawRectF((float)plot.Left, (float)plot.Top, (float)plot.Right, (float)plot.Bottom);
        var borderBrush = GetOrCreateBrush(BrushesEnum.PlotBorder, RenderResource.Instance.PlotBorderColor);
        _d2dContext.DrawRectangle(plotRectF, borderBrush, 1f);

        var brushText = GetOrCreateBrush(BrushesEnum.Text, RenderResource.Instance.AxisTextColor);
        if (_labelFormat is null || _yLabelFormat is null)
            return;

        var xFormat = XValueDisplayFormat;
        var yFormat = YValueDisplayFormat;

        int xSteps = Math.Clamp((int)(plot.Width / 120d), 3, 10);
        int ySteps = Math.Clamp((int)(plot.Height / 55d), 3, 8);
        double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
        double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);

        for (int i = 0; i <= xSteps; i++)
        {
            float norm = i / (float)xSteps;
            float xVal = viewMin.X + norm * (viewMax.X - viewMin.X);
            float x = (float)(plot.Left + norm * plot.Width);

            string xLabel = xFormat is not null
                ? xFormat.DataToText(_chartXOrigin + xVal, xSpan)
                : (_chartXOrigin + xVal).ToString(xSpan < 2d ? "0.###" : "0.#");

            float labelLeft = Math.Clamp(x - 52f, 2f, Math.Max(2f, _backbufferWidth - 106f));
            _d2dContext.DrawText(
                xLabel,
                _labelFormat,
                new RawRectF(labelLeft, (float)plot.Bottom + 8f, labelLeft + 104f, (float)plot.Bottom + 28f),
                brushText);
        }

        for (int i = 0; i <= ySteps; i++)
        {
            float norm = i / (float)ySteps;
            float yVal = viewMin.Y + norm * (viewMax.Y - viewMin.Y);
            float y = (float)(plot.Bottom - norm * plot.Height);

            string yLabel = yFormat is not null
                ? yFormat.DataToText(yVal, ySpan)
                : yVal.ToString(ySpan < 2d ? "0.###" : "0.##");

            _d2dContext.DrawText(
                yLabel,
                _yLabelFormat,
                new RawRectF(4f, y - 10f, (float)plot.Left - 8f, y + 10f),
                brushText);
        }
    }

    private void RenderReferenceLines(Vector2 viewMin, Vector2 viewMax)
    {
        if (_d2dContext is null || _referenceLines.Count == 0)
            return;

        Rect plot = GetPlotRect();
        for (int i = 0; i < _referenceLines.Count; i++)
        {
            ChartReferenceLine line = _referenceLines[i];
            var brush = GetScratchBrush(line.Color);
            var strokeStyle = line.Dashed ? _dashedStrokeStyle : null;

            if (line.Orientation == ReferenceLineOrientation.Horizontal)
            {
                if (line.Value < viewMin.Y || line.Value > viewMax.Y)
                    continue;
                Point pt = _screenPixelMath.DataToPixel(viewMin.X, (float)line.Value, viewMin, viewMax, plot);
                float y = (float)pt.Y;
                _d2dContext.DrawLine(new Vector2((float)plot.Left, y), new Vector2((float)plot.Right, y), brush, line.Thickness, strokeStyle);

                if (!string.IsNullOrWhiteSpace(line.Label) && _smallFormat is not null)
                {
                    var pillBg = GetOrCreateBrush(BrushesEnum.HudBg, RenderResource.Instance.HudBackgroundColor);
                    var rect = new RawRectF((float)plot.Left + 8f, y - 18f, (float)plot.Left + 148f, y - 2f);
                    _d2dContext.FillRectangle(rect, pillBg);
                    _d2dContext.DrawText(line.Label, _smallFormat, new RawRectF(rect.Left + 4f, rect.Top + 1f, rect.Right - 4f, rect.Bottom), brush);
                }
            }
            else
            {
                double relX = line.Value - _chartXOrigin;
                if (relX < viewMin.X || relX > viewMax.X)
                    continue;
                Point pt = _screenPixelMath.DataToPixel(relX, viewMin.Y, viewMin, viewMax, plot);
                float x = (float)pt.X;
                _d2dContext.DrawLine(new Vector2(x, (float)plot.Top), new Vector2(x, (float)plot.Bottom), brush, line.Thickness, strokeStyle);

                if (!string.IsNullOrWhiteSpace(line.Label) && _smallFormat is not null)
                {
                    var pillBg = GetOrCreateBrush(BrushesEnum.HudBg, RenderResource.Instance.HudBackgroundColor);
                    var rect = new RawRectF(x + 4f, (float)plot.Top + 8f, x + 132f, (float)plot.Top + 24f);
                    _d2dContext.FillRectangle(rect, pillBg);
                    _d2dContext.DrawText(line.Label, _smallFormat, new RawRectF(rect.Left + 4f, rect.Top + 1f, rect.Right - 4f, rect.Bottom), brush);
                }
            }
        }
    }

    private void RenderAnnotations(Vector2 viewMin, Vector2 viewMax)
    {
        if (_d2dContext is null || _annotations.Count == 0 || _smallFormat is null)
            return;

        Rect plot = GetPlotRect();
        var tipBg = GetOrCreateBrush(BrushesEnum.TooltipFill, RenderResource.Instance.TooltipFillColor);
        var tipText = GetOrCreateBrush(BrushesEnum.TooltipText, RenderResource.Instance.TooltipTextColor);

        for (int i = 0; i < _annotations.Count; i++)
        {
            ChartAnnotation ann = _annotations[i];
            Point pt = _screenPixelMath.DataToPixel(ann.X - _chartXOrigin, ann.Y, viewMin, viewMax, plot);
            if (!plot.Contains(pt))
                continue;

            var pinBrush = GetScratchBrush(ann.Color);
            var center = new Vector2((float)pt.X, (float)pt.Y);
            _d2dContext.FillEllipse(new Ellipse(center, 5.5f, 5.5f), pinBrush);
            _d2dContext.DrawEllipse(new Ellipse(center, 8.5f, 8.5f), pinBrush, 1.2f);

            string text = string.IsNullOrEmpty(ann.Subtitle) ? ann.Title : $"{ann.Title}\n{ann.Subtitle}";
            float boxW = 156f;
            float boxH = string.IsNullOrEmpty(ann.Subtitle) ? 24f : 38f;
            float bx = Math.Clamp((float)pt.X + 10f, (float)plot.Left + 4f, Math.Max((float)plot.Left + 4f, (float)plot.Right - boxW - 4f));
            float by = Math.Clamp((float)pt.Y - boxH - 10f, (float)plot.Top + 4f, Math.Max((float)plot.Top + 4f, (float)plot.Bottom - boxH - 4f));

            var rect = new RawRectF(bx, by, bx + boxW, by + boxH);
            _d2dContext.DrawLine(center, new Vector2(bx, by + boxH), pinBrush, 1f);
            _d2dContext.FillRectangle(rect, tipBg);
            _d2dContext.DrawRectangle(rect, pinBrush, 1.2f);
            _d2dContext.DrawText(text, _smallFormat, new RawRectF(rect.Left + 6f, rect.Top + 4f, rect.Right - 6f, rect.Bottom - 2f), tipText);
        }
    }

    private void RenderCrosshairAndTooltip(Vector2 viewMin, Vector2 viewMax)
    {
        if (_d2dContext is null)
            return;

        Rect plot = GetPlotRect();
        float mx = (float)_lastMousePosition.X;
        float my = (float)_lastMousePosition.Y;

        var crosshairBrush = GetOrCreateBrush(BrushesEnum.Crosshair, RenderResource.Instance.CrosshairColor);
        _d2dContext.DrawLine(new Vector2(mx, (float)plot.Top), new Vector2(mx, (float)plot.Bottom), crosshairBrush, 1f, _dashedStrokeStyle);
        _d2dContext.DrawLine(new Vector2((float)plot.Left, my), new Vector2((float)plot.Right, my), crosshairBrush, 1f, _dashedStrokeStyle);

        if (_labelFormat is not null && _yLabelFormat is not null)
        {
            var pillBg = GetOrCreateBrush(BrushesEnum.AxisPillFill, RenderResource.Instance.AxisPillFillColor);
            var pillText = GetOrCreateBrush(BrushesEnum.TooltipBackground, new Vector4(1f, 1f, 1f, 1f));

            double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
            double xVal = _chartXOrigin + viewMin.X + ((mx - plot.Left) / Math.Max(1d, plot.Width)) * xSpan;
            string xText = XValueDisplayFormat?.DataToText(xVal, xSpan) ?? xVal.ToString("0.##");
            float pillLeft = Math.Clamp(mx - 50f, 2f, Math.Max(2f, _backbufferWidth - 102f));
            var xPill = new RawRectF(pillLeft, (float)plot.Bottom + 5f, pillLeft + 100f, (float)plot.Bottom + 27f);
            _d2dContext.FillRectangle(xPill, pillBg);
            _d2dContext.DrawText(xText, _labelFormat, new RawRectF(xPill.Left, xPill.Top + 2f, xPill.Right, xPill.Bottom), pillText);

            double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);
            double yVal = viewMax.Y - ((my - plot.Top) / Math.Max(1d, plot.Height)) * ySpan;
            string yText = YValueDisplayFormat?.DataToText(yVal, ySpan) ?? yVal.ToString("0.##");
            float pillTop = Math.Clamp(my - 10f, 2f, Math.Max(2f, _backbufferHeight - 22f));
            var yPill = new RawRectF(3f, pillTop, (float)plot.Left - 4f, pillTop + 20f);
            _d2dContext.FillRectangle(yPill, pillBg);
            _d2dContext.DrawText(yText, _yLabelFormat, new RawRectF(yPill.Left, yPill.Top, yPill.Right - 4f, yPill.Bottom), pillText);
        }

        if (CrosshairSnapMode == CrosshairSnapMode.VerticalSliceAllSeries && _activeSliceHits.Count > 0)
        {
            RenderMultiSeriesTooltip(viewMin, viewMax, plot);
        }
        else if (_hoveredHit is ChartPointHit hit)
        {
            RenderSinglePointTooltip(viewMin, viewMax, plot, hit);
        }
    }

    private void RenderMultiSeriesTooltip(Vector2 viewMin, Vector2 viewMax, Rect plot)
    {
        if (_d2dContext is null || _tooltipLabelFormat is null || _smallFormat is null)
            return;

        // Draw snap dots on every visible series at the vertical slice
        for (int i = 0; i < _activeSliceHits.Count; i++)
        {
            ChartPointHit hit = _activeSliceHits[i];
            Point pt = _screenPixelMath.DataToPixel(hit.X - _chartXOrigin, hit.Y, viewMin, viewMax, plot);
            if (!plot.Contains(pt))
                continue;

            var c = hit.SeriesColor;
            var center = new Vector2((float)pt.X, (float)pt.Y);
            _d2dContext.FillEllipse(new Ellipse(center, 8f, 8f), GetScratchBrush(new Vector4(c.X, c.Y, c.Z, 0.28f)));
            _d2dContext.FillEllipse(new Ellipse(center, 4f, 4f), GetScratchBrush(new Vector4(c.X, c.Y, c.Z, 1f)));
        }

        int maxRows = Math.Min(8, _activeSliceHits.Count);
        double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
        double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);
        string headerX = XValueDisplayFormat?.DataToText(_activeSliceHits[0].X, xSpan)
            ?? _activeSliceHits[0].X.ToString("0.###");

        const float rowH = 18f;
        const float boxW = 228f;
        float boxH = 26f + maxRows * rowH + 8f;

        float tipLeft = _lastMousePosition.X + boxW + 18d > plot.Right
            ? (float)_lastMousePosition.X - boxW - 14f
            : (float)_lastMousePosition.X + 14f;
        tipLeft = Math.Clamp(tipLeft, (float)plot.Left + 4f, Math.Max((float)plot.Left + 4f, (float)plot.Right - boxW - 4f));
        float tipTop = Math.Clamp((float)_lastMousePosition.Y - boxH * 0.5f, (float)plot.Top + 4f, Math.Max((float)plot.Top + 4f, (float)plot.Bottom - boxH - 4f));

        var tipRect = new RawRectF(tipLeft, tipTop, tipLeft + boxW, tipTop + boxH);
        var tipBg = GetOrCreateBrush(BrushesEnum.TooltipFill, RenderResource.Instance.TooltipFillColor);
        var tipBorder = GetOrCreateBrush(BrushesEnum.PlotBorder, RenderResource.Instance.PlotBorderColor);
        var tipText = GetOrCreateBrush(BrushesEnum.TooltipText, RenderResource.Instance.TooltipTextColor);
        var mutedText = GetOrCreateBrush(BrushesEnum.MutedText, RenderResource.Instance.MutedTextColor);

        _d2dContext.FillRectangle(tipRect, tipBg);
        _d2dContext.DrawRectangle(tipRect, tipBorder, 1f);
        _d2dContext.DrawText(headerX, _tooltipLabelFormat, new RawRectF(tipLeft + 10f, tipTop + 5f, tipLeft + boxW - 10f, tipTop + 23f), mutedText);

        for (int i = 0; i < maxRows; i++)
        {
            ChartPointHit hit = _activeSliceHits[i];
            float ry = tipTop + 25f + i * rowH;
            var c = hit.SeriesColor;
            var swatch = GetScratchBrush(new Vector4(c.X, c.Y, c.Z, 1f));
            _d2dContext.FillRectangle(new RawRectF(tipLeft + 10f, ry + 4f, tipLeft + 18f, ry + 12f), swatch);

            string label = string.IsNullOrEmpty(hit.SeriesKey) ? "Series" : hit.SeriesKey;
            if (label.Length > 14) label = label[..13] + "…";
            string yText = YValueDisplayFormat?.DataToText(hit.Y, ySpan) ?? hit.Y.ToString("0.##");
            _d2dContext.DrawText($"{label}: {yText}", _smallFormat, new RawRectF(tipLeft + 24f, ry, tipLeft + boxW - 8f, ry + rowH), tipText);
        }
    }

    private void RenderSinglePointTooltip(Vector2 viewMin, Vector2 viewMax, Rect plot, ChartPointHit hit)
    {
        if (_d2dContext is null || _tooltipLabelFormat is null)
            return;

        Point hp = _screenPixelMath.DataToPixel(hit.X - _chartXOrigin, hit.Y, viewMin, viewMax, plot);
        if (!plot.Contains(hp))
            return;

        var tipBg = GetOrCreateBrush(BrushesEnum.TooltipFill, RenderResource.Instance.TooltipFillColor);
        var tipText = GetOrCreateBrush(BrushesEnum.TooltipText, RenderResource.Instance.TooltipTextColor);
        var borderBrush = GetOrCreateBrush(BrushesEnum.PlotBorder, RenderResource.Instance.PlotBorderColor);
        var markerHalo = GetOrCreateBrush(BrushesEnum.MarkerHalo, new Vector4(1f, 0.65f, 0.1f, 0.30f));
        var markerBrush = GetOrCreateBrush(BrushesEnum.MarkerFill, new Vector4(1f, 0.60f, 0.10f, 1f));

        var center = new Vector2((float)hp.X, (float)hp.Y);
        _d2dContext.FillEllipse(new Ellipse(center, 10f, 10f), markerHalo);
        _d2dContext.FillEllipse(new Ellipse(center, 5f, 5f), markerBrush);

        double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
        double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);
        string xName = XValueDisplayFormat?.Label ?? "X";
        string yName = YValueDisplayFormat?.Label ?? "Y";
        string xLabel = XValueDisplayFormat?.DataToText(hit.X, xSpan) ?? hit.X.ToString("0.###");
        string yLabel = YValueDisplayFormat?.DataToText(hit.Y, ySpan) ?? hit.Y.ToString("0.###");
        string tip = $"{xName}: {xLabel}\n{yName}: {yLabel}\nSeries: {hit.SeriesKey}";

        const float tipWidth = 216f;
        const float tipHeight = 64f;
        float tipLeft = hp.X + tipWidth + 16f > _backbufferWidth
            ? (float)hp.X - tipWidth - 12f
            : (float)hp.X + 12f;
        tipLeft = Math.Clamp(tipLeft, 6f, Math.Max(6f, _backbufferWidth - tipWidth - 6f));
        float tipTop = Math.Clamp((float)hp.Y - tipHeight * 0.5f, 6f, Math.Max(6f, _backbufferHeight - tipHeight - 6f));

        var tipRect = new RawRectF(tipLeft, tipTop, tipLeft + tipWidth, tipTop + tipHeight);
        _d2dContext.FillRectangle(tipRect, tipBg);
        _d2dContext.DrawRectangle(tipRect, borderBrush, 1f);
        _d2dContext.DrawText(tip, _tooltipLabelFormat, new RawRectF(tipRect.Left + 8f, tipRect.Top + 6f, tipRect.Right - 8f, tipRect.Bottom - 6f), tipText);
    }

    private void RenderMeasurementOverlay(Vector2 viewMin, Vector2 viewMax, ChartMeasurement m)
    {
        if (_d2dContext is null || _smallFormat is null)
            return;

        Rect plot = GetPlotRect();
        Point p0 = _screenPixelMath.DataToPixel(m.StartX - _chartXOrigin, m.StartY, viewMin, viewMax, plot);
        Point p1 = _screenPixelMath.DataToPixel(m.EndX - _chartXOrigin, m.EndY, viewMin, viewMax, plot);

        float x0 = (float)Math.Clamp(p0.X, plot.Left, plot.Right);
        float y0 = (float)Math.Clamp(p0.Y, plot.Top, plot.Bottom);
        float x1 = (float)Math.Clamp(p1.X, plot.Left, plot.Right);
        float y1 = (float)Math.Clamp(p1.Y, plot.Top, plot.Bottom);

        var fill = GetOrCreateBrush(BrushesEnum.MeasureFill, RenderResource.Instance.MeasureFillColor);
        var accent = GetOrCreateBrush(BrushesEnum.MeasureAccent, RenderResource.Instance.MeasureAccentColor);
        var tipBg = GetOrCreateBrush(BrushesEnum.TooltipFill, RenderResource.Instance.TooltipFillColor);
        var tipText = GetOrCreateBrush(BrushesEnum.TooltipText, RenderResource.Instance.TooltipTextColor);

        var bandRect = new RawRectF(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
        _d2dContext.FillRectangle(bandRect, fill);
        _d2dContext.DrawRectangle(bandRect, accent, 1f);
        _d2dContext.DrawLine(new Vector2(x0, y0), new Vector2(x1, y1), accent, 1.8f, _dashedStrokeStyle);
        _d2dContext.FillEllipse(new Ellipse(new Vector2(x0, y0), 4.5f, 4.5f), accent);
        _d2dContext.FillEllipse(new Ellipse(new Vector2(x1, y1), 4.5f, 4.5f), accent);

        string dxText = XValueDisplayFormat is Axes.TimeAxis
            ? FormatDuration(m.DeltaX)
            : $"{m.DeltaX:+0.###;-0.###;0}";
        string dyText = $"{m.DeltaY:+0.###;-0.###;0}";
        string pctText = Math.Abs(m.StartY) > 1e-6f ? $" ({m.PercentChange:+0.0;-0.0;0.0}%)" : string.Empty;
        string summary = $"ΔX: {dxText}   ΔY: {dyText}{pctText}\nSlope: {m.Slope:0.####}/unit";

        const float hudW = 248f;
        const float hudH = 40f;
        float hx = Math.Clamp((x0 + x1 - hudW) * 0.5f, (float)plot.Left + 6f, Math.Max((float)plot.Left + 6f, (float)plot.Right - hudW - 6f));
        float hy = Math.Clamp(Math.Min(y0, y1) - hudH - 8f, (float)plot.Top + 6f, Math.Max((float)plot.Top + 6f, (float)plot.Bottom - hudH - 6f));
        var hudRect = new RawRectF(hx, hy, hx + hudW, hy + hudH);

        _d2dContext.FillRectangle(hudRect, tipBg);
        _d2dContext.DrawRectangle(hudRect, accent, 1.2f);
        _d2dContext.DrawText(summary, _smallFormat, new RawRectF(hudRect.Left + 8f, hudRect.Top + 5f, hudRect.Right - 6f, hudRect.Bottom - 4f), tipText);
    }

    private static string FormatDuration(double seconds)
    {
        double abs = Math.Abs(seconds);
        string sign = seconds < 0 ? "-" : "+";
        if (abs < 60d) return $"{sign}{abs:0.##}s";
        TimeSpan ts = TimeSpan.FromSeconds(abs);
        if (ts.TotalHours >= 24) return $"{sign}{(int)ts.TotalDays}d {ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
        return $"{sign}{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    private void RenderBoxZoomSelection(Point start, Point end)
    {
        if (_d2dContext is null)
            return;

        var rect = new RawRectF(
            (float)Math.Min(start.X, end.X),
            (float)Math.Min(start.Y, end.Y),
            (float)Math.Max(start.X, end.X),
            (float)Math.Max(start.Y, end.Y));

        var fill = GetOrCreateBrush(BrushesEnum.SelectionFill, RenderResource.Instance.SelectionFillColor);
        var border = GetOrCreateBrush(BrushesEnum.SelectionBorder, RenderResource.Instance.SelectionBorderColor);
        _d2dContext.FillRectangle(rect, fill);
        _d2dContext.DrawRectangle(rect, border, 1.5f);
    }

    private void RenderLegend(Rect plot)
    {
        _legendHitRects.Clear();
        if (_d2dContext is null || _tooltipLabelFormat is null || _seriesDrawOrder.Count == 0)
            return;

        const float rowHeight = 22f;
        const float padding = 10f;
        const float boxWidth = 190f;
        int visibleRows = Math.Min(12, _seriesDrawOrder.Count);
        float boxHeight = padding * 2f + visibleRows * rowHeight;

        float left = Math.Max((float)plot.Left + 10f, (float)plot.Right - boxWidth - 10f);
        float top = (float)plot.Top + 10f;
        var legendRect = new RawRectF(left, top, left + boxWidth, top + boxHeight);

        var legendBg = GetOrCreateBrush(BrushesEnum.Background, RenderResource.Instance.LegendBackgroundColor);
        var borderBrush = GetOrCreateBrush(BrushesEnum.PlotBorder, RenderResource.Instance.PlotBorderColor);
        var textBrush = GetOrCreateBrush(BrushesEnum.Text, RenderResource.Instance.AxisTextColor);
        var mutedBrush = GetOrCreateBrush(BrushesEnum.MutedText, RenderResource.Instance.MutedTextColor);

        _d2dContext.FillRectangle(legendRect, legendBg);
        _d2dContext.DrawRectangle(legendRect, borderBrush, 1f);

        var seriesBrushes = GetOrCreateSeriesBrushes();
        for (int i = 0; i < visibleRows; i++)
        {
            string key = _seriesDrawOrder[i];
            bool hidden = IsSeriesHidden(key);
            float rowTop = top + padding + i * rowHeight;
            var rowRect = new RawRectF(left + 4f, rowTop, left + boxWidth - 4f, rowTop + rowHeight);
            _legendHitRects.Add((key, rowRect));

            if (string.Equals(_hoveredLegendKey, key, StringComparison.Ordinal))
            {
                var hl = GetOrCreateBrush(BrushesEnum.SelectionFill, RenderResource.Instance.SelectionFillColor);
                _d2dContext.FillRectangle(rowRect, hl);
            }

            var swatchBrush = seriesBrushes[i % seriesBrushes.Length];
            var swatchRect = new RawRectF(left + 10f, rowTop + 5f, left + 22f, rowTop + 17f);
            if (hidden)
                _d2dContext.DrawRectangle(swatchRect, swatchBrush, 1.5f);
            else
                _d2dContext.FillRectangle(swatchRect, swatchBrush);

            string display = _seriesGpuData.TryGetValue(key, out var gpu) && gpu.BoundSeries is not null
                ? gpu.BoundSeries.DisplayName
                : (string.IsNullOrEmpty(key) ? $"Series {i + 1}" : key);
            if (display.Length > 20) display = display[..19] + "…";

            _d2dContext.DrawText(
                display,
                _tooltipLabelFormat,
                new RawRectF(left + 28f, rowTop + 2f, left + boxWidth - 8f, rowTop + rowHeight),
                hidden ? mutedBrush : textBrush);
        }
    }

    private void RenderMinimap(Vector2 dataMin, Vector2 dataMax, Vector2 viewMin, Vector2 viewMax)
    {
        if (_d2dContext is null)
            return;

        Rect mm = GetMinimapRect();
        var mmRect = new RawRectF((float)mm.Left, (float)mm.Top, (float)mm.Right, (float)mm.Bottom);
        var bg = GetOrCreateBrush(BrushesEnum.MinimapBg, RenderResource.Instance.MinimapBackgroundColor);
        var border = GetOrCreateBrush(BrushesEnum.PlotBorder, RenderResource.Instance.PlotBorderColor);
        var winFill = GetOrCreateBrush(BrushesEnum.MinimapWindow, RenderResource.Instance.MinimapWindowColor);
        var winBorder = GetOrCreateBrush(BrushesEnum.MinimapBorder, RenderResource.Instance.MinimapBorderColor);

        _d2dContext.FillRectangle(mmRect, bg);
        _d2dContext.DrawRectangle(mmRect, border, 1f);

        float dataSpanX = Math.Max(1e-6f, dataMax.X - dataMin.X);
        float f0 = Math.Clamp((viewMin.X - dataMin.X) / dataSpanX, 0f, 1f);
        float f1 = Math.Clamp((viewMax.X - dataMin.X) / dataSpanX, 0f, 1f);

        float wx0 = (float)(mm.Left + f0 * mm.Width);
        float wx1 = (float)(mm.Left + f1 * mm.Width);
        if (wx1 - wx0 < 8f)
        {
            float mid = (wx0 + wx1) * 0.5f;
            wx0 = Math.Max((float)mm.Left, mid - 4f);
            wx1 = Math.Min((float)mm.Right, mid + 4f);
        }

        var winRect = new RawRectF(wx0, (float)mm.Top + 1f, wx1, (float)mm.Bottom - 1f);
        _d2dContext.FillRectangle(winRect, winFill);
        _d2dContext.DrawRectangle(winRect, winBorder, 1.5f);
    }

    private void RenderPerformanceHud()
    {
        if (_d2dContext is null || _smallFormat is null)
            return;

        Rect plot = GetPlotRect();
        string text = $"{CurrentFps:0.0} FPS · {LastFrameTimeMs:0.00} ms · {LastRenderedPointCount:N0} raw pts ({ChartType})";
        const float hudW = 340f;
        const float hudH = 22f;
        var rect = new RawRectF((float)plot.Left + 8f, (float)plot.Top + 8f, (float)plot.Left + 8f + hudW, (float)plot.Top + 8f + hudH);

        var bg = GetOrCreateBrush(BrushesEnum.HudBg, RenderResource.Instance.HudBackgroundColor);
        var border = GetOrCreateBrush(BrushesEnum.PlotBorder, RenderResource.Instance.PlotBorderColor);
        var textBrush = GetOrCreateBrush(BrushesEnum.Text, RenderResource.Instance.AxisTextColor);

        _d2dContext.FillRectangle(rect, bg);
        _d2dContext.DrawRectangle(rect, border, 1f);
        _d2dContext.DrawText(text, _smallFormat, new RawRectF(rect.Left + 8f, rect.Top + 3f, rect.Right - 6f, rect.Bottom - 2f), textBrush);
    }

    private void HandleThemeChanged()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            foreach (var brush in _brushesCache.Values)
                brush.Dispose();
            _brushesCache.Clear();

            if (_seriesBrushes is not null)
            {
                for (int i = 0; i < _seriesBrushes.Length; i++)
                    _seriesBrushes[i]?.Dispose();
                _seriesBrushes = null;
            }

            _sceneDirty = true;
            _overlayDirty = true;
        }));
    }

    protected override void Cleanup()
    {
        DetachRenderLoop();
        if (_d2dContext is not null)
            _d2dContext.Target = null;
        _context?.ClearState();

        foreach (var series in _seriesGpuData.Values)
            series.Dispose();
        _seriesGpuData.Clear();
        _seriesDrawOrder.Clear();
        _pendingChartAppends.Clear();

        _gridVisualBuffer?.Dispose();
        _constBuffer?.Dispose();
        ReleaseBackbufferResources();

        _barPixelShader?.Dispose();
        _barVertexShader?.Dispose();
        _scatterPixelShader?.Dispose();
        _scatterVertexShader?.Dispose();
        _areaPixelShader?.Dispose();
        _rangeBandVertexShader?.Dispose();
        _stepAreaVertexShader?.Dispose();
        _areaVertexShader?.Dispose();
        _lineThickPixelShader?.Dispose();
        _splineVertexShader?.Dispose();
        _stemVertexShader?.Dispose();
        _stepLineVertexShader?.Dispose();
        _lineThickVertexShader?.Dispose();
        _lineThinVertexShader?.Dispose();
        _colorPixelShader?.Dispose();
        _gridVertexShader?.Dispose();

        _inputLayout?.Dispose();
        _blend?.Dispose();
        _rasterizerState?.Dispose();
        _dashedStrokeStyle?.Dispose();

        foreach (var brush in _brushesCache.Values)
            brush.Dispose();
        _brushesCache.Clear();
        _scratchBrush?.Dispose();
        _scratchBrush = null;

        if (_seriesBrushes is not null)
        {
            for (int i = 0; i < _seriesBrushes.Length; i++)
                _seriesBrushes[i]?.Dispose();
            _seriesBrushes = null;
        }

        _smallFormat?.Dispose();
        _tooltipLabelFormat?.Dispose();
        _yLabelFormat?.Dispose();
        _labelFormat?.Dispose();
        _d2dContext?.Dispose();
        _d2dFactory?.Dispose();
        _dwriteFactory?.Dispose();

        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();

        _gridVisualBuffer = null;
        _constBuffer = null;
        _barPixelShader = null;
        _barVertexShader = null;
        _scatterPixelShader = null;
        _scatterVertexShader = null;
        _areaPixelShader = null;
        _rangeBandVertexShader = null;
        _stepAreaVertexShader = null;
        _areaVertexShader = null;
        _lineThickPixelShader = null;
        _splineVertexShader = null;
        _stemVertexShader = null;
        _stepLineVertexShader = null;
        _lineThickVertexShader = null;
        _lineThinVertexShader = null;
        _colorPixelShader = null;
        _gridVertexShader = null;
        _vertexShader = null;
        _pixelShader = null;
        _inputLayout = null;
        _blend = null;
        _rasterizerState = null;
        _dashedStrokeStyle = null;
        _smallFormat = null;
        _tooltipLabelFormat = null;
        _yLabelFormat = null;
        _labelFormat = null;
        _d2dContext = null;
        _d2dFactory = null;
        _dwriteFactory = null;
        _swapChain = null;
        _context = null;
        _device = null;
        _singleVertexBuffer[0] = null!;
        _singleConstBuffer[0] = null!;
        _singleSrv[0] = null!;
        _dualSrvs[0] = null!;
        _dualSrvs[1] = null!;
    }
    #endregion
}
