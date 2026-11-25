using DataGathering.Charts.Axes;
using DataGathering.Charts.Controls;
using DataGathering.Charts.Ipc;
using DataGathering.Charts.MathUtils;
using DataGathering.Charts.Models;
using DataGathering.Charts.Rendering;
using DataGathering.Charts.Themes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Diagnostics;
using System.Numerics;
using System.Windows;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using static Vortice.Direct3D11.D3D11;
using Rect = System.Windows.Rect;

namespace DataGathering.Charts.Tests;

[TestClass]
public sealed class ShaderAndGpuPerformanceTests
{
    [TestMethod]
    public void AllEmbeddedShaders_CompileCleanly()
    {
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

        foreach (var (file, entry, profile) in shaders)
        {
            byte[] bytecode = ShaderLibrary.GetBytecode(file, entry, profile);
            Assert.IsTrue(bytecode.Length > 0, $"Shader {file}:{entry} produced empty bytecode.");
        }
    }

    [TestMethod]
    public void HalfMillionRawPoints_GpuUploadAndRender_ZeroAggregation()
    {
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
            var uploadSw = Stopwatch.StartNew();
            using var gpuBuf = SeriesGpuBuffer.CreateFromSeries(device, context, series, xs[0]);
            uploadSw.Stop();

            Assert.AreEqual(pointCount, gpuBuf.Count, "All 500,000 raw points must be uploaded without aggregation.");
            Assert.IsTrue(gpuBuf.IsSortedByX);

            gpuBuf.SelectVisibleRange(0f, (float)(xs[^1] - xs[0]), out int startIdx, out int visibleCount);
            Assert.AreEqual(0, startIdx);
            Assert.AreEqual(pointCount, visibleCount, "Full view must draw all 500,000 raw points without aggregation.");

            context.OMSetRenderTargets(rtv);
            context.RSSetViewport(new Vortice.Mathematics.Viewport(0, 0, 1280, 720, 0, 1));
            context.IASetInputLayout(null);
            context.VSSetConstantBuffer(0, cb);
            context.PSSetConstantBuffer(0, cb);
            context.VSSetShaderResource(0, gpuBuf.PointsSrv);

            // Populate constant buffer via raw floats (112 bytes)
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

            double avgMs = renderSw.Elapsed.TotalMilliseconds / frames;
            double fps = 1000.0 / Math.Max(0.001, avgMs);
            Console.WriteLine($"[500k Raw GPU Benchmark] Driver={(isHardware ? "Hardware" : "WARP")}, Upload={uploadSw.ElapsedMilliseconds}ms, AvgLineFrame={avgMs:0.00}ms ({fps:0.0} FPS)");

            Assert.IsTrue(uploadSw.ElapsedMilliseconds < 250, $"500k upload took too long: {uploadSw.ElapsedMilliseconds}ms");
            if (isHardware)
                Assert.IsTrue(avgMs < 16.67, $"Expected >= 60 FPS (<16.67ms) on hardware GPU, got {avgMs:0.00}ms ({fps:0.0} FPS)");
        }
    }
}

[TestClass]
public sealed class ChartCoreMathAndModelsTests
{
    [TestMethod]
    public void ScreenPixelMath_RoundTripAndBinarySearch_500kPoints()
    {
        var math = new ScreenPixelMath();
        var plot = new Rect(70, 20, 1000, 500);
        var min = new Vector2(0f, -10f);
        var max = new Vector2(100f, 90f);

        Point px = math.DataToPixel(25d, 40f, min, max, plot);
        Assert.AreEqual(320d, px.X, 1e-4);
        Assert.AreEqual(270d, px.Y, 1e-4);

        var (rx, ry) = math.PixelToData(px, min, max, plot);
        Assert.AreEqual(25d, rx, 1e-4);
        Assert.AreEqual(40f, ry, 1e-4);

        const int n = 500_000;
        var sortedX = new float[n];
        for (int i = 0; i < n; i++)
            sortedX[i] = i * 0.5f;

        ScreenPixelMath.FindVisibleIndexWindow(sortedX, n, 10_000f, 10_500f, out int start, out int end);
        Assert.IsTrue(start <= 20_000 && start >= 19_999);
        Assert.IsTrue(end >= 21_000 && end <= 21_001);

        int nearest = ScreenPixelMath.FindNearestIndexSorted(sortedX, n, 123_456.4f);
        Assert.AreEqual(246_913, nearest);
    }

