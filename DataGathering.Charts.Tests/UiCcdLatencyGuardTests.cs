// =============================================================================
// File: UiCcdLatencyGuardTests.cs
// Layer: DataGathering.Charts.Tests (Pure Hardware-Independent Unit Tests)
// Purpose:
//   Verifies CPU domain grouping, CCD selection, Intel/AMD hybrid P-core vs
//   E-core separation, >64-thread multi-group topologies, parked-core filtering,
//   small 1-2 core VMs without L3 metadata, external affinity masks, and NVIDIA
//   multi-core driver headroom—using purely in-memory models so every test passes
//   deterministically on any CPU or CI runner.
// C# Keywords Used:
//   - [TestClass] / [TestMethod]: MSTest attributes marking test suites and cases.
//   - public / sealed: Non-inheritable test container class.
//   - Assert: Verifies expected behavior and fails loudly if anything regresses.
// =============================================================================

using DataGathering.Charts.Performance;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataGathering.Charts.Tests;

/// <summary>
/// Hardware-independent unit tests covering <see cref="CpuTopologyDetector"/> domain building,
/// ranking across diverse CPU architectures, NVIDIA driver headroom, and affinity mask safety.
/// </summary>
[TestClass]
public sealed class UiCcdLatencyGuardTests
{
    /// <summary>
    /// Verifies that on dual-CCD asymmetric cache processors (e.g., 96 MiB 3D V-Cache CCD0 vs 32 MiB CCD1),
    /// <see cref="CpuTopologyDetector.SelectOptimalCcd(IReadOnlyList{CcdTopologyNode}, bool)"/> prefers the larger L3 CCD.
    /// </summary>
    [TestMethod]
    public void SelectOptimalCcd_PrefersLarger3DVCacheCcd_OnDualCcdCpu()
    {
        // Arrange: model CCD0 (96 MiB L3) and CCD1 (32 MiB L3) with identical core counts
        CcdTopologyNode[] ccds =
        [
            new CcdTopologyNode(0, 0, 0x00FF, [256, 257], 16, 8, 96u * 1024u * 1024u, 0, 2),
            new CcdTopologyNode(1, 0, 0xFF00, [258, 259], 16, 8, 32u * 1024u * 1024u, 0, 10)
        ];

        // Act: select best CCD for an NVIDIA GPU
        CcdTopologyNode? selected = CpuTopologyDetector.SelectOptimalCcd(ccds, isNvidia: true);

        // Assert: CCD0 with 96 MiB L3 cache wins
        Assert.IsNotNull(selected);
        Assert.AreEqual(0, selected.CcdIndex);
        Assert.AreEqual(96u * 1024u * 1024u, selected.L3CacheSizeBytes);
    }

    /// <summary>
    /// Verifies that when an NVIDIA GPU is active, a domain with &gt;= 2 physical cores is preferred over
    /// a single-core domain so NVIDIA's user-mode driver (<c>nvwgf2umx.dll</c>) Threaded Optimization
    /// threads do not starve the WPF UI thread.
    /// </summary>
    [TestMethod]
    public void SelectOptimalCcd_OnNvidia_PrefersMultiCoreDomainOverSingleCoreDomain()
    {
        // Arrange: domain 0 has higher efficiency class but only 1 physical core; domain 1 has 4 physical cores
        CcdTopologyNode[] ccds =
        [
            new CcdTopologyNode(0, 0, 0x0003, [256, 257], 2, 1, 32u * 1024u * 1024u, 1, 0),
            new CcdTopologyNode(1, 0, 0x00FC, [258, 259], 8, 4, 32u * 1024u * 1024u, 0, 4)
        ];

        // Act
        CcdTopologyNode? selected = CpuTopologyDetector.SelectOptimalCcd(ccds, isNvidia: true);

        // Assert: NVIDIA mode rejects the 1-core domain in favor of the multi-core domain
        Assert.IsNotNull(selected);
        Assert.AreEqual(1, selected.CcdIndex);
    }

