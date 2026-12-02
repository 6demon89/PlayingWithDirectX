// ============================================================================
// D3DChartHost.Rendering.cs
// ----------------------------------------------------------------------------
// This file implements the GPU + 2D text rendering pipeline for D3DChartHost.
//
// How rendering works in plain English:
// 1. Direct3D 11 (3D/GPU shaders) draws the heavy data layers—background
//    gridlines, line/spline/step/stem charts, filled areas, range bands,
//    scatter markers, and bar charts—into an off-screen GPU texture called
//    the "cached background scene texture" (_cachedSceneTexture).
// 2. When the data and view haven't changed, the cached scene texture is
//    copied straight to the window's backbuffer in video memory (VRAM) in
//    microseconds instead of re-drawing potentially hundreds of thousands of
//    points.
// 3. Direct2D & DirectWrite then draw crisp, resolution-aware 2D overlays on
//    top of that image: plot borders, axis tick labels, reference lines,
//    pinned annotations, hover crosshairs, tooltips, click-drag measurements,
//    box-zoom rectangles, legends, minimaps, and a performance FPS HUD.
// 4. Finally, the DXGI SwapChain presents the completed frame to the screen,
//    and if the GPU driver resets ("device lost"), this file cleans up and
//    automatically rebuilds all GPU resources.
// ============================================================================

// C# `using` directives import namespaces so we can write short type names
// (like `Vector2` instead of `System.Numerics.Vector2`).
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
// Type aliases (`using ShortName = Full.Type.Name;`) resolve naming collisions
// when multiple imported libraries define a type with the same name (such as
// `Rect` in WPF vs. Vortice, or `Blend` in Direct3D11 vs. Direct2D1).
using Rect = System.Windows.Rect;
using InputElementDescription = Vortice.Direct3D11.InputElementDescription;
using FillMode = Vortice.Direct3D11.FillMode;
using Blend = Vortice.Direct3D11.Blend;
using BlendOperation = Vortice.Direct3D11.BlendOperation;
using BlendDescription = Vortice.Direct3D11.BlendDescription;

// File-scoped namespace declaration: all types in this file belong to
// `DataGathering.Charts.Controls`.
namespace DataGathering.Charts.Controls;

/// <summary>
/// Rendering partial implementation of <see cref="D3DChartHost"/>.
/// In C#, the <c>partial</c> keyword splits a single large class across multiple
/// source files; the compiler merges them into one class at build time.
/// </summary>
public partial class D3DChartHost
{
    /// <summary>
    /// Direct3D 11 shader objects for drawing the background chart grid.
    /// A Vertex Shader transforms vertex positions on the GPU, while a Pixel
    /// Shader determines the final RGBA color of each pixel. The <c>?</c> suffix
    /// marks each field as nullable (it starts as <c>null</c> until initialized
    /// and is set back to <c>null</c> during cleanup).
    /// </summary>
    private ID3D11VertexShader? _gridVertexShader;
    private ID3D11PixelShader? _colorPixelShader;

    /// <summary>
    /// Shaders for line-based chart styles: thin 1px lines, thick anti-aliased
    /// lines, step lines, vertical stems, and smooth Catmull-Rom splines.
    /// </summary>
    private ID3D11VertexShader? _lineThinVertexShader;
    private ID3D11VertexShader? _lineThickVertexShader;
    private ID3D11VertexShader? _stepLineVertexShader;
    private ID3D11VertexShader? _stemVertexShader;
    private ID3D11VertexShader? _splineVertexShader;
    private ID3D11PixelShader? _lineThickPixelShader;

    /// <summary>
    /// Shaders for filled-region chart styles: standard area under a curve,
    /// step-area fills, and high/low range bands.
    /// </summary>
    private ID3D11VertexShader? _areaVertexShader;
    private ID3D11VertexShader? _stepAreaVertexShader;
    private ID3D11VertexShader? _rangeBandVertexShader;
    private ID3D11PixelShader? _areaPixelShader;

    /// <summary>
    /// Shaders for rendering scatter plot markers (circles, squares, triangles, etc.).
    /// </summary>
    private ID3D11VertexShader? _scatterVertexShader;
    private ID3D11PixelShader? _scatterPixelShader;

    /// <summary>
    /// Shaders for rendering vertical bar charts (single or grouped multi-series).
    /// </summary>
    private ID3D11VertexShader? _barVertexShader;
    private ID3D11PixelShader? _barPixelShader;

    /// <summary>
    /// GPU textures, views, and Direct2D target objects for double-buffered rendering
    /// and scene caching:
    /// - <c>_backBufferTexture</c>: the SwapChain's current back-buffer Texture2D that gets presented to the window.
    /// - <c>_cachedSceneTexture</c>: off-screen Texture2D holding the rendered grid and series data so overlays can redraw without re-running series shaders.
    /// - <c>_cachedSceneRtv</c>: a RenderTargetView (RTV) wrapping <c>_cachedSceneTexture</c> so Direct3D can draw into it.
    /// - <c>_d2dTargetBitmap</c>: Direct2D bitmap view wrapping <c>_backBufferTexture</c> so Direct2D can paint labels and overlays onto the same frame.
    /// - <c>_dashedStrokeStyle</c>: reusable Direct2D dashed-line pattern for crosshairs, reference lines, and measurements.
    /// </summary>
    private ID3D11Texture2D? _backBufferTexture;
    private ID3D11Texture2D? _cachedSceneTexture;
    private ID3D11RenderTargetView? _cachedSceneRtv;
    private ID2D1Bitmap1? _d2dTargetBitmap;
    private ID2D1StrokeStyle? _dashedStrokeStyle;

    /// <summary>
    /// Cached Direct2D <see cref="ID2D1SolidColorBrush"/> objects and recovery/polling state:
    /// - <c>_brushesCache</c>: <c>readonly</c> dictionary (the reference cannot be reassigned, though entries can be added/cleared) caching named theme brushes.
    /// - <c>_seriesBrushes</c>: array of per-series legend color brushes.
    /// - <c>_scratchBrush</c>: single reusable brush whose color is updated on the fly for dynamic items (annotations, reference lines, tooltip swatches).
    /// - <c>_lastRecoveryAttemptTicks</c> / <c>_lastSharedMemRetryTicks</c>: high-resolution timestamps used to throttle retries.
    /// - <c>_deviceLost</c>: flag indicating the GPU device was reset or removed and needs recreation.
    /// </summary>
    private readonly Dictionary<BrushesEnum, ID2D1SolidColorBrush> _brushesCache = new();
    private ID2D1SolidColorBrush[]? _seriesBrushes;
    private ID2D1SolidColorBrush? _scratchBrush;
    private long _lastRecoveryAttemptTicks;
    private long _lastSharedMemRetryTicks;
    private bool _deviceLost;

    /// <summary>
    /// Initializes the Direct3D 11 device, SwapChain, back-buffer targets, and
    /// rendering pipeline for the given Win32 window handle (<paramref name="hwnd"/>).
    /// </summary>
    /// <param name="hwnd">
    /// Native Windows handle (<c>nint</c>, a platform-sized pointer/integer) for the
    /// hosted child window where the GPU surface is displayed.
    /// </param>
    private void InitializeD3D(nint hwnd)
    {
        // Create the core Direct3D device, immediate context, DXGI SwapChain, and D2D factories.
        InitializeD3DCore(hwnd);

        // Bind the SwapChain backbuffer texture, cached scene texture, and text formats.
        CreateBackbufferResources();

        // Compile/load shaders and create GPU pipeline state objects inside a try/catch
        // so shader compilation failures log cleanly instead of crashing the host control.
        try
        {
            CreatePipeline();
        }
        catch (Exception e)
        {
            Debug.WriteLine("Error creating chart D3D11 pipeline: " + e.Message);
        }
    }

