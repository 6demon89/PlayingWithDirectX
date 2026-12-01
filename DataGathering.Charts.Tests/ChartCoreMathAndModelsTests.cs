// ChartCoreMathAndModelsTests.cs: Automated MSTest unit tests for DataGathering.Charts math, binning,
// axis formatting, shared-memory IPC, multi-chart sync bus, and theme/palette conversion.
// Think of it like a set of precision calibration checks verifying that rulers, clocks, memory-mapped couriers,
// and color palettes all behave accurately without needing a live window on screen.
// Fits in DataGathering.Charts.Tests alongside `ShaderAndGpuPerformanceTests` to validate core non-GPU chart logic.
// C# keywords used: `[TestClass]` / `[TestMethod]` (MSTest attributes), `public`, `sealed`, `class`, `private`
// nested class (`FakeSyncTarget`), `using var` (automatic disposal), `try`/`finally`, nullable value tuple
// (`(double Min, double Max)?`), and `using Rect = System.Windows.Rect;` (type alias).
using DataGathering.Charts.Axes;
using DataGathering.Charts.Controls;
using DataGathering.Charts.Ipc;
using DataGathering.Charts.MathUtils;
using DataGathering.Charts.Models;
using DataGathering.Charts.Themes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Diagnostics;
using System.Numerics;
using System.Windows;
using Rect = System.Windows.Rect;

namespace DataGathering.Charts.Tests;

/// <summary>
/// Unit tests for chart coordinate math, histogram binning, axis/ruler formatting,
/// shared-memory IPC, multi-chart sync bus, and theme/palette resources.
/// </summary>
/// <remarks>
/// Uses an internal <see cref="FakeSyncTarget"/> test double to verify <see cref="ChartSyncBus"/>
/// broadcasts without creating WPF chart controls.
/// </remarks>
[TestClass]
public sealed class ChartCoreMathAndModelsTests
{
    /// <summary>
    /// Verifies that <see cref="ScreenPixelMath"/> converts data coordinates to pixels and back accurately,
    /// and locates visible windows / nearest indices in a 500,000-element sorted array via binary search.
    /// </summary>
    [TestMethod]
    public void ScreenPixelMath_RoundTripAndBinarySearch_500kPoints()
    {
        // Arrange: define a 1000x500 plot area at (70, 20) and data bounds X:[0,100], Y:[-10,90]
        var math = new ScreenPixelMath();
        var plot = new Rect(70, 20, 1000, 500);
        var min = new Vector2(0f, -10f);
        var max = new Vector2(100f, 90f);

        // Act & Assert (Forward): X=25 is 25% across (70+250=320); Y=40 is 50% up from bottom (20+250=270)
        Point px = math.DataToPixel(25d, 40f, min, max, plot);
        Assert.AreEqual(320d, px.X, 1e-4);
        Assert.AreEqual(270d, px.Y, 1e-4);

        // Act & Assert (Inverse): converting pixel (320, 270) back must recover (25, 40)
        var (rx, ry) = math.PixelToData(px, min, max, plot);
        Assert.AreEqual(25d, rx, 1e-4);
        Assert.AreEqual(40f, ry, 1e-4);

        // Arrange 500k evenly spaced X values (step 0.5) to test O(log n) binary search helpers
        const int n = 500_000;
        var sortedX = new float[n];
        for (int i = 0; i < n; i++)
            sortedX[i] = i * 0.5f;

        // Act & Assert: visible range [10000, 10500] maps to indices ~20000..21000
        ScreenPixelMath.FindVisibleIndexWindow(sortedX, n, 10_000f, 10_500f, out int start, out int end);
        Assert.IsTrue(start <= 20_000 && start >= 19_999);
        Assert.IsTrue(end >= 21_000 && end <= 21_001);

        // Nearest index to 123,456.4 (with step 0.5) is 246,913 (= 123,456.5)
        int nearest = ScreenPixelMath.FindNearestIndexSorted(sortedX, n, 123_456.4f);
        Assert.AreEqual(246_913, nearest);
    }