    /// <summary>
    /// Verifies that on hybrid Intel/ARM/AMD CPUs where P-cores (<c>EfficiencyClass = 1</c>) and E-cores
    /// (<c>EfficiencyClass = 0</c>) share the same <c>LastLevelCacheIndex = 0</c>,
    /// <see cref="CpuTopologyDetector.BuildTopologyNodes"/> splits them into separate domains and selects P-cores.
    /// </summary>
    [TestMethod]
    public void BuildTopologyNodes_HybridSharedL3_SeparatesPCoresFromECoresAndSelectsPCores()
    {
        // Arrange: 2 P-cores (4 HT threads, EfficiencyClass=1) + 4 E-cores (EfficiencyClass=0) sharing LLC 0
        CpuSetRecord[] records =
        [
            new CpuSetRecord(256, 0, 0, 0, 0, 1, false),
            new CpuSetRecord(257, 0, 1, 0, 0, 1, false),
            new CpuSetRecord(258, 0, 2, 1, 0, 1, false),
            new CpuSetRecord(259, 0, 3, 1, 0, 1, false),
            new CpuSetRecord(260, 0, 4, 2, 0, 0, false),
            new CpuSetRecord(261, 0, 5, 3, 0, 0, false),
            new CpuSetRecord(262, 0, 6, 4, 0, 0, false),
            new CpuSetRecord(263, 0, 7, 5, 0, 0, false)
        ];
        var l3 = new Dictionary<(ushort, nuint), uint> { { (0, (nuint)0xFF), 30u * 1024u * 1024u } };

        // Act
        IReadOnlyList<CcdTopologyNode> domains = CpuTopologyDetector.BuildTopologyNodes(records, l3);
        CcdTopologyNode? selected = CpuTopologyDetector.SelectOptimalCcd(domains, isNvidia: true);

        // Assert: separated into 2 domains; P-core domain wins and steers ideal LP to core 1 (LP 2)
        Assert.AreEqual(2, domains.Count);
        Assert.IsNotNull(selected);
        Assert.AreEqual((byte)1, selected.MaxEfficiencyClass);
        Assert.AreEqual(2, selected.PhysicalCoreCount);
        Assert.AreEqual((nuint)0x0F, selected.LogicalProcessorMask);
        Assert.AreEqual((byte)2, selected.PreferredIdealProcessorNumber);
    }

    /// <summary>
    /// Verifies that &gt;64-thread multi-group CPUs (Threadripper/EPYC/Xeon) keep separate processor groups
    /// distinct and preserve their group-relative bitmasks.
    /// </summary>
    [TestMethod]
    public void BuildTopologyNodes_MultiGroupOver64Threads_PreservesEachProcessorGroup()
    {
        // Arrange: Group 0 (4 threads) and Group 1 (4 threads)
        CpuSetRecord[] records =
        [
            new CpuSetRecord(256, 0, 0, 0, 0, 0, false),
            new CpuSetRecord(257, 0, 1, 1, 0, 0, false),
            new CpuSetRecord(258, 0, 2, 2, 0, 0, false),
            new CpuSetRecord(259, 0, 3, 3, 0, 0, false),
            new CpuSetRecord(512, 1, 0, 0, 0, 0, false),
            new CpuSetRecord(513, 1, 1, 1, 0, 0, false),
            new CpuSetRecord(514, 1, 2, 2, 0, 0, false),
            new CpuSetRecord(515, 1, 3, 3, 0, 0, false)
        ];
        var l3 = new Dictionary<(ushort, nuint), uint>
        {
            { (0, (nuint)0xF), 32u * 1024u * 1024u },
            { (1, (nuint)0xF), 64u * 1024u * 1024u }
        };

        // Act
        IReadOnlyList<CcdTopologyNode> domains = CpuTopologyDetector.BuildTopologyNodes(records, l3);
        CcdTopologyNode? selected = CpuTopologyDetector.SelectOptimalCcd(domains, isNvidia: true);

        // Assert: Group 1 with larger 64 MiB L3 is picked cleanly
        Assert.AreEqual(2, domains.Count);
        Assert.IsNotNull(selected);
        Assert.AreEqual((ushort)1, selected.ProcessorGroup);
        Assert.AreEqual((nuint)0xF, selected.LogicalProcessorMask);
    }

    /// <summary>
    /// Verifies that minimal virtual machines or budget CPUs (1-2 cores with 0 L3 metadata reported)
    /// still build valid masks, legal ideal logical processors, and &gt;= 1 recommended seeder workers.
    /// </summary>
    [TestMethod]
    public void BuildTopologyNodes_SmallVmWithoutL3_ProducesValidMaskIdealCoreAndWorkerCount()
    {
        // Arrange: 1-core and 2-core VMs with empty L3 cache dictionary
        var emptyL3 = new Dictionary<(ushort, nuint), uint>();
        CpuSetRecord[] oneCore = [new CpuSetRecord(1, 0, 0, 0, 0, 0, false)];
        CpuSetRecord[] twoCores =
        [
            new CpuSetRecord(1, 0, 0, 0, 0, 0, false),
            new CpuSetRecord(2, 0, 1, 1, 0, 0, false)
        ];

        // Act
        CcdTopologyNode single = CpuTopologyDetector.BuildTopologyNodes(oneCore, emptyL3)[0];
        CcdTopologyNode dual = CpuTopologyDetector.BuildTopologyNodes(twoCores, emptyL3)[0];

        // Assert: 1-core uses LP 0; 2-core steers to LP 1; NVIDIA worker count clamps safely to >= 1
        Assert.AreEqual((byte)0, single.PreferredIdealProcessorNumber);
        Assert.AreEqual((byte)1, dual.PreferredIdealProcessorNumber);
        Assert.AreEqual(1, CpuTopologyDetector.ComputeRecommendedSeederWorkers(single, isNvidia: true, 1));
        Assert.AreEqual(1, CpuTopologyDetector.ComputeRecommendedSeederWorkers(dual, isNvidia: true, 2));
    }

