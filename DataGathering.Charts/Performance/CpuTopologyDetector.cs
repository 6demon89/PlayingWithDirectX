// =============================================================================
// File: CpuTopologyDetector.cs
// Layer: DataGathering.Charts Performance / CPU Topology Detection
// Purpose:
//   Queries the Windows kernel to map out every CPU scheduling domain (AMD CCDs,
//   Intel P-core/E-core clusters sharing L3, ARM64 clusters, or multi-group
//   Threadripper/EPYC/Xeon nodes) and picks the single best domain for the WPF UI,
//   render thread, and NVIDIA driver threads.
//   Think of it like inspecting every floor/building of a campus before seating
//   a graphics team: we stay inside one fast L3 cache domain and pick Performance
//   cores over Efficiency cores, while staying compatible with any CPU or VM.
// C# Keywords Used:
//   - public: Accessible from DataGathering.Charts.Demo and unit tests.
//   - static: Stateless utility class; call methods directly on the class name.
//   - [DllImport]: Calls native Windows kernel32.dll C functions (P/Invoke).
//   - nint / nuint: Pointer-sized integer / unsigned bitmask matching OS bitness.
//   - Dictionary&lt;K, V&gt;: Fast lookup table grouping CPU sets by domain.
// =============================================================================

using System.Runtime.InteropServices;

namespace DataGathering.Charts.Performance;

/// <summary>
/// Discovers CPU Core Complex Dies (CCDs / shared L3 cache / efficiency domains) via Windows topology APIs
/// and selects the optimal single domain for low-latency UI and Direct3D 11 rendering on any CPU.
/// </summary>
/// <remarks>
/// Handles AMD single/multi-CCD processors (including asymmetric 3D V-Cache models), Intel hybrid P/E-core
/// processors sharing a single L3 cache, AMD Zen 4c/5c hybrid parts, ARM64 Windows systems, &gt;64-thread
/// multi-group Threadripper/EPYC/Xeon systems, parked cores, small VMs, and restricted process affinity masks.
/// </remarks>
public static class CpuTopologyDetector
{
    /// <summary>Windows relationship selector requesting CPU cache hierarchy records (<c>RelationCache = 2</c>).</summary>
    private const int RelationCache = 2;

    /// <summary>Windows CPU Set record type representing a logical processor entry (<c>CpuSetInformation = 0</c>).</summary>
    private const int CpuSetTypeProcessor = 0;

    /// <summary>Bit flag inside <c>SYSTEM_CPU_SET_INFORMATION.AllFlags</c> indicating a parked CPU.</summary>
    private const byte CpuSetFlagParked = 0x1;

    /// <summary>
    /// Internal mutable accumulator used while collecting logical/physical cores for one
    /// <c>(Group, LastLevelCacheIndex, EfficiencyClass)</c> domain.
    /// Nested <c>private sealed</c> helper keeps this file strictly one top-level type.
    /// </summary>
    private sealed class CcdBuilder
    {
        public ushort Group;
        public byte LlcIndex;
        public byte EfficiencyClass;
        public nuint Mask;
        public readonly List<uint> CpuSetIds = new();
        public readonly HashSet<byte> PhysicalCores = new();
        public readonly List<(byte CoreIndex, byte LogicalProcessorIndex)> LogicalEntries = new();
    }