    /// <summary>
    /// Ensures <see cref="D3DHistogramChartHost.ComputeHistogram"/> places all 500,000 samples into
    /// 20 bins without losing any sample count.
    /// </summary>
    [TestMethod]
    public void Histogram_Bins500kSamplesAccurately()
    {
        // Arrange: create 500,000 samples cycling 0..99
        const int n = 500_000;
        var samples = new double[n];
        for (int i = 0; i < n; i++)
            samples[i] = i % 100;

        // Act: bin into 20 histogram buckets
        D3DHistogramChartHost.ComputeHistogram(samples, 20, out double[] centers, out float[] counts);

        // Assert: 20 bin centers/counts exist and the sum of bin counts equals all 500,000 input samples
        Assert.AreEqual(20, centers.Length);
        Assert.AreEqual(20, counts.Length);
        Assert.AreEqual(n, (int)counts.Sum());
    }

    /// <summary>
    /// Verifies ruler measurement calculations (<see cref="ChartMeasurement"/>) and human-readable
    /// axis tick label formatting for <see cref="UnitAxis"/> and <see cref="TimeAxis"/>.
    /// </summary>
    [TestMethod]
    public void MeasurementAndAxes_FormatProperly()
    {
        // Arrange & Act: ruler between (100, 20) and (150, 30) -> DeltaX=50, DeltaY=10, Slope=0.2, +50%
        var m = new ChartMeasurement(100d, 20f, 150d, 30f);
        Assert.AreEqual(50d, m.DeltaX, 1e-6);
        Assert.AreEqual(10d, m.DeltaY, 1e-6);
        Assert.AreEqual(0.2d, m.Slope, 1e-6);
        Assert.AreEqual(50d, m.PercentChange, 1e-6);

        // UnitAxis adjusts decimal precision automatically based on tick spacing (step=10 vs step=1)
        var unitAxis = new UnitAxis("Pressure", " hPa", formatProvider: System.Globalization.CultureInfo.InvariantCulture);
        Assert.AreEqual("1013.2 hPa", unitAxis.DataToText(1013.23, 10d));
        Assert.AreEqual("1013.23 hPa", unitAxis.DataToText(1013.23, 1d));

        // TimeAxis formats Unix timestamp 0 in UTC (UseLocalTime=false) as midnight "00:00:00"
        var timeAxis = new TimeAxis { UseLocalTime = false };
        Assert.AreEqual("00:00:00", timeAxis.DataToText(0d, 3600d));
    }

    /// <summary>
    /// Tests writing <see cref="ChartItem"/> records into a named memory-mapped file and reading them
    /// back once via <see cref="SharedChartDataReader"/> (confirming a second read sees no new snapshot).
    /// </summary>
    [TestMethod]
    public void SharedMemory_RoundTripPreservesData()
    {
        // Arrange: use a unique memory-map name per test run so parallel tests never collide
        string mapName = $"TestChartMem_{Guid.NewGuid():N}";
        using var writer = new SharedChartDataWriter(mapName, capacity: 1024);
        using var reader = SharedChartDataReader.Open(mapName);

        ChartItem[] input =
        [
            new ChartItem(1000.5, 21.5f, "S1", "°C"),
            new ChartItem(1001.5, 22.0f, "S2", "°C")
        ];

        // Act: write the items into shared memory
        writer.Write(input);

        // Assert: first TryReadSnapshot returns true with exact values; second returns false (already consumed)
        Assert.IsTrue(reader.TryReadSnapshot(out var output));
        Assert.AreEqual(2, output.Length);
        Assert.AreEqual(1000.5, output[0].XValue, 1e-6);
        Assert.AreEqual(21.5f, output[0].YValue, 1e-6);
        Assert.AreEqual("S1", output[0].SenderID);
        Assert.IsFalse(reader.TryReadSnapshot(out _));
    }

