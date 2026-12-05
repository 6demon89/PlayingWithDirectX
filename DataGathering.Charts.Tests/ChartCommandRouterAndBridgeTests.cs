// =============================================================================
// File: ChartCommandRouterAndBridgeTests.cs
// Layer: DataGathering.Charts.Tests (Pure Hardware-Independent Unit Tests)
// Purpose:
//   Verifies the MVVM command-routing extensions on ChartCommandRouter (adding/
//   clearing reference lines, adding annotations, PNG export with bool result
//   plus legacy void fallback) and the ChartTelemetryBridge lifecycle (detached
//   defaults, attach forwarding, guarded detach, and explicit detach).
// C# Keywords Used:
//   - [TestClass] / [TestMethod] : MSTest attributes identifying test suites and cases.
//   - sealed class               : Non-inheritable test container class.
// =============================================================================

using DataGathering.Charts.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataGathering.Charts.Tests;

/// <summary>
/// Hardware-independent unit tests covering <see cref="ChartCommandRouter"/> overlay/export
/// extensions and <see cref="ChartTelemetryBridge"/> attach/detach semantics.
/// </summary>
[TestClass]
public sealed class ChartCommandRouterAndBridgeTests
{
    /// <summary>
    /// Verifies that <see cref="ChartCommandRouter.RequestAddReferenceLine"/> and
    /// <see cref="ChartCommandRouter.RequestClearReferenceLines"/> forward requests cleanly.
    /// </summary>
    [TestMethod]
    public void CommandRouter_ForwardsReferenceLineAddAndClear()
    {
        var router = new ChartCommandRouter();
        ChartReferenceLine? capturedLine = null;
        int clearCalls = 0;

        router.AddReferenceLineRequested += line => capturedLine = line;
        router.ClearReferenceLinesRequested += () => clearCalls++;

        var expected = new ChartReferenceLine(35.0, "High Alarm");
        router.RequestAddReferenceLine(expected);
        router.RequestClearReferenceLines();

        Assert.AreSame(expected, capturedLine);
        Assert.AreEqual(1, clearCalls);
    }

    /// <summary>
    /// Verifies that <see cref="ChartCommandRouter.RequestAddAnnotation"/> delivers the annotation payload.
    /// </summary>
    [TestMethod]
    public void CommandRouter_ForwardsAnnotationAdd()
    {
        var router = new ChartCommandRouter();
        ChartAnnotation? captured = null;
        router.AddAnnotationRequested += ann => captured = ann;

        var expected = new ChartAnnotation(123.5, 24.75f, "Peak", "24.8 °C", "CH01");
        router.RequestAddAnnotation(expected);

        Assert.AreSame(expected, captured);
    }

    /// <summary>
    /// Verifies <see cref="ChartCommandRouter.RequestExportPngWithResult"/> returns the subscriber's
    /// exact boolean status when wired, falls back to <see cref="ChartCommandRouter.ExportPngRequested"/>,
    /// and returns <c>false</c> when detached.
    /// </summary>
    [TestMethod]
    public void CommandRouter_ExportPngWithResult_HandlesResultFallbackAndDetachedState()
    {
        var router = new ChartCommandRouter();

        // Detached router returns false without throwing.
        Assert.IsFalse(router.RequestExportPngWithResult("detached.png"));

        // Legacy void fallback returns true once ExportPngRequested has a listener.
        string? legacyPath = null;
        Action<string> legacyHandler = path => legacyPath = path;
        router.ExportPngRequested += legacyHandler;

        Assert.IsTrue(router.RequestExportPngWithResult("legacy.png"));
        Assert.AreEqual("legacy.png", legacyPath);
        router.ExportPngRequested -= legacyHandler;

        // Result-returning handler controls exact true/false feedback.
        bool simulatedResult = false;
        router.ExportPngWithResultRequested += _ => simulatedResult;

        Assert.IsFalse(router.RequestExportPngWithResult("fail.png"));
        simulatedResult = true;
        Assert.IsTrue(router.RequestExportPngWithResult("ok.png"));
    }

    /// <summary>
    /// Verifies <see cref="ChartTelemetryBridge"/> defaults to zero when detached, forwards live
    /// metrics when attached, and only detaches when the expected source matches.
    /// </summary>
    [TestMethod]
    public void TelemetryBridge_AttachReadAndGuardedDetachWorkAsExpected()
    {
        var bridge = new ChartTelemetryBridge();
        Assert.IsFalse(bridge.IsAttached);
        Assert.AreEqual(0.0, bridge.CurrentFps);
        Assert.AreEqual(0.0, bridge.LastFrameTimeMs);
        Assert.AreEqual(0, bridge.LastRenderedPointCount);

        var sourceA = new FakeChartTelemetrySource
        {
            CurrentFps = 119.5,
            LastFrameTimeMs = 1.42,
            LastRenderedPointCount = 500_000
        };
        var sourceB = new FakeChartTelemetrySource
        {
            CurrentFps = 60.0,
            LastFrameTimeMs = 4.10,
            LastRenderedPointCount = 120_000
        };

        bridge.Attach(sourceA);
        Assert.IsTrue(bridge.IsAttached);
        Assert.AreEqual(119.5, bridge.CurrentFps);
        Assert.AreEqual(1.42, bridge.LastFrameTimeMs);
        Assert.AreEqual(500_000, bridge.LastRenderedPointCount);

        // Live metric updates reflect immediately through the bridge without re-attaching.
        sourceA.CurrentFps = 144.0;
        Assert.AreEqual(144.0, bridge.CurrentFps);

        // Detaching a stale/different source must not disconnect the active source.
        bridge.Attach(sourceB);
        bridge.Detach(sourceA);
        Assert.IsTrue(bridge.IsAttached);
        Assert.AreEqual(60.0, bridge.CurrentFps);

        // Detaching the matching active source clears the bridge back to safe zero defaults.
        bridge.Detach(sourceB);
        Assert.IsFalse(bridge.IsAttached);
        Assert.AreEqual(0.0, bridge.CurrentFps);
        Assert.AreEqual(0.0, bridge.LastFrameTimeMs);
        Assert.AreEqual(0, bridge.LastRenderedPointCount);
    }
}

