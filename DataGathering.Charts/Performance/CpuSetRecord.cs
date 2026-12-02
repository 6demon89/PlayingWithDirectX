// =============================================================================
// File: CpuSetRecord.cs
// Layer: DataGathering.Charts Performance / CPU Topology Data Model
// Purpose:
//   Lightweight immutable snapshot of one logical processor entry returned by
//   the Windows kernel's GetSystemCpuSetInformation API. Storing OS topology
//   records in this plain value-type struct lets CpuTopologyDetector group
//   cores, L3 caches, P-cores/E-cores, and parked CPUs purely in memory—making
//   it easy to test any CPU architecture without depending on local hardware.
// C# Keywords Used:
//   - public: Visible to DataGathering.Charts.Tests and performance diagnostics.
//   - readonly record struct: Allocation-free, immutable value type with equality.
// =============================================================================

namespace DataGathering.Charts.Performance;

/// <summary>
/// Represents one logical processor entry parsed from Windows <c>SYSTEM_CPU_SET_INFORMATION</c>.
/// </summary>
/// <param name="Id">OS-assigned CPU Set ID passed to <c>SetProcessDefaultCpuSets</c>.</param>
/// <param name="Group">Windows processor group index (0 on &lt;= 64-thread systems; 0..N on larger systems).</param>
/// <param name="LogicalProcessorIndex">Zero-based logical processor index within <paramref name="Group"/>.</param>
/// <param name="CoreIndex">Physical core index shared by SMT/Hyper-Threading sibling threads.</param>
/// <param name="LastLevelCacheIndex">Shared L3 (or last-level) cache index identifying a CCD or cluster.</param>
/// <param name="EfficiencyClass">Windows scheduling efficiency class (higher values indicate Performance cores).</param>
/// <param name="IsParked"><c>true</c> if Windows currently marks this logical processor as parked.</param>
public readonly record struct CpuSetRecord(
    uint Id,
    ushort Group,
    byte LogicalProcessorIndex,
    byte CoreIndex,
    byte LastLevelCacheIndex,
    byte EfficiencyClass,
    bool IsParked);