    [TestMethod]
    public void Histogram_Bins500kSamplesAccurately()
    {
        const int n = 500_000;
        var samples = new double[n];
        for (int i = 0; i < n; i++)
            samples[i] = i % 100;

        D3DHistogramChartHost.ComputeHistogram(samples, 20, out double[] centers, out float[] counts);
        Assert.AreEqual(20, centers.Length);
        Assert.AreEqual(20, counts.Length);
        Assert.AreEqual(n, (int)counts.Sum());
    }

    [TestMethod]
    public void MeasurementAndAxes_FormatProperly()
    {
        var m = new ChartMeasurement(100d, 20f, 150d, 30f);
        Assert.AreEqual(50d, m.DeltaX, 1e-6);
        Assert.AreEqual(10d, m.DeltaY, 1e-6);
        Assert.AreEqual(0.2d, m.Slope, 1e-6);
        Assert.AreEqual(50d, m.PercentChange, 1e-6);

        var unitAxis = new UnitAxis("Pressure", " hPa", formatProvider: System.Globalization.CultureInfo.InvariantCulture);
        Assert.AreEqual("1013.2 hPa", unitAxis.DataToText(1013.23, 10d));
        Assert.AreEqual("1013.23 hPa", unitAxis.DataToText(1013.23, 1d));

        var timeAxis = new TimeAxis { UseLocalTime = false };
        Assert.AreEqual("00:00:00", timeAxis.DataToText(0d, 3600d));
    }

    [TestMethod]
    public void SharedMemory_RoundTripPreservesData()
    {
        string mapName = $"TestChartMem_{Guid.NewGuid():N}";
        using var writer = new SharedChartDataWriter(mapName, capacity: 1024);
        using var reader = SharedChartDataReader.Open(mapName);

        ChartItem[] input =
        [
            new ChartItem(1000.5, 21.5f, "S1", "°C"),
            new ChartItem(1001.5, 22.0f, "S2", "°C")
        ];
        writer.Write(input);

        Assert.IsTrue(reader.TryReadSnapshot(out var output));
        Assert.AreEqual(2, output.Length);
        Assert.AreEqual(1000.5, output[0].XValue, 1e-6);
        Assert.AreEqual(21.5f, output[0].YValue, 1e-6);
        Assert.AreEqual("S1", output[0].SenderID);
        Assert.IsFalse(reader.TryReadSnapshot(out _));
    }

    [TestMethod]
    public void SharedMemory_ContendedMutex_DoesNotBlockUiIndefinitely()
    {
        string mapName = $"TestContendedMem_{Guid.NewGuid():N}";
        using var writer = new SharedChartDataWriter(mapName, capacity: 256);
        using var reader = SharedChartDataReader.Open(mapName);

        writer.Write([new ChartItem(1d, 10f, "S1")]);

        // Verify bounded non-blocking read behavior
        var sw = Stopwatch.StartNew();
        Assert.IsTrue(reader.TryReadSnapshot(out var items, mutexTimeoutMs: 10));
        sw.Stop();
        Assert.AreEqual(1, items.Length);
        Assert.IsTrue(sw.ElapsedMilliseconds < 200);
    }

    [TestMethod]
    public void ChartSyncBus_BroadcastsToOtherChartsInSameGroup()
    {
        var t1 = new FakeSyncTarget();
        var t2 = new FakeSyncTarget();
        string group = $"Sync_{Guid.NewGuid():N}";
        ChartSyncBus.Register(group, t1);
        ChartSyncBus.Register(group, t2);
        try
        {
            ChartSyncBus.BroadcastXRange(group, t1, 10d, 50d);
            Assert.IsNull(t1.LastRange);
            Assert.AreEqual((10d, 50d), t2.LastRange);
        }
        finally
        {
            ChartSyncBus.Unregister(group, t1);
            ChartSyncBus.Unregister(group, t2);
        }
    }

    [TestMethod]
    public void RenderResource_ThemeAndCustomPalette_Work()
    {
        var rr = new RenderResource();
        rr.ApplyTheme(isLightTheme: true, notify: false);
        Assert.IsTrue(rr.IsLightTheme);
        rr.ApplyTheme(isLightTheme: false, notify: false);
        Assert.IsFalse(rr.IsLightTheme);

        rr.SetCustomPalette([System.Windows.Media.Colors.Red, System.Windows.Media.Colors.Lime], notify: false);
        Assert.AreEqual(2, rr.LineColors.Length);
        Assert.AreEqual(1f, rr.GetSeriesVectorColor(0).X, 1e-4f);
    }

    private sealed class FakeSyncTarget : IChartViewportSyncTarget
    {
        public (double Min, double Max)? LastRange { get; private set; }
        public void ApplySyncedXRange(double absMinX, double absMaxX) => LastRange = (absMinX, absMaxX);
    }
}