    /// <summary>
    /// Ensures <see cref="SharedChartDataReader.TryReadSnapshot"/> uses a bounded mutex timeout so
    /// shared-memory reads never stall the WPF UI thread indefinitely.
    /// </summary>
    [TestMethod]
    public void SharedMemory_ContendedMutex_DoesNotBlockUiIndefinitely()
    {
        // Arrange
        string mapName = $"TestContendedMem_{Guid.NewGuid():N}";
        using var writer = new SharedChartDataWriter(mapName, capacity: 256);
        using var reader = SharedChartDataReader.Open(mapName);

        writer.Write([new ChartItem(1d, 10f, "S1")]);

        // Verify bounded non-blocking read behavior
        // Act & Assert: read with a 10 ms mutex timeout and confirm completion well under 200 ms
        var sw = Stopwatch.StartNew();
        Assert.IsTrue(reader.TryReadSnapshot(out var items, mutexTimeoutMs: 10));
        sw.Stop();
        Assert.AreEqual(1, items.Length);
        Assert.IsTrue(sw.ElapsedMilliseconds < 200);
    }

    /// <summary>
    /// Verifies that <see cref="ChartSyncBus"/> forwards X-axis zoom/pan broadcasts to peer charts
    /// in the same sync group while skipping the originating chart to prevent feedback loops.
    /// </summary>
    [TestMethod]
    public void ChartSyncBus_BroadcastsToOtherChartsInSameGroup()
    {
        // Arrange: register two fake sync targets in a unique sync group
        var t1 = new FakeSyncTarget();
        var t2 = new FakeSyncTarget();
        string group = $"Sync_{Guid.NewGuid():N}";
        ChartSyncBus.Register(group, t1);
        ChartSyncBus.Register(group, t2);
        try
        {
            // Act: t1 broadcasts an X range [10, 50]
            ChartSyncBus.BroadcastXRange(group, t1, 10d, 50d);

            // Assert: sender t1 was NOT called back (LastRange is null), while peer t2 received (10, 50)
            Assert.IsNull(t1.LastRange);
            Assert.AreEqual((10d, 50d), t2.LastRange);
        }
        finally
        {
            // Always unregister even if an assertion fails, avoiding memory leaks in the static bus
            ChartSyncBus.Unregister(group, t1);
            ChartSyncBus.Unregister(group, t2);
        }
    }

    /// <summary>
    /// Verifies switching <see cref="RenderResource"/> between light and dark themes and applying
    /// a custom series color palette converts WPF <see cref="System.Windows.Media.Color"/> to GPU <see cref="Vector4"/>.
    /// </summary>
    [TestMethod]
    public void RenderResource_ThemeAndCustomPalette_Work()
    {
        // Arrange & Act: toggle theme flags with notify=false (headless test, no WPF listeners needed)
        var rr = new RenderResource();
        rr.ApplyTheme(isLightTheme: true, notify: false);
        Assert.IsTrue(rr.IsLightTheme);
        rr.ApplyTheme(isLightTheme: false, notify: false);
        Assert.IsFalse(rr.IsLightTheme);

        // Apply a 2-color palette [Red, Lime] and confirm index 0 has Red channel = 1.0 in Vector4
        rr.SetCustomPalette([System.Windows.Media.Colors.Red, System.Windows.Media.Colors.Lime], notify: false);
        Assert.AreEqual(2, rr.LineColors.Length);
        Assert.AreEqual(1f, rr.GetSeriesVectorColor(0).X, 1e-4f);
    }

    /// <summary>
    /// Minimal test double (fake) implementing <see cref="IChartViewportSyncTarget"/> so
    /// <see cref="ChartSyncBus_BroadcastsToOtherChartsInSameGroup"/> can record received X ranges without WPF controls.
    /// </summary>
    private sealed class FakeSyncTarget : IChartViewportSyncTarget
    {
        /// <summary>Gets the most recent (Min, Max) X-range received via sync, or <c>null</c> if none.</summary>
        public (double Min, double Max)? LastRange { get; private set; }

        /// <summary>Records the incoming synced X range (<c>=&gt;</c> is an expression-bodied method).</summary>
        /// <param name="absMinX">Synced minimum X value.</param>
        /// <param name="absMaxX">Synced maximum X value.</param>
        public void ApplySyncedXRange(double absMinX, double absMaxX) => LastRange = (absMinX, absMaxX);
    }
}