    /// <summary>
    /// Queries Windows for all CPU Set and L3 cache topology records and builds <see cref="CcdTopologyNode"/> objects.
    /// </summary>
    /// <returns>
    /// A read-only list of detected CPU domains sorted deterministically; returns a safe single-node
    /// fallback list if OS topology queries fail or are unavailable.
    /// </returns>
    public static IReadOnlyList<CcdTopologyNode> DetectCcds()
    {
        // Step 1: Collect per-domain L3 cache sizes from GetLogicalProcessorInformationEx(RelationCache).
        Dictionary<(ushort Group, nuint Mask), uint> l3Caches = QueryL3CacheSizesByMask();

        // Step 2: Query every logical processor's CPU Set record safely (never crash on unsupported/sandboxed OS).
        try
        {
            uint requiredBytes = 0;
            GetSystemCpuSetInformation(nint.Zero, 0, out requiredBytes, nint.Zero, 0);

            if (requiredBytes == 0)
                return CreateSingleFallbackNode();

            nint buffer = Marshal.AllocHGlobal((int)requiredBytes);
            try
            {
                if (!GetSystemCpuSetInformation(buffer, requiredBytes, out requiredBytes, nint.Zero, 0))
                    return CreateSingleFallbackNode();

                var rawSets = new List<CpuSetRecord>();
                int offset = 0;

                // Walk the variable-length array of SYSTEM_CPU_SET_INFORMATION records returned by kernel32.
                while (offset + 24 <= requiredBytes)
                {
                    uint size = (uint)Marshal.ReadInt32(buffer, offset);
                    int type = Marshal.ReadInt32(buffer, offset + 4);
                    if (size == 0)
                        break;

                    if (type == CpuSetTypeProcessor)
                    {
                        uint cpuSetId = (uint)Marshal.ReadInt32(buffer, offset + 8);
                        ushort group = (ushort)Marshal.ReadInt16(buffer, offset + 12);
                        byte lpIndex = Marshal.ReadByte(buffer, offset + 14);
                        byte coreIndex = Marshal.ReadByte(buffer, offset + 15);
                        byte llcIndex = Marshal.ReadByte(buffer, offset + 16);
                        byte efficiencyClass = Marshal.ReadByte(buffer, offset + 18);
                        byte allFlags = Marshal.ReadByte(buffer, offset + 19);

                        rawSets.Add(new CpuSetRecord(
                            Id: cpuSetId,
                            Group: group,
                            LogicalProcessorIndex: lpIndex,
                            CoreIndex: coreIndex,
                            LastLevelCacheIndex: llcIndex,
                            EfficiencyClass: efficiencyClass,
                            IsParked: (allFlags & CpuSetFlagParked) != 0));
                    }

                    offset += (int)size;
                }

                return BuildTopologyNodes(rawSets, l3Caches);
            }
            finally
            {
                // Always free unmanaged heap memory allocated with AllocHGlobal.
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return CreateSingleFallbackNode();
        }
    }

    /// <summary>
    /// Converts raw <see cref="CpuSetRecord"/> entries and L3 cache descriptors into <see cref="CcdTopologyNode"/>
    /// scheduling domains. Grouping by <c>(Group, LastLevelCacheIndex, EfficiencyClass)</c> handles multi-CCD AMD
    /// CPUs as well as Intel/AMD hybrid P+E CPUs that share one L3 cache.
    /// </summary>
    /// <param name="cpuSets">Logical processor CPU Set records.</param>
    /// <param name="l3CacheSizesByMask">L3 cache byte sizes keyed by <c>(ProcessorGroup, Bitmask)</c>.</param>
    /// <returns>Ordered list of <see cref="CcdTopologyNode"/> entries (or a safe single-node fallback).</returns>
    public static IReadOnlyList<CcdTopologyNode> BuildTopologyNodes(
        IReadOnlyList<CpuSetRecord> cpuSets,
        IReadOnlyDictionary<(ushort Group, nuint Mask), uint> l3CacheSizesByMask)
    {
        if (cpuSets is null || cpuSets.Count == 0)
            return CreateSingleFallbackNode();

        // Prefer unparked processors whenever any unparked cores exist so we never pin UI to parked cores.
        IEnumerable<CpuSetRecord> usable = cpuSets.Any(c => !c.IsParked)
            ? cpuSets.Where(c => !c.IsParked)
            : cpuSets;

        var groups = new Dictionary<(ushort Group, byte LlcIndex, byte EfficiencyClass), CcdBuilder>();
        foreach (CpuSetRecord entry in usable)
        {
            var key = (entry.Group, entry.LastLevelCacheIndex, entry.EfficiencyClass);
            if (!groups.TryGetValue(key, out CcdBuilder? builder))
            {
                builder = new CcdBuilder
                {
                    Group = entry.Group,
                    LlcIndex = entry.LastLevelCacheIndex,
                    EfficiencyClass = entry.EfficiencyClass
                };
                groups[key] = builder;
            }

            // Shift bit into the group-relative bitmask (bounded to pointer bit width).
            if (entry.LogicalProcessorIndex < nint.Size * 8)
                builder.Mask |= (nuint)1 << entry.LogicalProcessorIndex;

            builder.CpuSetIds.Add(entry.Id);
            builder.PhysicalCores.Add(entry.CoreIndex);
            builder.LogicalEntries.Add((entry.CoreIndex, entry.LogicalProcessorIndex));
        }

        if (groups.Count == 0)
            return CreateSingleFallbackNode();

        // Sort deterministically by processor group, bitmask, LLC index, then highest EfficiencyClass.
        var orderedBuilders = groups.Values
            .OrderBy(b => b.Group)
            .ThenBy(b => b.Mask)
            .ThenBy(b => b.LlcIndex)
            .ThenByDescending(b => b.EfficiencyClass)
            .ToList();

        var nodes = new List<CcdTopologyNode>(orderedBuilders.Count);
        for (int ccdIdx = 0; ccdIdx < orderedBuilders.Count; ccdIdx++)
        {
            CcdBuilder b = orderedBuilders[ccdIdx];
            uint l3Bytes = ResolveL3CacheSize(l3CacheSizesByMask, b.Group, b.Mask);
            byte idealLp = ChooseIdealLogicalProcessor(b.LogicalEntries);

            nodes.Add(new CcdTopologyNode(
                CcdIndex: ccdIdx,
                ProcessorGroup: b.Group,
                LogicalProcessorMask: b.Mask,
                CpuSetIds: b.CpuSetIds.ToArray(),
                LogicalCoreCount: b.CpuSetIds.Count,
                PhysicalCoreCount: Math.Max(1, b.PhysicalCores.Count),
                L3CacheSizeBytes: l3Bytes,
                MaxEfficiencyClass: b.EfficiencyClass,
                PreferredIdealProcessorNumber: idealLp));
        }

        return nodes;
    }

    /// <summary>
    /// Selects the best single domain for UI and Direct3D 11 rendering given the detected topology and GPU vendor.
    /// </summary>
    /// <param name="ccds">List of topology nodes returned by <see cref="DetectCcds"/> or <see cref="BuildTopologyNodes"/>.</param>
    /// <param name="isNvidia"><c>true</c> if the active high-performance GPU is NVIDIA.</param>
    /// <returns>The winning <see cref="CcdTopologyNode"/>, or <c>null</c> when <paramref name="ccds"/> is empty.</returns>
    public static CcdTopologyNode? SelectOptimalCcd(IReadOnlyList<CcdTopologyNode> ccds, bool isNvidia) =>
        SelectOptimalCcd(ccds, isNvidia, allowedSingleGroup: null, allowedSingleGroupMask: null);

    /// <summary>
    /// Selects the best single domain for UI and Direct3D 11 rendering while respecting any external
    /// OS/JobObject/launcher process affinity mask so affinity calls never conflict with host restrictions.
    /// </summary>
    /// <remarks>
    /// Ranking rules:
    /// <list type="number">
    ///   <item>On single-group restricted processes, keep only domains overlapping <paramref name="allowedSingleGroupMask"/> (if any match).</item>
    ///   <item>When <paramref name="isNvidia"/> is <c>true</c>, prefer domains with &gt;= 2 physical cores so NVIDIA's user-mode driver worker threads (<c>nvwgf2umx.dll</c>) never starve or spill across CCDs.</item>
    ///   <item>Prefer higher <see cref="CcdTopologyNode.MaxEfficiencyClass"/> (Performance cores over Efficiency cores).</item>
    ///   <item>Prefer larger <see cref="CcdTopologyNode.L3CacheSizeBytes"/> (3D V-Cache CCD on asymmetric X3D CPUs).</item>
    ///   <item>Prefer more physical cores, then lowest <see cref="CcdTopologyNode.CcdIndex"/> (CCD0 nearest the primary PCIe slot).</item>
    /// </list>
    /// </remarks>
    /// <param name="ccds">List of topology nodes.</param>
    /// <param name="isNvidia"><c>true</c> if the active high-performance GPU is NVIDIA.</param>
    /// <param name="allowedSingleGroup">Optional single processor group the process is confined to.</param>
    /// <param name="allowedSingleGroupMask">Optional process affinity bitmask within <paramref name="allowedSingleGroup"/>.</param>
    /// <returns>The winning <see cref="CcdTopologyNode"/>, or <c>null</c> when <paramref name="ccds"/> is empty.</returns>
    public static CcdTopologyNode? SelectOptimalCcd(
        IReadOnlyList<CcdTopologyNode> ccds,
        bool isNvidia,
        ushort? allowedSingleGroup,
        nuint? allowedSingleGroupMask)
    {
        if (ccds is null || ccds.Count == 0)
            return null;

        IEnumerable<CcdTopologyNode> candidates = ccds;

        // If the OS/launcher already restricted this process to a subset of cores on one processor group,
        // filter to domains that actually overlap that allowed mask so SetProcessAffinityMask stays legal.
        if (allowedSingleGroup is ushort allowedGroup &&
            allowedSingleGroupMask is nuint allowedMask &&
            allowedMask != 0)
        {
            List<CcdTopologyNode> compatible = candidates
                .Where(c => c.ProcessorGroup == allowedGroup && (c.LogicalProcessorMask & allowedMask) != 0)
                .ToList();
            if (compatible.Count > 0)
                candidates = compatible;
        }

        // If NVIDIA is active and at least one candidate domain has >= 2 physical cores, filter out 1-core domains
        // so NVIDIA's Threaded Optimization worker thread stays inside the same CCD without starving the UI thread.
        List<CcdTopologyNode> candidateList = candidates.ToList();
        if (isNvidia && candidateList.Any(c => c.PhysicalCoreCount >= 2))
            candidateList = candidateList.Where(c => c.PhysicalCoreCount >= 2).ToList();

        return candidateList
            .OrderByDescending(c => c.MaxEfficiencyClass)
            .ThenByDescending(c => c.L3CacheSizeBytes)
            .ThenByDescending(c => c.PhysicalCoreCount)
            .ThenBy(c => c.CcdIndex)
            .FirstOrDefault();
    }

    /// <summary>
    /// Ensures the chosen ideal logical processor index actually belongs to <paramref name="effectiveMask"/>,
    /// falling back to the lowest active bit in <paramref name="effectiveMask"/> when externally restricted.
    /// </summary>
    /// <param name="effectiveMask">Final group-relative bitmask applied to the UI thread.</param>
    /// <param name="preferredLogicalProcessor">Preferred logical processor index from topology analysis.</param>
    /// <returns>A legal group-relative logical processor number inside <paramref name="effectiveMask"/>.</returns>
    public static byte ChooseIdealProcessorFromMask(nuint effectiveMask, byte preferredLogicalProcessor)
    {
        if (effectiveMask == 0)
            return preferredLogicalProcessor;

        int bitCount = nint.Size * 8;
        if (preferredLogicalProcessor < bitCount && (effectiveMask & ((nuint)1 << preferredLogicalProcessor)) != 0)
            return preferredLogicalProcessor;

        for (int bit = 0; bit < bitCount; bit++)
        {
            if ((effectiveMask & ((nuint)1 << bit)) != 0)
                return (byte)bit;
        }

        return preferredLogicalProcessor;
    }

    /// <summary>
    /// Computes how many parallel background data-seeder worker threads fit inside the selected domain
    /// while leaving dedicated logical cores free for the WPF UI thread, <c>wpfgfx</c>, and GPU driver threads.
    /// </summary>
    /// <param name="selectedCcd">The chosen domain node, or <c>null</c> if unknown.</param>
    /// <param name="isNvidia"><c>true</c> if NVIDIA's user-mode driver needs extra worker thread headroom.</param>
    /// <param name="fallbackLogicalCores">Fallback logical core count when <paramref name="selectedCcd"/> is <c>null</c>.</param>
    /// <returns>A safe worker thread count clamped between 1 and 16.</returns>
    public static int ComputeRecommendedSeederWorkers(CcdTopologyNode? selectedCcd, bool isNvidia, int fallbackLogicalCores)
    {
        int availableLogical = selectedCcd?.LogicalCoreCount ?? Math.Max(1, fallbackLogicalCores);
        // Reserve 4 logical threads on NVIDIA (UI + wpfgfx + NVIDIA UMD worker + OS/DWM) or 2 on other GPUs.
        int reservedThreads = isNvidia ? 4 : 2;
        return Math.Clamp(availableLogical - reservedThreads, 1, 16);
    }

    /// <summary>
    /// Queries Windows L3 cache descriptors (<c>RelationCache</c>, Level 3) keyed by <c>(ProcessorGroup, GroupMask)</c>,
    /// including multi-group cache entries on &gt;64-thread systems.
    /// </summary>
    private static Dictionary<(ushort Group, nuint Mask), uint> QueryL3CacheSizesByMask()
    {
        var result = new Dictionary<(ushort Group, nuint Mask), uint>();
        try
        {
            uint length = 0;
            GetLogicalProcessorInformationEx(RelationCache, nint.Zero, ref length);
            if (length == 0)
                return result;

            nint buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetLogicalProcessorInformationEx(RelationCache, buffer, ref length))
                    return result;

                int offset = 0;
                // CACHE_RELATIONSHIP ends with GroupCount (ushort at +38) followed by GroupMasks[GroupCount],
                // where each GROUP_AFFINITY is pointer Mask + ushort Group + 3 reserved ushorts (nint.Size + 8 bytes).
                int groupAffinitySize = nint.Size + 8;
                while (offset + 40 + groupAffinitySize <= length)
                {
                    int relationship = Marshal.ReadInt32(buffer, offset);
                    int size = Marshal.ReadInt32(buffer, offset + 4);
                    if (size <= 0)
                        break;

                    if (relationship == RelationCache)
                    {
                        byte level = Marshal.ReadByte(buffer, offset + 8);
                        if (level == 3)
                        {
                            uint cacheSize = (uint)Marshal.ReadInt32(buffer, offset + 12);
                            ushort rawGroupCount = (ushort)Marshal.ReadInt16(buffer, offset + 38);
                            // Windows 10 pre-20H2 leaves GroupCount as 0 for a single GroupMask entry.
                            int groupCount = rawGroupCount == 0 ? 1 : rawGroupCount;

                            for (int g = 0; g < groupCount; g++)
                            {
                                int entryOffset = offset + 40 + g * groupAffinitySize;
                                if (entryOffset + groupAffinitySize > offset + size || entryOffset + groupAffinitySize > length)
                                    break;

                                nuint mask = unchecked((nuint)(long)Marshal.ReadIntPtr(buffer, entryOffset));
                                ushort group = (ushort)Marshal.ReadInt16(buffer, entryOffset + nint.Size);
                                result[(group, mask)] = cacheSize;
                            }
                        }
                    }

                    offset += size;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            // Ignore cache-query failures on restricted environments; L3 bytes will remain 0 safely.
        }

        return result;
    }

    /// <summary>
    /// Finds the L3 cache size matching a domain's processor group and bitmask (exact or overlapping mask).
    /// </summary>
    private static uint ResolveL3CacheSize(IReadOnlyDictionary<(ushort Group, nuint Mask), uint>? l3Caches, ushort group, nuint ccdMask)
    {
        if (l3Caches is null || l3Caches.Count == 0)
            return 0;

        if (l3Caches.TryGetValue((group, ccdMask), out uint exactSize))
            return exactSize;

        foreach (var kvp in l3Caches)
        {
            if (kvp.Key.Group == group && (kvp.Key.Mask & ccdMask) != 0)
                return kvp.Value;
        }

        return 0;
    }

    /// <summary>
    /// Picks the preferred logical processor index for the UI thread within a domain.
    /// When the domain has at least 2 physical cores, selects the 2nd physical core's first logical thread
    /// to steer clear of Core 0, where Windows routes most hardware and NVIDIA GPU interrupt DPCs.
    /// </summary>
    private static byte ChooseIdealLogicalProcessor(List<(byte CoreIndex, byte LogicalProcessorIndex)> entries)
    {
        if (entries.Count == 0)
            return 0;

        byte[] orderedCores = entries.Select(e => e.CoreIndex).Distinct().OrderBy(c => c).ToArray();
        byte targetCore = orderedCores.Length >= 2 ? orderedCores[1] : orderedCores[0];

        return entries
            .Where(e => e.CoreIndex == targetCore)
            .Select(e => e.LogicalProcessorIndex)
            .OrderBy(lp => lp)
            .FirstOrDefault();
    }

    /// <summary>
    /// Builds a conservative single-domain fallback node using <see cref="Environment.ProcessorCount"/> if OS queries fail.
    /// </summary>
    private static IReadOnlyList<CcdTopologyNode> CreateSingleFallbackNode()
    {
        int count = Math.Clamp(Environment.ProcessorCount, 1, nint.Size * 8);
        nuint mask = 0;
        for (int i = 0; i < count; i++)
            mask |= (nuint)1 << i;

        byte ideal = count >= 3 ? (byte)2 : count == 2 ? (byte)1 : (byte)0;
        return
        [
            new CcdTopologyNode(
                CcdIndex: 0,
                ProcessorGroup: 0,
                LogicalProcessorMask: mask,
                CpuSetIds: Array.Empty<uint>(),
                LogicalCoreCount: count,
                PhysicalCoreCount: Math.Max(1, count / 2),
                L3CacheSizeBytes: 0,
                MaxEfficiencyClass: 0,
                PreferredIdealProcessorNumber: ideal)
        ];
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(
        nint information,
        uint bufferLength,
        out uint returnedLength,
        nint process,
        uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(
        int relationshipType,
        nint buffer,
        ref uint returnedLength);
}
