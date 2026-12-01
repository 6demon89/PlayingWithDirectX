// ShaderAndGpuPerformanceTests.cs: Automated MSTest suite verifying that every embedded HLSL shader compiles
// and benchmarking Direct3D 11 GPU upload and rendering throughput for 500,000 raw data points without aggregation.
// Think of it like a factory quality-control bench that checks every shader recipe builds cleanly and stress-tests
// the GPU graphics pipeline at 60+ FPS under a full half-million-point workload.
// Fits in DataGathering.Charts.Tests to guard the Direct3D 11 rendering layer (`ShaderLibrary`, `SeriesGpuBuffer`,
// and HLSL shaders) against regressions.
// C# keywords used: `[TestClass]` / `[TestMethod]` (MSTest test attributes), `public`, `sealed`, `class`,
// `const`, `using` blocks (automatic COM resource disposal), `unsafe` (direct pointer write into mapped GPU memory),
// and `try`/`catch` (hardware GPU to WARP software fallback).
using DataGathering.Charts.Models;
using DataGathering.Charts.Rendering;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Diagnostics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using static Vortice.Direct3D11.D3D11;

namespace DataGathering.Charts.Tests;

/// <summary>
/// Test suite covering HLSL shader compilation and Direct3D 11 GPU upload/render throughput.
/// </summary>
/// <remarks>
/// <c>[TestClass]</c> marks this class for MSTest discovery; <c>sealed</c> prevents subclassing.
/// </remarks>
[TestClass]
public sealed class ShaderAndGpuPerformanceTests
{
    /// <summary>
    /// Verifies that every embedded HLSL vertex (<c>vs_5_0</c>) and pixel (<c>ps_5_0</c>) shader
    /// compiles into non-empty GPU bytecode.
    /// </summary>
    /// <remarks>
    /// Iterates through all Grid, Lines, Area, Scatter, and Bar shader entry points packaged as embedded resources
    /// and asserts that <see cref="ShaderLibrary.GetBytecode"/> returns a non-empty byte array.
    /// </remarks>
    [TestMethod]
    public void AllEmbeddedShaders_CompileCleanly()
    {
        // Arrange: list of (shader filename, entry-point function name, Direct3D shader model profile) tuples
        (string File, string Entry, string Profile)[] shaders =
        [
            ("Grid.hlsl", "VSGrid", "vs_5_0"),
            ("Grid.hlsl", "PSColor", "ps_5_0"),
            ("Lines.hlsl", "VSLineThin", "vs_5_0"),
            ("Lines.hlsl", "VSLineThick", "vs_5_0"),
            ("Lines.hlsl", "VSStepLine", "vs_5_0"),
            ("Lines.hlsl", "VSStem", "vs_5_0"),
            ("Lines.hlsl", "VSSpline", "vs_5_0"),
            ("Lines.hlsl", "PSLineThick", "ps_5_0"),
            ("Area.hlsl", "VSArea", "vs_5_0"),
            ("Area.hlsl", "VSStepArea", "vs_5_0"),
            ("Area.hlsl", "VSRangeBand", "vs_5_0"),
            ("Area.hlsl", "PSArea", "ps_5_0"),
            ("Scatter.hlsl", "VSScatter", "vs_5_0"),
            ("Scatter.hlsl", "PSScatter", "ps_5_0"),
            ("Bar.hlsl", "VSBar", "vs_5_0"),
            ("Bar.hlsl", "PSBar", "ps_5_0")
        ];

        // Act & Assert: compile each shader and confirm it produced actual bytecode bytes
        foreach (var (file, entry, profile) in shaders)
        {
            byte[] bytecode = ShaderLibrary.GetBytecode(file, entry, profile);
            Assert.IsTrue(bytecode.Length > 0, $"Shader {file}:{entry} produced empty bytecode.");
        }
    }