    /// <summary>
    /// Compiles/loads all HLSL Vertex and Pixel Shaders, creates the Constant Buffer,
    /// Input Layout, Rasterizer State, Alpha Blend State, and Direct2D dashed stroke style.
    /// Marked <c>protected virtual</c> so subclasses can override or extend pipeline setup.
    /// </summary>
    protected virtual void CreatePipeline()
    {
        // Guard clause: if no GPU device exists yet, exit early.
        if (_device is null)
            return;

        // Load compiled HLSL shader bytecode (Shader Model 5.0: vs_5_0 / ps_5_0) for the grid.
        byte[] gridVsBytes = ShaderLibrary.GetBytecode("Grid.hlsl", "VSGrid", "vs_5_0");
        byte[] colorPsBytes = ShaderLibrary.GetBytecode("Grid.hlsl", "PSColor", "ps_5_0");

        // Create GPU shader objects and store the grid shaders as the default active pair.
        _gridVertexShader = _device.CreateVertexShader(gridVsBytes);
        _colorPixelShader = _device.CreatePixelShader(colorPsBytes);
        _vertexShader = _gridVertexShader;
        _pixelShader = _colorPixelShader;

        // Create Vertex and Pixel Shaders for all line-based chart types.
        _lineThinVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSLineThin", "vs_5_0"));
        _lineThickVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSLineThick", "vs_5_0"));
        _stepLineVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSStepLine", "vs_5_0"));
        _stemVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSStem", "vs_5_0"));
        _splineVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSSpline", "vs_5_0"));
        _lineThickPixelShader = _device.CreatePixelShader(ShaderLibrary.GetBytecode("Lines.hlsl", "PSLineThick", "ps_5_0"));

        // Create Vertex and Pixel Shaders for filled area, step-area, and range-band series.
        _areaVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Area.hlsl", "VSArea", "vs_5_0"));
        _stepAreaVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Area.hlsl", "VSStepArea", "vs_5_0"));
        _rangeBandVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Area.hlsl", "VSRangeBand", "vs_5_0"));
        _areaPixelShader = _device.CreatePixelShader(ShaderLibrary.GetBytecode("Area.hlsl", "PSArea", "ps_5_0"));

        // Create Vertex and Pixel Shaders for scatter markers.
        _scatterVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Scatter.hlsl", "VSScatter", "vs_5_0"));
        _scatterPixelShader = _device.CreatePixelShader(ShaderLibrary.GetBytecode("Scatter.hlsl", "PSScatter", "ps_5_0"));

        // Create Vertex and Pixel Shaders for bar charts.
        _barVertexShader = _device.CreateVertexShader(ShaderLibrary.GetBytecode("Bar.hlsl", "VSBar", "vs_5_0"));
        _barPixelShader = _device.CreatePixelShader(ShaderLibrary.GetBytecode("Bar.hlsl", "PSBar", "ps_5_0"));

        // Describe the vertex format used by the grid vertex buffer: one 2D float vector (X, Y) per vertex.
        // (`var` lets C# infer the array type automatically from the right-hand side.)
        var elems = new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0)
        };
        _inputLayout = _device.CreateInputLayout(elems, gridVsBytes);

        // Create a Dynamic Constant Buffer (`cbuffer`) updated by the CPU before each draw call
        // to pass view bounds, colors, thickness, and pixel dimensions to the shaders.
        _constBuffer = _device.CreateBuffer(new BufferDescription(
            ChartConstantBuffer.SizeInBytes,
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
        _singleConstBuffer[0] = _constBuffer;

        // Configure the Rasterizer State: draw solid triangles without back-face culling,
        // enable Scissor Rectangles (so series drawing is clipped strictly inside the plot box),
        // and enable anti-aliased thin lines.
        var rsDesc = RasterizerDescription.CullNone;
        rsDesc.FillMode = FillMode.Solid;
        rsDesc.ScissorEnable = true;
        rsDesc.MultisampleEnable = false;
        rsDesc.AntialiasedLineEnable = true;
        _rasterizerState = _device.CreateRasterizerState(rsDesc);

        // Configure standard alpha blending: FinalColor = SrcColor * SrcAlpha + DstColor * (1 - SrcAlpha).
        // This lets semi-transparent area fills, anti-aliased edges, and dimmed series blend smoothly.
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

        // If Direct2D is available, build a reusable 4px-on / 4px-off dashed stroke style
        // (`[4f, 4f]` is C# 12 collection-expression syntax for a float array).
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

    /// <summary>
    /// Creates DPI-scaled DirectWrite <see cref="IDWriteTextFormat"/> objects used to render
    /// X/Y axis tick labels, tooltips, and compact HUD/annotation text.
    /// </summary>
    private void CreateTextResources()
    {
        // Guard clause: DirectWrite and Direct2D factories must exist before creating text formats.
        if (_dwriteFactory is null || _d2dFactory is null)
            return;

        // Dispose any previously created text formats using `?.` (null-conditional operator:
        // only calls Dispose() if the field is not null).
        _labelFormat?.Dispose();
        _yLabelFormat?.Dispose();
        _tooltipLabelFormat?.Dispose();
        _smallFormat?.Dispose();

        // Query the current desktop DPI so font sizes scale cleanly on high-DPI monitors (96 DPI = 100%).
        _d2dFactory.GetDesktopDpi(out float dpiX, out _);
        float scaleFactor = dpiX / 96f;

        // X-axis tick label format: centered horizontally below each tick, single-line without wrapping.
        _labelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", 11.5f * scaleFactor);
        _labelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Center;
        _labelFormat.ParagraphAlignment = ParagraphAlignment.Near;
        _labelFormat.WordWrapping = WordWrapping.NoWrap;

        // Y-axis tick label format: right-aligned (`Trailing`) against the left edge of the plot box.
        _yLabelFormat = _dwriteFactory.CreateTextFormat("Segoe UI", 11.5f * scaleFactor);
        _yLabelFormat.TextAlignment = Vortice.DirectWrite.TextAlignment.Trailing;
        _yLabelFormat.ParagraphAlignment = ParagraphAlignment.Center;
        _yLabelFormat.WordWrapping = WordWrapping.NoWrap;

        // Tooltip and legend text format: semi-bold Segoe UI for readability over translucent cards.
        _tooltipLabelFormat = _dwriteFactory.CreateTextFormat(
            "Segoe UI",
            Vortice.DirectWrite.FontWeight.SemiBold,
            Vortice.DirectWrite.FontStyle.Normal,
            Vortice.DirectWrite.FontStretch.Normal,
            11.5f * scaleFactor);

        // Compact monospaced Consolas format for the FPS HUD, measurement delta box, and reference pills.
        _smallFormat = _dwriteFactory.CreateTextFormat(
            "Consolas",
            Vortice.DirectWrite.FontWeight.SemiBold,
            Vortice.DirectWrite.FontStyle.Normal,
            Vortice.DirectWrite.FontStretch.Normal,
            10.5f * scaleFactor);
        _smallFormat.WordWrapping = WordWrapping.NoWrap;
    }

    /// <summary>
    /// Releases all resolution-dependent GPU textures, RenderTargetViews, and Direct2D
    /// target bitmaps before resizing the SwapChain or cleaning up the device.
    /// </summary>
    private void ReleaseBackbufferResources()
    {
        // Unbind the Direct2D render target first so DXGI does not hold a reference to the backbuffer.
        if (_d2dContext is not null)
            _d2dContext.Target = null;
        _d2dTargetBitmap?.Dispose();
        _d2dTargetBitmap = null;

        // Dispose the off-screen cached scene RenderTargetView and Texture2D.
        _cachedSceneRtv?.Dispose();
        _cachedSceneRtv = null;

        _cachedSceneTexture?.Dispose();
        _cachedSceneTexture = null;

        // Dispose the SwapChain backbuffer RenderTargetView and Texture2D.
        _renderTargetView?.Dispose();
        _renderTargetView = null;

        _backBufferTexture?.Dispose();
        _backBufferTexture = null;
    }

    /// <summary>
    /// Acquires the SwapChain's backbuffer Texture2D, allocates the matching off-screen
    /// cached scene texture, creates the Direct2D target bitmap, updates the GPU viewport,
    /// and builds DPI-scaled text formats.
    /// </summary>
    private void CreateBackbufferResources()
    {
        // Always release old size-dependent objects first to prevent DXGI resize errors or leaks.
        ReleaseBackbufferResources();

        // Guard clause: all core graphics interfaces must be ready.
        if (_d2dFactory is null || _swapChain is null || _device is null || _context is null)
            return;

        // Fetch buffer #0 from the DXGI SwapChain and create a RenderTargetView so D3D11 can draw to it.
        _backBufferTexture = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        var bbDesc = _backBufferTexture.Description;
        _renderTargetView = _device.CreateRenderTargetView(_backBufferTexture);
        _backbufferWidth = (int)bbDesc.Width;
        _backbufferHeight = (int)bbDesc.Height;

        // Allocate an off-screen Texture2D with identical dimensions and pixel format to cache
        // the static/semi-static chart scene (grid + series) between overlay-only frames.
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

        // Wrap the D3D11 backbuffer as a DXGI surface so Direct2D can draw 2D text and shapes on it.
        // The `using var` statement automatically calls surface.Dispose() when this block exits.
        if (_d2dContext is not null)
        {
            using var surface = _backBufferTexture.QueryInterface<IDXGISurface>();
            _d2dTargetBitmap = _d2dContext.CreateBitmapFromDxgiSurface(surface, TargetBitmapProperties);
        }

        // Tell the Direct3D Rasterizer Stage to map normalized coordinates onto the full control area.
        _singleViewport[0] = new Vortice.Mathematics.Viewport(0, 0, _backbufferWidth, _backbufferHeight, 0, 1);
        _context.RSSetViewports(_singleViewport);

        // Recreate DirectWrite text formats at the current DPI.
        CreateTextResources();
    }

    /// <summary>
    /// Called by WPF's <see cref="System.Windows.Interop.HwndHost"/> whenever the hosted
    /// native child window moves or changes size.
    /// Marked <c>override</c> because it replaces the base class implementation.
    /// </summary>
    /// <param name="rcBoundingBox">The new bounding rectangle of the host window.</param>
    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        // Let HwndHost reposition the native HWND first.
        base.OnWindowPositionChanged(rcBoundingBox);

        // Match the GPU SwapChain buffers to the new window pixel dimensions and redraw overlays.
        ResizeSwapChain();
        _overlayDirty = true;
    }

    /// <summary>
    /// Resizes the DXGI SwapChain backbuffer to match the current native window client area,
    /// skipping work if minimized or unchanged, and recovering gracefully on device-lost errors.
    /// </summary>
    private void ResizeSwapChain()
    {
        // Skip resizing if graphics aren't initialized or we are currently waiting on device recovery.
        if (_swapChain is null || _hwndHost == nint.Zero || _context is null || _deviceLost)
            return;

        // Query the actual Win32 client pixel size; abort if minimized (zero width or height).
        int width = 1, height = 1;
        if (GetClientRect(_hwndHost, out var rc))
        {
            if (rc.Right - rc.Left <= 0 || rc.Bottom - rc.Top <= 0)
                return; // Minimized/collapsed; defer resize until restored
            width = Math.Max(1, rc.Right - rc.Left);
            height = Math.Max(1, rc.Bottom - rc.Top);
        }

        // No-op if the backbuffer already matches the window's client dimensions.
        if (width == _backbufferWidth && height == _backbufferHeight)
            return;

        try
        {
            // Clear pipeline bindings and release all references to the old backbuffer before ResizeBuffers.
            _context.ClearState();
            ReleaseBackbufferResources();
            _context.Flush();

            // Ask DXGI to resize the SwapChain buffers while preserving buffer count, pixel format, and latency flags.
            _swapChain.ResizeBuffers(0, (uint)width, (uint)height, Format.Unknown, _swapChainFlags);
            CreateBackbufferResources();

            // Mark grid, GPU scene, and 2D overlays dirty so the resized frame is fully repainted.
            _gridDirty = true;
            _sceneDirty = true;
            _overlayDirty = true;
        }
        // C# exception filter (`when (...)`): catches GPU reset/removal exceptions specifically.
        catch (Exception ex) when (IsDeviceLostException(ex))
        {
            HandleDeviceLost();
        }
        catch (Exception ex)
        {
            Debug.WriteLine("ResizeSwapChain error: " + ex.Message);
        }
    }

    /// <summary>
    /// Builds and uploads the background grid's line-segment vertices into the GPU
    /// dynamic vertex buffer (<c>_gridVisualBuffer</c>) based on the current plot rectangle.
    /// </summary>
    private void UploadGridToVb()
    {
        // Guard clause: GPU device and context must be available.
        if (_device is null || _context is null)
            return;

        // Get the pixel bounds (Left, Top, Right, Bottom) of the inner chart plot area.
        Rect plot = GetPlotRect();
        float L = (float)plot.Left;
        float T = (float)plot.Top;
        float R = (float)plot.Right;
        float B = (float)plot.Bottom;

        // If the plot area has zero or negative dimensions, dispose any old grid buffer and bail out.
        if (R <= L || B <= T)
        {
            _gridVisualBuffer?.Dispose();
            _gridVisualBuffer = null;
            return;
        }

        // Compute total buffer size: (n + 1) vertical lines + (n + 1) horizontal lines,
        // with 2 endpoints (vertices) per line.
        int n = Math.Max(1, _gridLines);
        int lines = (n + 1) * 2;
        int verts = lines * 2;
        int sizeBytes = verts * VertexStrideBytes;

        // Allocate or grow the dynamic vertex buffer when missing or too small.
        if (_gridVisualBuffer is null || _gridVisualBuffer.Description.ByteWidth < sizeBytes)
        {
            _gridVisualBuffer?.Dispose();
            _gridVisualBuffer = _device.CreateBuffer(new BufferDescription(
                (uint)sizeBytes,
                BindFlags.VertexBuffer,
                ResourceUsage.Dynamic,
                CpuAccessFlags.Write));
        }

        // Map the dynamic GPU buffer into CPU memory (`WriteDiscard` tells the driver we will
        // overwrite every byte so it doesn't have to wait on prior GPU reads).
        var box = _context.Map(_gridVisualBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        // `unsafe` enables raw C-style pointer arithmetic (`float*`) for zero-overhead vertex writes.
        unsafe
        {
            float* v = (float*)box.DataPointer;
            // Write n + 1 evenly spaced vertical grid lines from Top (T) to Bottom (B).
            for (int i = 0; i <= n; i++)
            {
                float x = L + i * (R - L) / n;
                *v++ = x; *v++ = T;
                *v++ = x; *v++ = B;
            }
            // Write n + 1 evenly spaced horizontal grid lines from Left (L) to Right (R).
            for (int i = 0; i <= n; i++)
            {
                float y = T + i * (B - T) / n;
                *v++ = L; *v++ = y;
                *v++ = R; *v++ = y;
            }
        }
        // Unmap so the GPU can read the newly written grid vertices.
        _context.Unmap(_gridVisualBuffer, 0);
    }

    /// <summary>
    /// Copies a <see cref="ChartConstantBuffer"/> struct from CPU memory into the GPU
    /// dynamic Constant Buffer (<c>_constBuffer</c>) so shaders receive updated parameters.
    /// </summary>
    /// <param name="cb">
    /// Read-only reference (<c>in</c> parameter modifier) to the constant buffer struct,
    /// avoiding copying the entire struct when passing it into this method.
    /// </param>
    private void WriteConstantBuffer(in ChartConstantBuffer cb)
    {
        // Guard clause: constant buffer and immediate context must be initialized.
        if (_constBuffer is null || _context is null)
            return;

        // Map with WriteDiscard and copy the struct directly via an unsafe pointer.
        var map = _context.Map(_constBuffer, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        unsafe
        {
            *(ChartConstantBuffer*)map.DataPointer = cb;
        }
        _context.Unmap(_constBuffer, 0);
    }

    /// <summary>
    /// Handles a Direct3D "device lost" event (e.g., GPU driver crash/update, TDR timeout,
    /// or monitor/adapter change) by releasing all GPU resources and keeping the render
    /// loop attached so <see cref="TryRecoverDevice"/> can rebuild everything automatically.
    /// </summary>
    private void HandleDeviceLost()
    {
        // Flag the device as lost and record the timestamp so recovery attempts are throttled.
        _deviceLost = true;
        _lastRecoveryAttemptTicks = Stopwatch.GetTimestamp();
        // Release all stale COM/Direct3D/Direct2D resources.
        Cleanup();
        // Keep the WPF CompositionTarget.Rendering callback running so RenderFrame polls for recovery.
        AttachRenderLoop(); // Keep polling CompositionTarget.Rendering to auto-recover
    }

    /// <summary>
    /// Attempts to recreate the Direct3D device, SwapChain, and rendering pipeline after
    /// a device-lost event, throttled to at most once every 250 milliseconds.
    /// </summary>
    /// <returns>
    /// <c>true</c> if the GPU device was successfully recreated and all dirty flags were reset;
    /// <c>false</c> if still waiting for the throttle interval or if recovery failed.
    /// </returns>
    private bool TryRecoverDevice()
    {
        // Cannot recover without a valid native host window handle.
        if (_hwndHost == nint.Zero)
            return false;

        // Throttle recovery attempts to once every 250 ms so we don't spin the CPU while a driver resets.
        double elapsedMs = (Stopwatch.GetTimestamp() - _lastRecoveryAttemptTicks) * 1000.0 / Stopwatch.Frequency;
        if (elapsedMs < 250.0)
            return false;

        _lastRecoveryAttemptTicks = Stopwatch.GetTimestamp();
        try
        {
            // Rebuild the D3D device, SwapChain, shaders, and backbuffer targets.
            InitializeD3D(_hwndHost);
            ResizeSwapChain();
            _deviceLost = false;
            // Force all GPU data buffers, bounds, grid, scene cache, and 2D overlays to regenerate.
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
            // Recovery failed (driver may still be restarting): clean partial state and retry next interval.
            Debug.WriteLine("GPU device recovery attempt failed (will retry): " + ex.Message);
            Cleanup();
            AttachRenderLoop();
            return false;
        }
    }

    /// <summary>
    /// Main per-frame rendering entry point called by the WPF render loop.
    /// Polls shared memory, advances viewport animations, updates the cached GPU scene
    /// texture when dirty, draws all Direct2D/DirectWrite overlays, presents the frame,
    /// and updates FPS / frame-time telemetry.
    /// </summary>
    protected virtual void RenderFrame()
    {
        // Do not render when the control or parent window is minimized or hidden.
        if (IsHostMinimizedOrHidden())
            return;

        // If the GPU device was lost, try rebuilding it before attempting any drawing.
        if (_deviceLost)
        {
            if (!TryRecoverDevice())
                return;
        }

        // Guard clause: verify all core swapchain, target view, and texture objects exist.
        if (_swapChain is null || _renderTargetView is null || _context is null
            || _backBufferTexture is null || _cachedSceneTexture is null || _cachedSceneRtv is null)
            return;

        // Check for new chart snapshots streamed over shared memory (if configured).
        PollSharedMemory();

        // Advance any smooth zoom/pan easing animation for this frame.
        if (_isAnimatingViewport)
            StepViewportAnimation();

        // Determine if the heavy GPU scene (data series or grid) needs redrawing, or if
        // we can skip rendering altogether when nothing is dirty.
        bool needsSceneRedraw = _chartDirty || _gridDirty || _sceneDirty;
        if (!_ignoreDirty && !needsSceneRedraw && !_overlayDirty)
            return;

        // Wait on DXGI's frame-latency waitable object (bounded to 16 ms) before submitting GPU work.
        WaitForNextFrameSlot(16);

        long frameStartTicks = _frameTimer.ElapsedTicks;

        try
        {
            // Upload any pending point/grid changes to GPU buffers and compute overall data bounds.
            EnsureGpuBuffers();
            GetDataBounds(out var min, out var max);

            // Only re-render the grid and series into `_cachedSceneTexture` when data/view/grid changed.
            if (needsSceneRedraw || _ignoreDirty)
            {
                RenderSceneToCache(min, max);
                _sceneDirty = false;
            }

            // Ultra-fast VRAM-to-VRAM copy of cached GPU chart scene
            _context.CopyResource(_backBufferTexture, _cachedSceneTexture);

            // If Direct2D is ready, draw crisp 2D text and interactive overlays directly onto the backbuffer.
            if (_d2dContext is not null && _d2dTargetBitmap is not null)
            {
                _d2dContext.Target = _d2dTargetBitmap;
                _d2dContext.BeginDraw();

                // Compute the currently visible data window (accounting for zoom and pan).
                GetViewBounds(min, max, out var viewMin, out var viewMax);
                // Draw plot border and X/Y axis tick labels.
                RenderOverlayWithLabels(min, max, viewMin, viewMax);
                // Draw horizontal/vertical threshold reference lines and their labels.
                RenderReferenceLines(viewMin, viewMax);
                // Draw pinned data annotations with callout cards.
                RenderAnnotations(viewMin, viewMax);

                // Optionally draw the bottom overview minimap showing the zoomed viewport window.
                if (ShowMinimap)
                    RenderMinimap(min, max, viewMin, viewMax);

                // Draw cursor crosshair and point/slice tooltip when hovering inside the plot
                // (suppressed while dragging a box-zoom or measurement band).
                if (ShowCrosshair && _isMouseInsidePlot && !_boxZoomStart.HasValue && !_measureDragging)
                    RenderCrosshairAndTooltip(viewMin, viewMax);

                // Pattern matching (`is ChartMeasurement m`): unboxes/checks nullable struct and binds `m`.
                if (_activeMeasurement is ChartMeasurement m)
                    RenderMeasurementOverlay(viewMin, viewMax, m);

                // Draw the semi-transparent selection box while the user is box-zoom dragging.
                if (_boxZoomStart is Point boxStart && _boxZoomCurrent is Point boxEnd)
                    RenderBoxZoomSelection(boxStart, boxEnd);

                // Draw the interactive series legend (and record clickable hit rectangles).
                if (ShowLegend)
                    RenderLegend(GetPlotRect());

                // Optionally draw the top-left FPS / frame-time / point-count performance HUD.
                if (ShowPerformanceOverlay)
                    RenderPerformanceHud();

                // Flush all Direct2D draw commands and detach the target bitmap before presenting.
                var endDrawResult = _d2dContext.EndDraw();
                _d2dContext.Target = null;
                if (endDrawResult.Failure)
                    endDrawResult.CheckError();
            }

            // Present immediately since CompositionTarget.Rendering is already VSync-paced by DWM
            var presentResult = _swapChain.Present(0, PresentFlags.None);
            if (presentResult.Failure)
                presentResult.CheckError();

            // Clear the overlay dirty flag now that the frame has been presented.
            _overlayDirty = false;
        }
        catch (Exception ex) when (IsDeviceLostException(ex))
        {
            // GPU device was lost mid-frame: trigger cleanup and auto-recovery.
            HandleDeviceLost();
            return;
        }
        catch (Exception ex)
        {
            Debug.WriteLine("Chart RenderFrame error: " + ex.Message);
            return;
        }

        // Measure total CPU/GPU submission time for this frame in milliseconds.
        long frameElapsedTicks = _frameTimer.ElapsedTicks - frameStartTicks;
        LastFrameTimeMs = frameElapsedTicks * 1000.0 / Stopwatch.Frequency;
        // Accumulate frames over a 400 ms sliding window to compute a stable FPS readout.
        _fpsFrameCount++;
        if (_fpsWindowTimer.ElapsedMilliseconds >= 400)
        {
            CurrentFps = _fpsFrameCount * 1000.0 / Math.Max(1.0, _fpsWindowTimer.Elapsed.TotalMilliseconds);
            _fpsFrameCount = 0;
            _fpsWindowTimer.Restart();
            // Request an overlay-only redraw so the HUD shows the updated FPS number.
            if (ShowPerformanceOverlay)
                _overlayDirty = true;
        }
    }

    /// <summary>
    /// Polls an optional memory-mapped shared memory region (<see cref="SharedMemoryName"/>)
    /// for incoming <see cref="ChartItem"/> snapshots produced by an external process,
    /// attaching/reattaching automatically with a 500 ms retry cooldown on failure.
    /// </summary>
    private void PollSharedMemory()
    {
        // Guard clause: nothing to poll unless a shared memory name has been configured.
        string? memName = SharedMemoryName;
        if (string.IsNullOrWhiteSpace(memName))
            return;

        // If not currently attached, try attaching at most once every 500 ms.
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

        // Attempt a non-blocking snapshot read (4 ms mutex timeout) so rendering stays responsive.
        ChartItem[] items;
        try
        {
            if (!_sharedChartDataReader.TryReadSnapshot(out items, mutexTimeoutMs: 4))
                return;
        }
        catch (Exception ex)
        {
            // Shared memory handle broke or closed: dispose reader and schedule an auto-reattach.
            Debug.WriteLine($"Shared chart memory read failed (will auto-reattach): {ex.Message}");
            _sharedChartDataReader.Dispose();
            _sharedChartDataReader = null;
            _lastSharedMemRetryTicks = Stopwatch.GetTimestamp();
            return;
        }

        // Push the new items into ChartItemCollection using the fastest batch replacement path available.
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

    /// <summary>
    /// Renders the static/semi-static chart layers (background clear, gridlines, and all
    /// visible GPU data series) into the off-screen cached scene texture (<c>_cachedSceneRtv</c>).
    /// </summary>
    /// <param name="dataMin">Minimum (X, Y) values across the entire dataset.</param>
    /// <param name="dataMax">Maximum (X, Y) values across the entire dataset.</param>
    private void RenderSceneToCache(Vector2 dataMin, Vector2 dataMax)
    {
        // Guard clause: context, off-screen render target, and constant buffer must exist.
        if (_context is null || _cachedSceneRtv is null || _constBuffer is null)
            return;

        // Calculate the visible (zoomed/panned) data bounds and the inner pixel plot rectangle.
        GetViewBounds(dataMin, dataMax, out var viewMin, out var viewMax);
        Rect plot = GetPlotRect();

        // Bind the off-screen cached scene RenderTargetView and clear it to the theme's background color.
        _context.OMSetRenderTargets(_cachedSceneRtv);
        Vector4 clear = RenderResource.Instance.ClearColor;
        _context.ClearRenderTargetView(_cachedSceneRtv, new Color4(clear.X, clear.Y, clear.Z, clear.W));

        // Bind the shared Rasterizer, Alpha Blend, and Viewport states for all GPU passes.
        _context.RSSetState(_rasterizerState);
        _context.OMSetBlendState(_blend);
        _context.RSSetViewports(_singleViewport);

        // Populate the baseline Constant Buffer with viewport coordinates, colors, and default sizes.
        // `??` (null-coalescing operator) falls back to `viewMin.Y` if `BaselineY` is null.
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

        // Pass 1: Draw the background grid using the traditional vertex buffer (`_gridVisualBuffer`).
        if (ShowGrid && _gridVisualBuffer is not null)
        {
            WriteConstantBuffer(in cb);
            // Set scissor rect to the full backbuffer while drawing grid lines.
            _singleScissorRect[0] = new RawRect(0, 0, _backbufferWidth, _backbufferHeight);
            _context.RSSetScissorRects(_singleScissorRect);

            // Configure the Input Assembler (IA) stage for 2D position vertices as line pairs (`LineList`).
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

        // Compute integer pixel bounds of the plot rectangle for the GPU Scissor Test.
        int clipLeft = Math.Clamp((int)Math.Floor(plot.Left), 0, _backbufferWidth);
        int clipTop = Math.Clamp((int)Math.Floor(plot.Top), 0, _backbufferHeight);
        int clipRight = Math.Clamp((int)Math.Ceiling(plot.Right), clipLeft, _backbufferWidth);
        int clipBottom = Math.Clamp((int)Math.Ceiling(plot.Bottom), clipTop, _backbufferHeight);

        // Pass 2: Clip strictly to the plot area and render all visible chart series.
        int totalRenderedPoints = 0;
        if (clipRight > clipLeft && clipBottom > clipTop)
        {
            _singleScissorRect[0] = new RawRect(clipLeft, clipTop, clipRight, clipBottom);
            _context.RSSetScissorRects(_singleScissorRect);
            totalRenderedPoints = DrawAllSeries(ref cb, viewMin, viewMax, plot);
        }

        // Save point count for the performance HUD display.
        LastRenderedPointCount = totalRenderedPoints;
    }

    /// <summary>
    /// Iterates through every registered data series in draw order, selects only the
    /// visible X-range on the GPU buffer, binds its <c>StructuredBuffer</c> ShaderResourceView (SRV),
    /// and dispatches the appropriate shader pass for that series type.
    /// </summary>
    /// <param name="cb">Constant buffer struct passed by <c>ref</c> so per-series overrides update it in place.</param>
    /// <param name="viewMin">Visible minimum (X, Y) data coordinates.</param>
    /// <param name="viewMax">Visible maximum (X, Y) data coordinates.</param>
    /// <param name="plot">Inner plot area rectangle in pixels.</param>
    /// <returns>Total number of visible data points submitted to the GPU across all series.</returns>
    private int DrawAllSeries(ref ChartConstantBuffer cb, Vector2 viewMin, Vector2 viewMax, Rect plot)
    {
        // Guard clause: immediate context must be valid.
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
        // (Vertex shaders read data points directly from StructuredBuffer SRVs via SV_VertexID / SV_InstanceID.)
        _context.IASetInputLayout(null);
        _context.VSSetConstantBuffers(0, _singleConstBuffer);
        _context.PSSetConstantBuffers(0, _singleConstBuffer);

        int barSeriesOrdinal = 0;
        int totalPointsDrawn = 0;
        // If no explicit BaselineY is set, anchor baseline at Y=0 when zero is visible, otherwise at viewMin.Y.
        float defaultBaseline = BaselineY ?? (viewMin.Y <= 0f && viewMax.Y >= 0f ? 0f : viewMin.Y);

        for (int colorIndex = 0; colorIndex < _seriesDrawOrder.Count; colorIndex++)
        {
            string key = _seriesDrawOrder[colorIndex];
            // Skip series toggled off by the user in the legend.
            if (IsSeriesHidden(key))
                continue;

            // Skip missing or empty series buffers.
            if (!_seriesGpuData.TryGetValue(key, out var series) || series.Count == 0)
                continue;

            // Binary-search/cull to just the slice of points overlapping [viewMin.X, viewMax.X].
            series.SelectVisibleRange(viewMin.X, viewMax.X, out int startVertex, out int count);
            if (count <= 0)
                continue;

            totalPointsDrawn += count;

            // Resolve per-series styling overrides, falling back to control-level defaults (`??`).
            ChartSeries? bound = series.BoundSeries;
            ChartSeriesType seriesType = bound?.ChartType ?? ChartType;
            Vector4 color = bound?.Color ?? RenderResource.Instance.GetSeriesVectorColor(colorIndex);
            float thickness = bound?.LineThickness ?? LineThickness;
            LineStyle lineStyle = bound?.LineStyle ?? LineStyle;
            MarkerShape markerShape = bound?.MarkerShape ?? MarkerShape;
            float markerSize = bound?.MarkerSize ?? MarkerSize;
            float fillOpacity = bound?.FillOpacity ?? FillOpacity;

            // Highlight hovered legend series subtly
            // (Dim non-hovered series alpha channel W to 25% so the hovered series stands out.)
            if (_hoveredLegendKey is not null && !string.Equals(_hoveredLegendKey, key, StringComparison.Ordinal))
                color.W *= 0.25f;

            // Update constant buffer fields for this specific series.
            cb.PrimaryColor = color;
            cb.LineThickness = thickness;
            cb.MarkerSize = markerSize;
            cb.StartIndex = (uint)startVertex;
            cb.PointCount = (uint)count;
            cb.FillOpacity = Math.Clamp(fillOpacity, 0.02f, 1f);
            cb.BaselineY = defaultBaseline;

            // Bind the series' GPU StructuredBuffer (points SRV) to Vertex Shader slot t0.
            _singleSrv[0] = series.PointsSrv;
            _context.VSSetShaderResources(0, _singleSrv);

            // Dispatch the GPU draw calls matching the series chart type.
            switch (seriesType)
            {
                case ChartSeriesType.Line:
                    // Draw connected line segments, plus optional scatter markers on top.
                    DrawLineSeries(ref cb, count, thickness, lineStyle);
                    if ((bound?.ShowMarkers == true && count <= 25_000) || count == 1)
                        DrawScatterPass(ref cb, count, markerShape);
                    break;

                case ChartSeriesType.Area:
                    // Draw filled translucent quad strips between consecutive points and BaselineY, then stroke the top edge.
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
                    // Draw staircase lines: each data interval expands to 2 thick segments (horizontal + vertical).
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
                    // Draw filled step-area rectangles first, then draw the step-line outline on top.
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
                    // Draw an instanced marker quad at every point.
                    DrawScatterPass(ref cb, count, markerShape);
                    break;

                case ChartSeriesType.Bar:
                    // Draw instanced vertical bars with automatic side-by-side grouping offset.
                    DrawBarPass(ref cb, count, plot, visibleBarSeriesCount, barSeriesOrdinal++);
                    break;

                case ChartSeriesType.Stem:
                    // Draw vertical stems from BaselineY to each point, capped with a scatter marker.
                    cb.StyleFlags = 0u;
                    WriteConstantBuffer(in cb);
                    _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
                    _context.VSSetShader(_stemVertexShader);
                    _context.PSSetShader(_lineThickPixelShader);
                    _context.DrawInstanced(4, (uint)count, 0, 0);
                    DrawScatterPass(ref cb, count, markerShape);
                    break;

                case ChartSeriesType.Spline:
                    // Draw smooth curved segments by subdividing each interval on the GPU.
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
                    // Draw shaded band between upper (PointsSrv at t0) and lower (LowValuesSrv at t1) curves.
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
                            // Unbind slot t1 (`null!` uses the null-forgiving operator for the pre-allocated array).
                            _dualSrvs[1] = null!;
                            _context.VSSetShaderResources(0, _dualSrvs);
                        }
                        // Outline the primary curve along the range band.
                        DrawLineSeries(ref cb, count, thickness, lineStyle);
                    }
                    else if (count == 1)
                    {
                        DrawScatterPass(ref cb, count, markerShape);
                    }
                    break;
            }
        }

        // Unbind Vertex Shader SRV slot t0 so buffers are not kept bound across frames.
        _singleSrv[0] = null!;
        _context.VSSetShaderResources(0, _singleSrv);
        return totalPointsDrawn;
    }

    /// <summary>
    /// Dispatches either a fast hardware <c>LineStrip</c> pass (for 1px solid lines) or an
    /// instanced quad-strip pass (for thick, dashed, or dotted lines with anti-aliased edges).
    /// </summary>
    /// <param name="cb">Constant buffer struct passed by <c>ref</c>.</param>
    /// <param name="count">Number of visible points to connect.</param>
    /// <param name="thickness">Stroke width in pixels.</param>
    /// <param name="lineStyle">Line dash pattern (Solid, Dashed, Dotted, etc.).</param>
    private void DrawLineSeries(ref ChartConstantBuffer cb, int count, float thickness, LineStyle lineStyle)
    {
        // Need at least 2 points to form a line segment.
        if (_context is null || count < 2)
            return;

        if (thickness <= 1.05f && lineStyle == LineStyle.Solid)
        {
            // Fast path: 1-pixel solid line rendered directly as a LineStrip.
            WriteConstantBuffer(in cb);
            _context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
            _context.VSSetShader(_lineThinVertexShader);
            _context.PSSetShader(_colorPixelShader);
            _context.Draw((uint)count, 0);
        }
        else
        {
            // Thick/styled path: pack lineStyle into upper byte of StyleFlags and extrude a
            // 4-vertex TriangleStrip quad per segment via instanced drawing.
            cb.StyleFlags = ((uint)lineStyle) << 8;
            WriteConstantBuffer(in cb);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            _context.VSSetShader(_lineThickVertexShader);
            _context.PSSetShader(_lineThickPixelShader);
            _context.DrawInstanced(4, (uint)(count - 1), 0, 0);
        }
    }

    /// <summary>
    /// Renders scatter plot markers by instancing one 4-vertex billboard quad per visible point,
    /// letting <c>_scatterPixelShader</c> rasterize the chosen <paramref name="shape"/>.
    /// </summary>
    /// <param name="cb">Constant buffer struct passed by <c>ref</c>.</param>
    /// <param name="count">Number of visible markers to draw.</param>
    /// <param name="shape">Marker geometry (circle, square, diamond, triangle, etc.).</param>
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

    /// <summary>
    /// Computes pixel bar widths and horizontal group offsets when multiple bar series share
    /// the chart, then renders one 4-vertex instanced quad per bar.
    /// </summary>
    /// <param name="cb">Constant buffer struct passed by <c>ref</c>.</param>
    /// <param name="count">Number of visible bars in this series.</param>
    /// <param name="plot">Plot rectangle in pixels, used to calculate available slot width.</param>
    /// <param name="barGroupCount">Total number of visible bar series in the chart.</param>
    /// <param name="barOrdinal">Zero-based index of this bar series within the group.</param>
    private void DrawBarPass(ref ChartConstantBuffer cb, int count, Rect plot, int barGroupCount, int barOrdinal)
    {
        if (_context is null || count <= 0)
            return;

        // Divide plot width evenly by point count, reserve BarWidthFraction for bars vs gaps,
        // and split that group width across all visible bar series.
        float slotWidthPx = (float)(plot.Width / Math.Max(1, count));
        float groupWidthPx = slotWidthPx * Math.Clamp(BarWidthFraction, 0.1f, 0.98f);
        float singleBarWidthPx = Math.Clamp(groupWidthPx / Math.Max(1, barGroupCount), 1.5f, 48f);
        // Center the group of bars around each point's X coordinate.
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

    // `#region` / `#endregion` lets editors collapse related methods into one named section.
    #region Direct2D Overlays (Axes, Reference Lines, Annotations, Crosshair, Measurement, Legend, Minimap, HUD)
    /// <summary>
    /// Returns the single reusable Direct2D <see cref="ID2D1SolidColorBrush"/> (<c>_scratchBrush</c>)
    /// after updating its RGBA color to <paramref name="color"/>. Avoids allocating a new GPU brush
    /// object for every annotation, reference line, or tooltip swatch each frame.
    /// </summary>
    /// <param name="color">RGBA color components normalized from 0.0 to 1.0.</param>
    /// <returns>The updated reusable Direct2D solid-color brush.</returns>
    private ID2D1SolidColorBrush GetScratchBrush(Vector4 color)
    {
        var c4 = new Color4(color.X, color.Y, color.Z, color.W);
        // `_d2dContext!` uses the null-forgiving operator (`!`) because callers already checked `_d2dContext is not null`.
        if (_scratchBrush is null)
            _scratchBrush = _d2dContext!.CreateSolidColorBrush(c4);
        else
            _scratchBrush.Color = c4;
        return _scratchBrush;
    }

    /// <summary>
    /// Looks up a named Direct2D <see cref="ID2D1SolidColorBrush"/> in <c>_brushesCache</c>,
    /// creating and caching it on first use for the given <paramref name="key"/> and <paramref name="color"/>.
    /// </summary>
    /// <param name="key">Semantic brush identifier from <see cref="BrushesEnum"/>.</param>
    /// <param name="color">RGBA color to assign if the brush is not yet cached.</param>
    /// <returns>The cached Direct2D solid-color brush.</returns>
    private ID2D1SolidColorBrush GetOrCreateBrush(BrushesEnum key, Vector4 color)
    {
        // `out var brush` declares `brush` inline and receives the cached instance if found.
        if (!_brushesCache.TryGetValue(key, out var brush))
        {
            brush = _d2dContext!.CreateSolidColorBrush(new Color4(color.X, color.Y, color.Z, color.W));
            _brushesCache[key] = brush;
        }
        return brush;
    }

    /// <summary>
    /// Lazily allocates and caches an array of Direct2D solid-color brushes matching
    /// the theme's palette (<see cref="RenderResource.LineColors"/>) for drawing legend swatches.
    /// </summary>
    /// <returns>Array of Direct2D brushes indexed by series color index.</returns>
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

    /// <summary>
    /// Draws the plot border rectangle and the evenly spaced X-axis and Y-axis tick labels
    /// around the plot area using Direct2D and DirectWrite.
    /// </summary>
    /// <param name="dataMin">Full dataset minimum (X, Y).</param>
    /// <param name="dataMax">Full dataset maximum (X, Y).</param>
    /// <param name="viewMin">Visible viewport minimum (X, Y).</param>
    /// <param name="viewMax">Visible viewport maximum (X, Y).</param>
    private void RenderOverlayWithLabels(Vector2 dataMin, Vector2 dataMax, Vector2 viewMin, Vector2 viewMax)
    {
        if (_d2dContext is null || _d2dTargetBitmap is null)
            return;

        // Draw the 1px crisp border framing the inner plot area.
        Rect plot = GetPlotRect();
        var plotRectF = new RawRectF((float)plot.Left, (float)plot.Top, (float)plot.Right, (float)plot.Bottom);
        var borderBrush = GetOrCreateBrush(BrushesEnum.PlotBorder, RenderResource.Instance.PlotBorderColor);
        _d2dContext.DrawRectangle(plotRectF, borderBrush, 1f);

        // Fetch axis text brush and ensure DirectWrite text formats are ready.
        var brushText = GetOrCreateBrush(BrushesEnum.Text, RenderResource.Instance.AxisTextColor);
        if (_labelFormat is null || _yLabelFormat is null)
            return;

        var xFormat = XValueDisplayFormat;
        var yFormat = YValueDisplayFormat;

        // Choose tick counts proportional to plot pixel width/height (clamped to keep labels readable).
        int xSteps = Math.Clamp((int)(plot.Width / 120d), 3, 10);
        int ySteps = Math.Clamp((int)(plot.Height / 55d), 3, 8);
        double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
        double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);

        // Draw X-axis tick labels evenly across the bottom of the plot rectangle.
        for (int i = 0; i <= xSteps; i++)
        {
            float norm = i / (float)xSteps;
            float xVal = viewMin.X + norm * (viewMax.X - viewMin.X);
            float x = (float)(plot.Left + norm * plot.Width);

            // Add `_chartXOrigin` back so relative GPU coordinates display as true data/time values.
            string xLabel = xFormat is not null
                ? xFormat.DataToText(_chartXOrigin + xVal, xSpan)
                : (_chartXOrigin + xVal).ToString(xSpan < 2d ? "0.###" : "0.#");

            // Clamp label box horizontally so edge labels never clip off the control bounds.
            float labelLeft = Math.Clamp(x - 52f, 2f, Math.Max(2f, _backbufferWidth - 106f));
            _d2dContext.DrawText(
                xLabel,
                _labelFormat,
                new RawRectF(labelLeft, (float)plot.Bottom + 8f, labelLeft + 104f, (float)plot.Bottom + 28f),
                brushText);
        }

        // Draw Y-axis tick labels evenly from bottom (`norm = 0`) to top (`norm = 1`).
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

    /// <summary>
    /// Draws horizontal and vertical threshold/marker reference lines (<c>_referenceLines</c>)
    /// across the plot area along with optional text label pills.
    /// </summary>
    /// <param name="viewMin">Visible viewport minimum (X, Y).</param>
    /// <param name="viewMax">Visible viewport maximum (X, Y).</param>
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
                // Skip horizontal reference lines outside the current Y viewport.
                if (line.Value < viewMin.Y || line.Value > viewMax.Y)
                    continue;
                // Convert data Y coordinate to screen pixel Y and draw across the full plot width.
                Point pt = _screenPixelMath.DataToPixel(viewMin.X, (float)line.Value, viewMin, viewMax, plot);
                float y = (float)pt.Y;
                _d2dContext.DrawLine(new Vector2((float)plot.Left, y), new Vector2((float)plot.Right, y), brush, line.Thickness, strokeStyle);

                // Draw an optional background pill + text label just above the left side of the line.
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
                // Convert absolute X value into chart-relative coordinates and skip if off-screen.
                double relX = line.Value - _chartXOrigin;
                if (relX < viewMin.X || relX > viewMax.X)
                    continue;
                // Convert relative X to screen pixel X and draw from plot top to plot bottom.
                Point pt = _screenPixelMath.DataToPixel(relX, viewMin.Y, viewMin, viewMax, plot);
                float x = (float)pt.X;
                _d2dContext.DrawLine(new Vector2(x, (float)plot.Top), new Vector2(x, (float)plot.Bottom), brush, line.Thickness, strokeStyle);

                // Draw an optional background pill + text label near the top of the vertical line.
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

    /// <summary>
    /// Draws pinned data annotations (<c>_annotations</c>) as ringed target dots with a
    /// leader line and a clamped callout card displaying the title and optional subtitle.
    /// </summary>
    /// <param name="viewMin">Visible viewport minimum (X, Y).</param>
    /// <param name="viewMax">Visible viewport maximum (X, Y).</param>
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
            // Map the annotation's (X, Y) data point to screen pixels; skip if outside the plot box.
            Point pt = _screenPixelMath.DataToPixel(ann.X - _chartXOrigin, ann.Y, viewMin, viewMax, plot);
            if (!plot.Contains(pt))
                continue;

            // Draw the filled inner dot and outer ring at the pinned data point.
            var pinBrush = GetScratchBrush(ann.Color);
            var center = new Vector2((float)pt.X, (float)pt.Y);
            _d2dContext.FillEllipse(new Ellipse(center, 5.5f, 5.5f), pinBrush);
            _d2dContext.DrawEllipse(new Ellipse(center, 8.5f, 8.5f), pinBrush, 1.2f);

            // Format the callout text (one or two lines) and clamp the card inside the plot rectangle.
            string text = string.IsNullOrEmpty(ann.Subtitle) ? ann.Title : $"{ann.Title}\n{ann.Subtitle}";
            float boxW = 156f;
            float boxH = string.IsNullOrEmpty(ann.Subtitle) ? 24f : 38f;
            float bx = Math.Clamp((float)pt.X + 10f, (float)plot.Left + 4f, Math.Max((float)plot.Left + 4f, (float)plot.Right - boxW - 4f));
            float by = Math.Clamp((float)pt.Y - boxH - 10f, (float)plot.Top + 4f, Math.Max((float)plot.Top + 4f, (float)plot.Bottom - boxH - 4f));

            // Draw the connecting leader line, card fill, colored border, and callout text.
            var rect = new RawRectF(bx, by, bx + boxW, by + boxH);
            _d2dContext.DrawLine(center, new Vector2(bx, by + boxH), pinBrush, 1f);
            _d2dContext.FillRectangle(rect, tipBg);
            _d2dContext.DrawRectangle(rect, pinBrush, 1.2f);
            _d2dContext.DrawText(text, _smallFormat, new RawRectF(rect.Left + 6f, rect.Top + 4f, rect.Right - 6f, rect.Bottom - 2f), tipText);
        }
    }

    /// <summary>
    /// Draws the dashed mouse crosshair lines, live X/Y coordinate axis pills along the
    /// plot edges, and either a multi-series vertical-slice tooltip or a single-point tooltip.
    /// </summary>
    /// <param name="viewMin">Visible viewport minimum (X, Y).</param>
    /// <param name="viewMax">Visible viewport maximum (X, Y).</param>
    private void RenderCrosshairAndTooltip(Vector2 viewMin, Vector2 viewMax)
    {
        if (_d2dContext is null)
            return;

        Rect plot = GetPlotRect();
        float mx = (float)_lastMousePosition.X;
        float my = (float)_lastMousePosition.Y;

        // Draw dashed vertical and horizontal crosshair lines intersecting at the cursor.
        var crosshairBrush = GetOrCreateBrush(BrushesEnum.Crosshair, RenderResource.Instance.CrosshairColor);
        _d2dContext.DrawLine(new Vector2(mx, (float)plot.Top), new Vector2(mx, (float)plot.Bottom), crosshairBrush, 1f, _dashedStrokeStyle);
        _d2dContext.DrawLine(new Vector2((float)plot.Left, my), new Vector2((float)plot.Right, my), crosshairBrush, 1f, _dashedStrokeStyle);

        // Draw highlighted X and Y coordinate pills pinned to the axis margins at the cursor position.
        if (_labelFormat is not null && _yLabelFormat is not null)
        {
            var pillBg = GetOrCreateBrush(BrushesEnum.AxisPillFill, RenderResource.Instance.AxisPillFillColor);
            var pillText = GetOrCreateBrush(BrushesEnum.TooltipBackground, new Vector4(1f, 1f, 1f, 1f));

            // Map mouse X pixel back to data X coordinate (adding `_chartXOrigin` for true display value).
            double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
            double xVal = _chartXOrigin + viewMin.X + ((mx - plot.Left) / Math.Max(1d, plot.Width)) * xSpan;
            // `?.` safely invokes DataToText if XValueDisplayFormat is non-null; `??` falls back to numeric formatting.
            string xText = XValueDisplayFormat?.DataToText(xVal, xSpan) ?? xVal.ToString("0.##");
            float pillLeft = Math.Clamp(mx - 50f, 2f, Math.Max(2f, _backbufferWidth - 102f));
            var xPill = new RawRectF(pillLeft, (float)plot.Bottom + 5f, pillLeft + 100f, (float)plot.Bottom + 27f);
            _d2dContext.FillRectangle(xPill, pillBg);
            _d2dContext.DrawText(xText, _labelFormat, new RawRectF(xPill.Left, xPill.Top + 2f, xPill.Right, xPill.Bottom), pillText);

            // Map mouse Y pixel back to data Y coordinate (screen Y increases downward, so subtract from viewMax.Y).
            double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);
            double yVal = viewMax.Y - ((my - plot.Top) / Math.Max(1d, plot.Height)) * ySpan;
            string yText = YValueDisplayFormat?.DataToText(yVal, ySpan) ?? yVal.ToString("0.##");
            float pillTop = Math.Clamp(my - 10f, 2f, Math.Max(2f, _backbufferHeight - 22f));
            var yPill = new RawRectF(3f, pillTop, (float)plot.Left - 4f, pillTop + 20f);
            _d2dContext.FillRectangle(yPill, pillBg);
            _d2dContext.DrawText(yText, _yLabelFormat, new RawRectF(yPill.Left, yPill.Top, yPill.Right - 4f, yPill.Bottom), pillText);
        }

        // Choose between the vertical-slice multi-series tooltip or the nearest single-point tooltip.
        if (CrosshairSnapMode == CrosshairSnapMode.VerticalSliceAllSeries && _activeSliceHits.Count > 0)
        {
            RenderMultiSeriesTooltip(viewMin, viewMax, plot);
        }
        else if (_hoveredHit is ChartPointHit hit)
        {
            RenderSinglePointTooltip(viewMin, viewMax, plot, hit);
        }
    }

    /// <summary>
    /// Draws a snapped highlight dot on each visible series at the active vertical X slice
    /// and renders a unified tooltip card listing up to 8 series values at that X coordinate.
    /// </summary>
    /// <param name="viewMin">Visible viewport minimum (X, Y).</param>
    /// <param name="viewMax">Visible viewport maximum (X, Y).</param>
    /// <param name="plot">Inner plot rectangle in pixels.</param>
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

            // Draw a soft translucent halo (28% alpha) under a solid center dot in the series color.
            var c = hit.SeriesColor;
            var center = new Vector2((float)pt.X, (float)pt.Y);
            _d2dContext.FillEllipse(new Ellipse(center, 8f, 8f), GetScratchBrush(new Vector4(c.X, c.Y, c.Z, 0.28f)));
            _d2dContext.FillEllipse(new Ellipse(center, 4f, 4f), GetScratchBrush(new Vector4(c.X, c.Y, c.Z, 1f)));
        }

        // Cap visible tooltip rows at 8 so the card stays compact even with many series.
        int maxRows = Math.Min(8, _activeSliceHits.Count);
        double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
        double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);
        string headerX = XValueDisplayFormat?.DataToText(_activeSliceHits[0].X, xSpan)
            ?? _activeSliceHits[0].X.ToString("0.###");

        const float rowH = 18f;
        const float boxW = 228f;
        float boxH = 26f + maxRows * rowH + 8f;

        // Flip tooltip to the left of the cursor if placing it on the right would overflow the plot edge.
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

        // Paint card background, border, and X-value header row.
        _d2dContext.FillRectangle(tipRect, tipBg);
        _d2dContext.DrawRectangle(tipRect, tipBorder, 1f);
        _d2dContext.DrawText(headerX, _tooltipLabelFormat, new RawRectF(tipLeft + 10f, tipTop + 5f, tipLeft + boxW - 10f, tipTop + 23f), mutedText);

        // Render each series row with a colored square swatch, truncated name, and formatted Y value.
        for (int i = 0; i < maxRows; i++)
        {
            ChartPointHit hit = _activeSliceHits[i];
            float ry = tipTop + 25f + i * rowH;
            var c = hit.SeriesColor;
            var swatch = GetScratchBrush(new Vector4(c.X, c.Y, c.Z, 1f));
            _d2dContext.FillRectangle(new RawRectF(tipLeft + 10f, ry + 4f, tipLeft + 18f, ry + 12f), swatch);

            string label = string.IsNullOrEmpty(hit.SeriesKey) ? "Series" : hit.SeriesKey;
            // C# range operator (`label[..13]`) takes the first 13 characters when truncating long names.
            if (label.Length > 14) label = label[..13] + "…";
            string yText = YValueDisplayFormat?.DataToText(hit.Y, ySpan) ?? hit.Y.ToString("0.##");
            _d2dContext.DrawText($"{label}: {yText}", _smallFormat, new RawRectF(tipLeft + 24f, ry, tipLeft + boxW - 8f, ry + rowH), tipText);
        }
    }

    /// <summary>
    /// Highlights the single nearest hovered data point with an orange halo and displays
    /// a compact card with its X value, Y value, and series name.
    /// </summary>
    /// <param name="viewMin">Visible viewport minimum (X, Y).</param>
    /// <param name="viewMax">Visible viewport maximum (X, Y).</param>
    /// <param name="plot">Inner plot rectangle in pixels.</param>
    /// <param name="hit">The hovered point hit metadata.</param>
    private void RenderSinglePointTooltip(Vector2 viewMin, Vector2 viewMax, Rect plot, ChartPointHit hit)
    {
        if (_d2dContext is null || _tooltipLabelFormat is null)
            return;

        // Convert the hit point from data coordinates to pixels and skip if off-screen.
        Point hp = _screenPixelMath.DataToPixel(hit.X - _chartXOrigin, hit.Y, viewMin, viewMax, plot);
        if (!plot.Contains(hp))
            return;

        var tipBg = GetOrCreateBrush(BrushesEnum.TooltipFill, RenderResource.Instance.TooltipFillColor);
        var tipText = GetOrCreateBrush(BrushesEnum.TooltipText, RenderResource.Instance.TooltipTextColor);
        var borderBrush = GetOrCreateBrush(BrushesEnum.PlotBorder, RenderResource.Instance.PlotBorderColor);
        var markerHalo = GetOrCreateBrush(BrushesEnum.MarkerHalo, new Vector4(1f, 0.65f, 0.1f, 0.30f));
        var markerBrush = GetOrCreateBrush(BrushesEnum.MarkerFill, new Vector4(1f, 0.60f, 0.10f, 1f));

        // Draw the concentric outer halo and inner highlight dot over the point.
        var center = new Vector2((float)hp.X, (float)hp.Y);
        _d2dContext.FillEllipse(new Ellipse(center, 10f, 10f), markerHalo);
        _d2dContext.FillEllipse(new Ellipse(center, 5f, 5f), markerBrush);

        // Format multi-line tooltip text using string interpolation (`$"..."`).
        double xSpan = Math.Max(0d, viewMax.X - viewMin.X);
        double ySpan = Math.Max(0d, viewMax.Y - viewMin.Y);
        string xName = XValueDisplayFormat?.Label ?? "X";
        string yName = YValueDisplayFormat?.Label ?? "Y";
        string xLabel = XValueDisplayFormat?.DataToText(hit.X, xSpan) ?? hit.X.ToString("0.###");
        string yLabel = YValueDisplayFormat?.DataToText(hit.Y, ySpan) ?? hit.Y.ToString("0.###");
        string tip = $"{xName}: {xLabel}\n{yName}: {yLabel}\nSeries: {hit.SeriesKey}";

        // Position the card next to the point, flipping left near the right edge and clamping inside the window.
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

    /// <summary>
    /// Draws the interactive click-drag measurement overlay: a shaded bounding band,
    /// dashed diagonal vector between start and end points, endpoint dots, and a HUD card
    /// reporting ΔX (duration or numeric delta), ΔY, percent change, and slope.
    /// </summary>
    /// <param name="viewMin">Visible viewport minimum (X, Y).</param>
    /// <param name="viewMax">Visible viewport maximum (X, Y).</param>
    /// <param name="m">Active measurement start/end coordinates and computed deltas.</param>
    private void RenderMeasurementOverlay(Vector2 viewMin, Vector2 viewMax, ChartMeasurement m)
    {
        if (_d2dContext is null || _smallFormat is null)
            return;

        // Convert start and end data points to pixel coordinates and clamp them to the plot box.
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

        // Draw the shaded measurement rectangle, dashed diagonal vector, and endpoint markers.
        var bandRect = new RawRectF(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
        _d2dContext.FillRectangle(bandRect, fill);
        _d2dContext.DrawRectangle(bandRect, accent, 1f);
        _d2dContext.DrawLine(new Vector2(x0, y0), new Vector2(x1, y1), accent, 1.8f, _dashedStrokeStyle);
        _d2dContext.FillEllipse(new Ellipse(new Vector2(x0, y0), 4.5f, 4.5f), accent);
        _d2dContext.FillEllipse(new Ellipse(new Vector2(x1, y1), 4.5f, 4.5f), accent);

        // Format ΔX as a human-readable time duration when the X axis is a TimeAxis, or signed number otherwise.
        // The 3-part format string (`+0.###;-0.###;0`) formats positive, negative, and zero values explicitly.
        string dxText = XValueDisplayFormat is Axes.TimeAxis
            ? FormatDuration(m.DeltaX)
            : $"{m.DeltaX:+0.###;-0.###;0}";
        string dyText = $"{m.DeltaY:+0.###;-0.###;0}";
        string pctText = Math.Abs(m.StartY) > 1e-6f ? $" ({m.PercentChange:+0.0;-0.0;0.0}%)" : string.Empty;
        string summary = $"ΔX: {dxText}   ΔY: {dyText}{pctText}\nSlope: {m.Slope:0.####}/unit";

        // Center the summary HUD card horizontally over the measurement band and clamp inside the plot.
        const float hudW = 248f;
        const float hudH = 40f;
        float hx = Math.Clamp((x0 + x1 - hudW) * 0.5f, (float)plot.Left + 6f, Math.Max((float)plot.Left + 6f, (float)plot.Right - hudW - 6f));
        float hy = Math.Clamp(Math.Min(y0, y1) - hudH - 8f, (float)plot.Top + 6f, Math.Max((float)plot.Top + 6f, (float)plot.Bottom - hudH - 6f));
        var hudRect = new RawRectF(hx, hy, hx + hudW, hy + hudH);

        _d2dContext.FillRectangle(hudRect, tipBg);
        _d2dContext.DrawRectangle(hudRect, accent, 1.2f);
        _d2dContext.DrawText(summary, _smallFormat, new RawRectF(hudRect.Left + 8f, hudRect.Top + 5f, hudRect.Right - 6f, hudRect.Bottom - 4f), tipText);
    }

    /// <summary>
    /// Formats a signed number of seconds into a compact signed duration string
    /// (e.g., <c>+12.5s</c>, <c>-01:23:45</c>, or <c>+2d 04:10:00</c>).
    /// Declared <c>static</c> because it uses only its input parameter and needs no instance state.
    /// </summary>
    /// <param name="seconds">Signed elapsed duration in seconds.</param>
    /// <returns>Human-readable signed duration string.</returns>
    private static string FormatDuration(double seconds)
    {
        double abs = Math.Abs(seconds);
        string sign = seconds < 0 ? "-" : "+";
        if (abs < 60d) return $"{sign}{abs:0.##}s";
        TimeSpan ts = TimeSpan.FromSeconds(abs);
        if (ts.TotalHours >= 24) return $"{sign}{(int)ts.TotalDays}d {ts.Hours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
        return $"{sign}{(int)ts.TotalHours:D2}:{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    /// <summary>
    /// Draws the semi-transparent marquee rectangle shown while the user drags to box-zoom.
    /// </summary>
    /// <param name="start">Drag start position in pixels.</param>
    /// <param name="end">Current drag position in pixels.</param>
    private void RenderBoxZoomSelection(Point start, Point end)
    {
        if (_d2dContext is null)
            return;

        // Normalize coordinates with Min/Max so dragging in any direction produces a valid rectangle.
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

    /// <summary>
    /// Draws the top-right interactive series legend (up to 12 series rows), highlights any
    /// hovered row, shows filled vs. hollow swatches for visible vs. hidden series, and
    /// records each row's pixel rectangle in <c>_legendHitRects</c> for mouse hit-testing.
    /// </summary>
    /// <param name="plot">Inner plot rectangle in pixels.</param>
    private void RenderLegend(Rect plot)
    {
        // Reset clickable legend row hit-boxes each frame so they stay synced with current layout.
        _legendHitRects.Clear();
        if (_d2dContext is null || _tooltipLabelFormat is null || _seriesDrawOrder.Count == 0)
            return;

        const float rowHeight = 22f;
        const float padding = 10f;
        const float boxWidth = 190f;
        int visibleRows = Math.Min(12, _seriesDrawOrder.Count);
        float boxHeight = padding * 2f + visibleRows * rowHeight;

        // Anchor legend in the top-right corner of the plot area.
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
            // Store the row rectangle as a C# value tuple `(key, rowRect)` for click/hover checks.
            _legendHitRects.Add((key, rowRect));

            // Highlight the legend row currently under the user's cursor.
            if (string.Equals(_hoveredLegendKey, key, StringComparison.Ordinal))
            {
                var hl = GetOrCreateBrush(BrushesEnum.SelectionFill, RenderResource.Instance.SelectionFillColor);
                _d2dContext.FillRectangle(rowRect, hl);
            }

            // Draw a solid swatch when visible or a hollow outline swatch when toggled hidden.
            var swatchBrush = seriesBrushes[i % seriesBrushes.Length];
            var swatchRect = new RawRectF(left + 10f, rowTop + 5f, left + 22f, rowTop + 17f);
            if (hidden)
                _d2dContext.DrawRectangle(swatchRect, swatchBrush, 1.5f);
            else
                _d2dContext.FillRectangle(swatchRect, swatchBrush);

            // Resolve the friendly DisplayName (falling back to key or "Series N") and truncate to 20 chars.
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

    /// <summary>
    /// Draws the overview minimap strip below the X-axis, highlighting the currently visible
    /// horizontal viewport window (<paramref name="viewMin"/>.. <paramref name="viewMax"/>)
    /// relative to the full data range (<paramref name="dataMin"/>.. <paramref name="dataMax"/>).
    /// </summary>
    /// <param name="dataMin">Full dataset minimum (X, Y).</param>
    /// <param name="dataMax">Full dataset maximum (X, Y).</param>
    /// <param name="viewMin">Visible viewport minimum (X, Y).</param>
    /// <param name="viewMax">Visible viewport maximum (X, Y).</param>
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

        // Draw the minimap background track and outer border.
        _d2dContext.FillRectangle(mmRect, bg);
        _d2dContext.DrawRectangle(mmRect, border, 1f);

        // Normalize the visible X range into [0, 1] fractions of the full dataset X span.
        float dataSpanX = Math.Max(1e-6f, dataMax.X - dataMin.X);
        float f0 = Math.Clamp((viewMin.X - dataMin.X) / dataSpanX, 0f, 1f);
        float f1 = Math.Clamp((viewMax.X - dataMin.X) / dataSpanX, 0f, 1f);

        // Convert normalized fractions into minimap pixel coordinates, enforcing a minimum 8px thumb width.
        float wx0 = (float)(mm.Left + f0 * mm.Width);
        float wx1 = (float)(mm.Left + f1 * mm.Width);
        if (wx1 - wx0 < 8f)
        {
            float mid = (wx0 + wx1) * 0.5f;
            wx0 = Math.Max((float)mm.Left, mid - 4f);
            wx1 = Math.Min((float)mm.Right, mid + 4f);
        }

        // Draw the translucent viewport thumb rectangle over the minimap track.
        var winRect = new RawRectF(wx0, (float)mm.Top + 1f, wx1, (float)mm.Bottom - 1f);
        _d2dContext.FillRectangle(winRect, winFill);
        _d2dContext.DrawRectangle(winRect, winBorder, 1.5f);
    }

    /// <summary>
    /// Draws a compact top-left performance HUD pill displaying current FPS, last frame time
    /// in milliseconds, rendered raw point count, and active chart type.
    /// </summary>
    private void RenderPerformanceHud()
    {
        if (_d2dContext is null || _smallFormat is null)
            return;

        Rect plot = GetPlotRect();
        // `:N0` formats an integer with thousands separators (e.g., 500,000).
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

    /// <summary>
    /// Responds to application theme changes by marshaling brush cache invalidation onto
    /// the WPF UI Dispatcher thread and marking both the scene and overlays dirty.
    /// </summary>
    private void HandleThemeChanged()
    {
        // `Dispatcher.BeginInvoke` queues a lambda (`() => { ... }`) to run safely on the UI thread
        // at Render priority, ensuring Direct2D brushes aren't disposed mid-frame from another thread.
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

    /// <summary>
    /// Releases all Direct3D 11, Direct2D, DirectWrite, DXGI, and per-series GPU resources
    /// in safe dependency order and resets fields to <c>null</c> so cleanup is idempotent.
    /// Called during control teardown and GPU device-lost recovery.
    /// </summary>
    protected override void Cleanup()
    {
        // Stop the WPF CompositionTarget.Rendering callback before tearing down graphics objects.
        DetachRenderLoop();
        if (_d2dContext is not null)
            _d2dContext.Target = null;
        _context?.ClearState();

        // Dispose every series' GPU StructuredBuffer and ShaderResourceView.
        foreach (var series in _seriesGpuData.Values)
            series.Dispose();
        _seriesGpuData.Clear();
        _seriesDrawOrder.Clear();
        _pendingChartAppends.Clear();

        // Dispose grid/constant buffers and backbuffer-sized render targets.
        _gridVisualBuffer?.Dispose();
        _constBuffer?.Dispose();
        ReleaseBackbufferResources();

        // Dispose all compiled HLSL pixel and vertex shaders.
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

        // Dispose fixed-function pipeline state objects and stroke style.
        _inputLayout?.Dispose();
        _blend?.Dispose();
        _rasterizerState?.Dispose();
        _dashedStrokeStyle?.Dispose();

        // Dispose all cached Direct2D solid-color brushes.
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

        // Dispose DirectWrite text formats, Direct2D context/factory, and DirectWrite factory.
        _smallFormat?.Dispose();
        _tooltipLabelFormat?.Dispose();
        _yLabelFormat?.Dispose();
        _labelFormat?.Dispose();
        _d2dContext?.Dispose();
        _d2dFactory?.Dispose();
        _dwriteFactory?.Dispose();

        // Release DXGI frame-latency handle and dispose SwapChain, D3D11 immediate context, and D3D11 device last.
        ReleaseFrameLatencyWaitableObject();
        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();

        // Null out all disposed references so repeated Cleanup() calls are safe no-ops.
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