    /// <summary>
    /// Verifies that parked cores are excluded from the selected domain whenever active cores exist.
    /// </summary>
    [TestMethod]
    public void BuildTopologyNodes_ExcludesParkedCores_WhenActiveCoresExist()
    {
        // Arrange: core 0 active, core 1 parked
        CpuSetRecord[] records =
        [
            new CpuSetRecord(10, 0, 0, 0, 0, 0, IsParked: false),
            new CpuSetRecord(11, 0, 1, 1, 0, 0, IsParked: true)
        ];

        // Act
        IReadOnlyList<CcdTopologyNode> domains = CpuTopologyDetector.BuildTopologyNodes(
            records,
            new Dictionary<(ushort, nuint), uint>());

        // Assert: only CPU set 10 / LP 0 remains
        Assert.AreEqual(1, domains.Count);
        CollectionAssert.AreEqual(new uint[] { 10 }, domains[0].CpuSetIds);
        Assert.AreEqual((nuint)0x1, domains[0].LogicalProcessorMask);
    }

    /// <summary>
    /// Verifies that externally restricted process affinity masks (e.g., <c>start /affinity</c> or Job Objects)
    /// steer selection to an overlapping domain and pick a legal ideal processor inside that mask.
    /// </summary>
    [TestMethod]
    public void SelectOptimalCcd_RespectsExternalProcessAffinityMask_AndComputesLegalIdealCore()
    {
        // Arrange: CCD0 (bits 0..7) and CCD1 (bits 8..15), but process is externally restricted to bits 8..11
        CcdTopologyNode[] ccds =
        [
            new CcdTopologyNode(0, 0, 0x00FF, [256], 8, 4, 96u * 1024u * 1024u, 0, 2),
            new CcdTopologyNode(1, 0, 0xFF00, [258], 8, 4, 32u * 1024u * 1024u, 0, 10)
        ];

        // Act: restrict process to 0x0300 (LPs 8 and 9 only, meaning ideal LP 10 is outside the mask)
        CcdTopologyNode? selected = CpuTopologyDetector.SelectOptimalCcd(ccds, isNvidia: true, 0, (nuint)0x0300);
        byte legalIdeal = CpuTopologyDetector.ChooseIdealProcessorFromMask((nuint)0x0300, selected!.PreferredIdealProcessorNumber);

        // Assert: selects CCD1 (not CCD0!) and clamps ideal LP to legal bit 8
        Assert.IsNotNull(selected);
        Assert.AreEqual(1, selected.CcdIndex);
        Assert.AreEqual((byte)8, legalIdeal);
    }

    /// <summary>
    /// Verifies that <see cref="CpuTopologyDetector.ComputeRecommendedSeederWorkers"/> reserves extra
    /// logical threads for NVIDIA's user-mode driver worker threads compared to non-NVIDIA GPUs.
    /// </summary>
    [TestMethod]
    public void ComputeRecommendedSeederWorkers_ReservesMoreHeadroomForNvidiaDriverThreads()
    {
        // Arrange: typical 8-core / 16-thread domain
        var ccd = new CcdTopologyNode(0, 0, 0xFFFF, [256], 16, 8, 32u * 1024u * 1024u, 0, 2);

        // Act
        int nvidiaWorkers = CpuTopologyDetector.ComputeRecommendedSeederWorkers(ccd, isNvidia: true, 16);
        int nonNvidiaWorkers = CpuTopologyDetector.ComputeRecommendedSeederWorkers(ccd, isNvidia: false, 16);

        // Assert: NVIDIA reserves 4 threads (12 workers) vs 2 threads (14 workers)
        Assert.AreEqual(12, nvidiaWorkers);
        Assert.AreEqual(14, nonNvidiaWorkers);
    }
}