    /// <summary>
    /// Benchmarks uploading and drawing 500,000 raw data points on Direct3D 11 without downsampling/aggregation,
    /// ensuring upload completes under 250 ms and hardware GPUs sustain at least 60 FPS (&lt; 16.67 ms/frame).
    /// </summary>
    /// <remarks>
    /// Attempts to create a hardware Direct3D 11 device first and falls back to the Microsoft WARP software
    /// rasterizer on headless CI machines, enforcing the 60 FPS frame-time assertion when running on hardware.
    /// </remarks>
    [TestMethod]
    public void HalfMillionRawPoints_GpuUploadAndRender_ZeroAggregation()
    {
        // Arrange: synthesize 500,000 sine-wave points in CPU arrays and load them into a ChartSeries
        const int pointCount = 500_000;
        var series = new ChartSeries("Perf500k", "500k Raw Telemetry", pointCount);
        var xs = new double[pointCount];
        var ys = new float[pointCount];
        var yLows = new float[pointCount];

        for (int i = 0; i < pointCount; i++)
        {
            xs[i] = 1_700_000_000.0 + i * 0.01;
            float y = MathF.Sin(i * 0.002f) * 20f + 25f;
            ys[i] = y;
            yLows[i] = y - 2.5f;
        }
        series.ReplaceAll(xs, ys, yLows);

        // Try creating a hardware GPU device first; fall back to Microsoft WARP (CPU software rasterizer) on headless CI
        ID3D11Device? device = null;
        bool isHardware = false;
        try
        {
            device = D3D11CreateDevice(DriverType.Hardware, DeviceCreationFlags.BgraSupport, FeatureLevel.Level_11_0);
            isHardware = true;
        }
        catch
        {
            device = D3D11CreateDevice(DriverType.Warp, DeviceCreationFlags.BgraSupport, FeatureLevel.Level_11_0);
        }

        // Stacked "using (...)" blocks guarantee all native Direct3D COM resources are disposed when the block exits
        using (device)
        using (var context = device.ImmediateContext)
        using (var rtTex = device.CreateTexture2D(new Texture2DDescription
        {
            Width = 1280,
            Height = 720,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget
        }))
        using (var rtv = device.CreateRenderTargetView(rtTex))
        using (var cb = device.CreateBuffer(new BufferDescription(112, BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write)))
        using (var vsThin = device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSLineThin", "vs_5_0")))
        using (var vsThick = device.CreateVertexShader(ShaderLibrary.GetBytecode("Lines.hlsl", "VSLineThick", "vs_5_0")))
        using (var vsArea = device.CreateVertexShader(ShaderLibrary.GetBytecode("Area.hlsl", "VSArea", "vs_5_0")))
        using (var vsScatter = device.CreateVertexShader(ShaderLibrary.GetBytecode("Scatter.hlsl", "VSScatter", "vs_5_0")))
        using (var vsBar = device.CreateVertexShader(ShaderLibrary.GetBytecode("Bar.hlsl", "VSBar", "vs_5_0")))
        using (var psColor = device.CreatePixelShader(ShaderLibrary.GetBytecode("Grid.hlsl", "PSColor", "ps_5_0")))
        using (var psThick = device.CreatePixelShader(ShaderLibrary.GetBytecode("Lines.hlsl", "PSLineThick", "ps_5_0")))
        using (var psArea = device.CreatePixelShader(ShaderLibrary.GetBytecode("Area.hlsl", "PSArea", "ps_5_0")))
        using (var psScatter = device.CreatePixelShader(ShaderLibrary.GetBytecode("Scatter.hlsl", "PSScatter", "ps_5_0")))
        using (var psBar = device.CreatePixelShader(ShaderLibrary.GetBytecode("Bar.hlsl", "PSBar", "ps_5_0")))
        {
            // Act (Upload): upload all 500k points to a GPU StructuredBuffer and time it
            var uploadSw = Stopwatch.StartNew();
            using var gpuBuf = SeriesGpuBuffer.CreateFromSeries(device, context, series, xs[0]);
            uploadSw.Stop();

            // Assert that every single raw point was uploaded and marked sorted
            Assert.AreEqual(pointCount, gpuBuf.Count, "All 500,000 raw points must be uploaded without aggregation.");
            Assert.IsTrue(gpuBuf.IsSortedByX);

            // Check that selecting the full X range returns all 500,000 points ("xs[^1]" means last element in C#)
            gpuBuf.SelectVisibleRange(0f, (float)(xs[^1] - xs[0]), out int startIdx, out int visibleCount);
            Assert.AreEqual(0, startIdx);
            Assert.AreEqual(pointCount, visibleCount, "Full view must draw all 500,000 raw points without aggregation.");

            // Bind render target, 1280x720 viewport, constant buffer, and the GPU point buffer (SRV)
            context.OMSetRenderTargets(rtv);
            context.RSSetViewport(new Vortice.Mathematics.Viewport(0, 0, 1280, 720, 0, 1));
            context.IASetInputLayout(null);
            context.VSSetConstantBuffer(0, cb);
            context.PSSetConstantBuffer(0, cb);
            context.VSSetShaderResource(0, gpuBuf.PointsSrv);

            // Populate constant buffer via raw floats (112 bytes)
            // "unsafe" allows direct pointer writes into mapped GPU memory for maximum speed
            var map = context.Map(cb, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
            unsafe
            {
                float* f = (float*)map.DataPointer;
                f[0] = 0f; f[1] = 0f; // DataMin
                f[2] = (float)(xs[^1] - xs[0]); f[3] = 50f; // DataMax
                f[4] = 72f; f[5] = 18f; f[6] = 1186f; f[7] = 664f; // ChartRectPx
                f[8] = 1280f; f[9] = 720f; // TargetSize
                f[10] = 2f; f[11] = 3f; // LineThickness, MarkerSize
                f[12] = 0.2f; f[13] = 0.7f; f[14] = 1f; f[15] = 1f; // PrimaryColor
                f[16] = 1f; f[17] = 1f; f[18] = 1f; f[19] = 0.1f; // SecondaryColor
                uint* u = (uint*)f;
                u[20] = 0u; u[21] = (uint)pointCount; u[22] = 0u;
                f[23] = 0f; f[24] = 0f; f[25] = 1f; f[26] = 0.35f; f[27] = 0f;
            }
            context.Unmap(cb, 0);

            // Act (Render): draw 30 frames of 500k thin line segments and measure average frame time
            // Render all 500k raw points across multiple chart shaders
            const int frames = 30;
            var renderSw = Stopwatch.StartNew();
            for (int frame = 0; frame < frames; frame++)
            {
                context.ClearRenderTargetView(rtv, new Color4(0.08f, 0.09f, 0.12f, 1f));
                context.IASetPrimitiveTopology(PrimitiveTopology.LineStrip);
                context.VSSetShader(vsThin);
                context.PSSetShader(psColor);
                context.Draw((uint)pointCount, 0);
            }
            context.Flush();
            renderSw.Stop();

            // Also smoke-test thick line, area, scatter, bar passes on all 500k points
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            context.VSSetShader(vsThick); context.PSSetShader(psThick);
            context.DrawInstanced(4, (uint)(pointCount - 1), 0, 0);

            context.VSSetShader(vsArea); context.PSSetShader(psArea);
            context.DrawInstanced(4, (uint)(pointCount - 1), 0, 0);

            context.VSSetShader(vsScatter); context.PSSetShader(psScatter);
            context.DrawInstanced(4, (uint)pointCount, 0, 0);

            context.VSSetShader(vsBar); context.PSSetShader(psBar);
            context.DrawInstanced(4, (uint)pointCount, 0, 0);
            context.Flush();

            // Assert: verify upload speed and (when running on real hardware GPU) 60+ FPS line throughput
            double avgMs = renderSw.Elapsed.TotalMilliseconds / frames;
            double fps = 1000.0 / Math.Max(0.001, avgMs);
            Console.WriteLine($"[500k Raw GPU Benchmark] Driver={(isHardware ? "Hardware" : "WARP")}, Upload={uploadSw.ElapsedMilliseconds}ms, AvgLineFrame={avgMs:0.00}ms ({fps:0.0} FPS)");

            Assert.IsTrue(uploadSw.ElapsedMilliseconds < 250, $"500k upload took too long: {uploadSw.ElapsedMilliseconds}ms");
            if (isHardware)
                Assert.IsTrue(avgMs < 16.67, $"Expected >= 60 FPS (<16.67ms) on hardware GPU, got {avgMs:0.00}ms ({fps:0.0} FPS)");
        }
    }
}
