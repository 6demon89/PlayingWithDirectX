// =============================================================================
// File: CcdTopologyNode.cs
// Layer: DataGathering.Charts Performance / CPU Topology
// Purpose:
//   Describes one physical CPU Core Complex Die (CCD) or Last-Level Cache (L3)
//   domain discovered from Windows. Think of a multi-CCD Ryzen CPU like two
//   separate office buildings connected by a bridge (Infinity Fabric): threads
//   inside the same building share a fast L3 cache, while crossing the bridge
//   adds latency. Pinning the UI, WPF render, and NVIDIA driver threads to one
//   CcdTopologyNode keeps all rendering work inside the same L3 cache.
// C# Keywords Used:
//   - public: Visible to other projects (such as DataGathering.Charts.Demo).
//   - sealed: Prevents inheritance from this immutable data record.
//   - record: Reference type with value equality and concise positional syntax.
//   - nuint: Pointer-sized unsigned integer matching a native Win32 bitmask.
// =============================================================================

namespace DataGathering.Charts.Performance;

/// <summary>
/// Represents a single CPU Core Complex Die (CCD) or shared L3 cache domain on the host processor.
/// </summary>
/// <remarks>
/// Used by <see cref="CpuTopologyDetector"/> and <see cref="UiCcdLatencyGuard"/> to confine the
/// WPF UI thread, <c>wpfgfx</c> render thread, and NVIDIA user-mode driver worker threads to one L3 domain.
/// </remarks>
/// <param name="CcdIndex">Zero-based index of this CCD / L3 cache domain (0 is typically closest to primary PCIe).</param>
/// <param name="ProcessorGroup">Windows processor group number containing this CCD (0 on systems with &lt;= 64 logical CPUs).</param>
/// <param name="LogicalProcessorMask">Bitmask of logical processors belonging to this CCD within <paramref name="ProcessorGroup"/>.</param>
/// <param name="CpuSetIds">Windows CPU Set identifiers belonging to this CCD for <c>SetProcessDefaultCpuSets</c>.</param>
/// <param name="LogicalCoreCount">Total logical processors (hardware threads / SMT siblings) in this CCD.</param>
/// <param name="PhysicalCoreCount">Distinct physical CPU cores in this CCD.</param>
/// <param name="L3CacheSizeBytes">Size of the shared L3 cache for this CCD in bytes (e.g., 96 MB on X3D CCD0).</param>
/// <param name="MaxEfficiencyClass">Highest Windows efficiency class in this CCD (higher values indicate Performance cores).</param>
/// <param name="PreferredIdealProcessorNumber">Recommended group-relative logical processor index for the UI thread (avoids Core 0 DPCs).</param>
public sealed record CcdTopologyNode(
    int CcdIndex,
    ushort ProcessorGroup,
    nuint LogicalProcessorMask,
    uint[] CpuSetIds,
    int LogicalCoreCount,
    int PhysicalCoreCount,
    uint L3CacheSizeBytes,
    byte MaxEfficiencyClass,
    byte PreferredIdealProcessorNumber)
{
    /// <summary>
    /// Gets the L3 cache size expressed in megabytes (MiB) for human-readable telemetry badges and tooltips.
    /// </summary>
    public double L3CacheSizeMb => L3CacheSizeBytes / (1024.0 * 1024.0);
}

