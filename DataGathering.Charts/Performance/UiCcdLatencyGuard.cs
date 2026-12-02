// =============================================================================
// File: UiCcdLatencyGuard.cs
// Layer: DataGathering.Charts Performance / OS Scheduling & NVIDIA Latency Guard
// Purpose:
//   Eliminates cross-CCD (Infinity Fabric) scheduling jitter and Windows power
//   throttling for WPF + Direct3D 11 rendering applications on any CPU.
//   Important NVIDIA Driver Specifics:
//     1. NVIDIA's Direct3D 11 user-mode driver (nvwgf2umx.dll) uses "Threaded
//        Optimization", spawning internal worker threads alongside the WPF UI
//        thread. Pinning to a single core starves NVIDIA's driver; pinning the
//        PROCESS to ALL cores of ONE selected CCD / P-core cluster (preferring
//        >= 2 physical cores) keeps the UI thread, WPF's wpfgfx render thread,
//        AND NVIDIA's driver threads inside the same fast L3 cache without
//        starving each other.
//     2. Steers the UI thread's ideal processor to the 2nd physical core on the
//        selected domain so Core 0 hardware/NVIDIA kernel DPCs (nvlddmkm.sys)
//        do not interrupt UI message pumping.
//     3. Uses ProcessPriorityClass.High (NEVER RealTime, which can starve
//        nvlddmkm.sys and Windows DWM), registers the UI thread with MMCSS
//        ("Games"), disables Windows 11 EcoQoS/timer throttling, and enables
//        1 ms OS timer resolution (reverted cleanly in Dispose).
// C# Keywords Used:
//   - public / sealed / class: Non-inheritable runtime coordinator.
//   - IDisposable: Ensures Win32 timer period (timeEndPeriod) and MMCSS handle
//     are released cleanly when the application exits.
//   - [StructLayout]: Matches exact C/Win32 memory layout for kernel32 calls.
// =============================================================================

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DataGathering.Charts.Performance;

/// <summary>
/// Pins the current process and WPF UI thread to a single optimal CPU CCD / L3 / P-core domain
/// and configures Windows scheduling, MMCSS, timer resolution, and power-throttling safeguards.
/// </summary>
public sealed class UiCcdLatencyGuard : IDisposable
{
    private const int ProcessPowerThrottling = 4;
    private const uint ProcessPowerThrottlingCurrentVersion = 1;
    private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;
    private const uint ProcessPowerThrottlingIgnoreTimerResolution = 0x4;

    private readonly bool _highResTimerEnabled;
    private readonly nint _mmcssHandle;
    private readonly CcdTopologyNode? _selectedCcd;
    private readonly nuint _effectiveMask;
    private readonly byte _effectiveIdealProcessor;
    private bool _disposed;

    /// <summary>
    /// Gets the diagnostic report detailing the detected CPU domains, GPU adapter, and applied scheduling safeguards.
    /// </summary>
    public UiLatencyGuardReport Report { get; }

    /// <summary>
    /// Private constructor; callers create instances via <see cref="InitializeForCurrentUiThread"/>.
    /// </summary>
    private UiCcdLatencyGuard(
        UiLatencyGuardReport report,
        CcdTopologyNode? selectedCcd,
        nuint effectiveMask,
        byte effectiveIdealProcessor,
        bool highResTimerEnabled,
        nint mmcssHandle)
    {
        Report = report;
        _selectedCcd = selectedCcd;
        _effectiveMask = effectiveMask;
        _effectiveIdealProcessor = effectiveIdealProcessor;
        _highResTimerEnabled = highResTimerEnabled;
        _mmcssHandle = mmcssHandle;
    }

    /// <summary>
    /// Detects CPU domains and the active GPU, pins the process and calling UI thread to one optimal domain,
    /// and applies low-latency priority, MMCSS, power-throttling, and timer-resolution settings.
    /// </summary>
    /// <remarks>
    /// Call this once on the WPF UI thread at startup (for example, in <c>App.OnStartup</c>) BEFORE
    /// creating windows, Direct3D 11 devices, or WPF's internal <c>wpfgfx</c> render thread so child
    /// threads inherit the single-CCD affinity automatically.
    /// </remarks>
    /// <returns>An <see cref="UiCcdLatencyGuard"/> holding the active OS handles until <see cref="Dispose"/>.</returns>
    public static UiCcdLatencyGuard InitializeForCurrentUiThread()
    {
        // Step 1: Detect the high-performance GPU (e.g. NVIDIA RTX vs integrated AMD/Intel iGPU).
        GpuRuntimeProfile gpu = GpuRuntimeDetector.Detect();

        // Step 2: Detect all CPU domains (CCDs / P+E clusters / multi-group nodes) and read any OS affinity mask.
        IReadOnlyList<CcdTopologyNode> ccds = CpuTopologyDetector.DetectCcds();
        nint processHandle = GetCurrentProcess();
        nint threadHandle = GetCurrentThread();

        bool singleGroupSystem = ccds.Count > 0 && ccds.All(c => c.ProcessorGroup == ccds[0].ProcessorGroup);
        nuint currentProcMask = 0;
        bool hasProcMask = false;
        if (singleGroupSystem)
        {
            try
            {
                hasProcMask = GetProcessAffinityMask(processHandle, out currentProcMask, out _);
            }
            catch
            {
                hasProcMask = false;
            }
        }

        // Select the optimal domain while honoring any external process affinity restriction.
        CcdTopologyNode? selectedCcd = CpuTopologyDetector.SelectOptimalCcd(
            ccds,
            gpu.IsNvidia,
            singleGroupSystem && hasProcMask ? ccds[0].ProcessorGroup : null,
            singleGroupSystem && hasProcMask ? currentProcMask : null);

        bool nvidiaHeadroomOk = !gpu.IsNvidia || (selectedCcd?.PhysicalCoreCount ?? 0) >= 2;

        bool processCpuSetApplied = false;
        bool processHardAffinityApplied = false;
        bool uiThreadAffinityApplied = false;
        bool uiIdealProcessorApplied = false;
        nuint effectiveMask = selectedCcd?.LogicalProcessorMask ?? 0;
        byte effectiveIdealLp = selectedCcd?.PreferredIdealProcessorNumber ?? 0;

        if (selectedCcd is not null)
        {
            if (singleGroupSystem && hasProcMask && currentProcMask != 0 && selectedCcd.LogicalProcessorMask != 0)
            {
                nuint intersected = selectedCcd.LogicalProcessorMask & currentProcMask;
                if (intersected != 0)
                    effectiveMask = intersected;
            }

            effectiveIdealLp = CpuTopologyDetector.ChooseIdealProcessorFromMask(
                effectiveMask,
                selectedCcd.PreferredIdealProcessorNumber);

            // Step 3A: Set process-wide default CPU Sets so ALL threads in this process
            // (WPF UI, wpfgfx render thread, NVIDIA nvwgf2umx.dll UMD workers, and background seeders)
            // prefer only the logical cores inside selectedCcd.
            if (selectedCcd.CpuSetIds.Length > 0)
            {
                try
                {
                    processCpuSetApplied = SetProcessDefaultCpuSets(
                        processHandle,
                        selectedCcd.CpuSetIds,
                        (uint)selectedCcd.CpuSetIds.Length);
                }
                catch
                {
                    processCpuSetApplied = false;
                }
            }

            // Step 3B: When multiple domains exist within a single processor group, also apply a hard
            // process affinity mask so Windows never migrates NVIDIA's driver threads across CCDs/E-cores.
            if (ccds.Count > 1 && singleGroupSystem && effectiveMask != 0)
            {
                try
                {
                    processHardAffinityApplied = SetProcessAffinityMask(processHandle, effectiveMask);
                }
                catch
                {
                    processHardAffinityApplied = false;
                }
            }

            // Step 3C: Pin the calling WPF UI thread specifically to the selected domain's processor group & mask
            // (works across all CPU counts, including >64 logical-core Threadripper/EPYC/Xeon multi-group systems).
            if (effectiveMask != 0)
            {
                try
                {
                    var affinity = new GROUP_AFFINITY
                    {
                        Mask = effectiveMask,
                        Group = selectedCcd.ProcessorGroup
                    };
                    uiThreadAffinityApplied = SetThreadGroupAffinity(threadHandle, ref affinity, out _);
                }
                catch
                {
                    uiThreadAffinityApplied = false;
                }
            }

            // Step 3D: Hint Windows to schedule the UI thread off Logical Processor 0 (Core 0),
            // avoiding hardware and NVIDIA GPU DPCs when >= 2 cores exist.
            try
            {
                var idealProc = new PROCESSOR_NUMBER
                {
                    Group = selectedCcd.ProcessorGroup,
                    Number = effectiveIdealLp,
                    Reserved = 0
                };
                uiIdealProcessorApplied = SetThreadIdealProcessorEx(threadHandle, ref idealProc, out _);
            }
            catch
            {
                uiIdealProcessorApplied = false;
            }
        }

        // Step 4: Elevate process & UI thread priority safely (High/AboveNormal, NEVER RealTime
        // because RealTime starves NVIDIA's kernel driver nvlddmkm.sys and Windows DWM).
        try
        {
            using Process proc = Process.GetCurrentProcess();
            proc.PriorityClass = ProcessPriorityClass.High;
        }
        catch
        {
            try
            {
                using Process proc = Process.GetCurrentProcess();
                proc.PriorityClass = ProcessPriorityClass.AboveNormal;
            }
            catch
            {
                // Ignore if OS policy forbids raising process priority.
            }
        }

        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        }
        catch
        {
            // Ignore if thread priority adjustment is blocked.
        }

        // Step 5: Disable Windows 11 EcoQoS and timer-resolution throttling for this process
        // (ControlMask enables control of those flags; StateMask = 0 explicitly turns throttling OFF).
        bool powerThrottlingDisabled = TryDisablePowerThrottling(processHandle);

        // Step 6: Register the UI thread with Windows MMCSS ("Games" profile) for deterministic frame scheduling.
        nint mmcssHandle = nint.Zero;
        bool mmcssRegistered = false;
        try
        {
            uint taskIndex = 0;
            mmcssHandle = AvSetMmThreadCharacteristicsW("Games", ref taskIndex);
            mmcssRegistered = mmcssHandle != nint.Zero;
        }
        catch
        {
            mmcssHandle = nint.Zero;
            mmcssRegistered = false;
        }

        // Step 7: Request 1 ms Windows timer tick resolution so animations and DispatcherTimers do not jitter at 15.6 ms.
        bool highResTimerEnabled = false;
        try
        {
            highResTimerEnabled = timeBeginPeriod(1) == 0;
        }
        catch
        {
            highResTimerEnabled = false;
        }

        // Step 8: Compute recommended background seeder workers inside this domain and build status summary text.
        int recommendedWorkers = CpuTopologyDetector.ComputeRecommendedSeederWorkers(
            selectedCcd,
            gpu.IsNvidia,
            Environment.ProcessorCount);

        string badge = BuildSummaryBadge(ccds, selectedCcd, gpu, processHardAffinityApplied || uiThreadAffinityApplied);
        string tooltip = BuildDetailedTooltip(
            ccds.Count,
            selectedCcd,
            effectiveIdealLp,
            gpu,
            processCpuSetApplied,
            processHardAffinityApplied,
            uiThreadAffinityApplied,
            uiIdealProcessorApplied,
            highResTimerEnabled,
            powerThrottlingDisabled,
            mmcssRegistered,
            nvidiaHeadroomOk,
            recommendedWorkers);

        var report = new UiLatencyGuardReport(
            TotalCcdCount: ccds.Count,
            SelectedCcd: selectedCcd,
            Gpu: gpu,
            ProcessCpuSetApplied: processCpuSetApplied,
            ProcessHardAffinityApplied: processHardAffinityApplied,
            UiThreadAffinityApplied: uiThreadAffinityApplied,
            UiIdealProcessorApplied: uiIdealProcessorApplied,
            HighResolutionTimerEnabled: highResTimerEnabled,
            PowerThrottlingDisabled: powerThrottlingDisabled,
            MmcssRegistered: mmcssRegistered,
            NvidiaMultiCoreHeadroomVerified: nvidiaHeadroomOk,
            RecommendedSeederWorkers: recommendedWorkers,
            SummaryBadge: badge,
            DetailedTooltip: tooltip);

        return new UiCcdLatencyGuard(
            report,
            selectedCcd,
            effectiveMask,
            effectiveIdealLp,
            highResTimerEnabled,
            mmcssHandle);
    }

    /// <summary>
    /// Re-verifies that the calling thread is pinned to the chosen CPU domain (e.g. after async continuation).
    /// </summary>
    /// <returns><c>true</c> if affinity was applied; <c>false</c> if no CPU domain topology node was available.</returns>
    public bool EnsureCurrentThreadPinnedToSelectedCcd()
    {
        if (_selectedCcd is null || _effectiveMask == 0)
            return false;

        nint threadHandle = GetCurrentThread();
        var affinity = new GROUP_AFFINITY
        {
            Mask = _effectiveMask,
            Group = _selectedCcd.ProcessorGroup
        };

        bool ok = false;
        try
        {
            ok = SetThreadGroupAffinity(threadHandle, ref affinity, out _);
            var ideal = new PROCESSOR_NUMBER
            {
                Group = _selectedCcd.ProcessorGroup,
                Number = _effectiveIdealProcessor,
                Reserved = 0
            };
            SetThreadIdealProcessorEx(threadHandle, ref ideal, out _);
        }
        catch
        {
            ok = false;
        }

        return ok;
    }

    /// <summary>
    /// Releases the MMCSS thread registration and restores the Windows timer period when the app shuts down.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        if (_mmcssHandle != nint.Zero)
        {
            try { AvRevertMmThreadCharacteristics(_mmcssHandle); } catch { }
        }

        if (_highResTimerEnabled)
        {
            try { timeEndPeriod(1); } catch { }
        }
    }

    /// <summary>
    /// Calls <c>SetProcessInformation(ProcessPowerThrottling)</c> to disable Windows 11 EcoQoS and timer throttling.
    /// </summary>
    private static bool TryDisablePowerThrottling(nint processHandle)
    {
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = ProcessPowerThrottlingCurrentVersion,
                ControlMask = ProcessPowerThrottlingExecutionSpeed | ProcessPowerThrottlingIgnoreTimerResolution,
                StateMask = 0
            };

            int size = Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>();
            nint ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(state, ptr, false);
                return SetProcessInformation(processHandle, ProcessPowerThrottling, ptr, (uint)size);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Formats a concise, CPU-architecture-agnostic badge string for the demo header bar.
    /// </summary>
    private static string BuildSummaryBadge(
        IReadOnlyList<CcdTopologyNode> allDomains,
        CcdTopologyNode? selected,
        GpuRuntimeProfile gpu,
        bool pinned)
    {
        bool hasHybridEfficiency = allDomains.Select(d => d.MaxEfficiencyClass).Distinct().Count() > 1;
        string domainLabel;
        if (selected is null)
            domainLabel = "CPU";
        else if (hasHybridEfficiency && selected.MaxEfficiencyClass > 0)
            domainLabel = allDomains.Count > 1 ? $"P-Core Domain ({selected.CcdIndex + 1}/{allDomains.Count})" : "P-Cores";
        else if (allDomains.Count > 1)
            domainLabel = $"CCD{selected.CcdIndex}/{allDomains.Count}";
        else
            domainLabel = "Single-Domain";

        string l3Tag = selected is not null && selected.L3CacheSizeBytes > 0
            ? $" · {selected.L3CacheSizeMb:0.#}MB L3"
            : string.Empty;
        string gpuTag = gpu.IsNvidia ? " · NVIDIA LL" : $" · {gpu.VendorName}";
        string pinTag = pinned ? "PINNED" : "GUARD";
        return $"{domainLabel}{l3Tag}{gpuTag} ({pinTag})";
    }

    /// <summary>
    /// Formats a detailed multi-line hover tooltip summarizing all active CPU domain and GPU protections.
    /// </summary>
    private static string BuildDetailedTooltip(
        int totalDomains,
        CcdTopologyNode? ccd,
        byte effectiveIdealLp,
        GpuRuntimeProfile gpu,
        bool cpuSet,
        bool hardAffinity,
        bool threadAffinity,
        bool idealCore,
        bool timer1ms,
        bool noThrottle,
        bool mmcss,
        bool nvidiaHeadroom,
        int workers)
    {
        string l3Info = ccd is not null && ccd.L3CacheSizeBytes > 0 ? $", L3={ccd.L3CacheSizeMb:0.#} MiB" : string.Empty;
        string ccdInfo = ccd is not null
            ? $"Domain {ccd.CcdIndex} of {totalDomains} (Group {ccd.ProcessorGroup}, {ccd.PhysicalCoreCount}C/{ccd.LogicalCoreCount}T{l3Info}, Ideal LP={effectiveIdealLp})"
            : $"Unknown topology ({totalDomains} domains)";

        return
            $"Single-CCD / Single-Domain UI & Render Pinning Active\n" +
            $"• Selected Domain: {ccdInfo}\n" +
            $"• GPU: {gpu.AdapterName} ({gpu.VendorName}{(gpu.IsHybridMultiGpu ? ", Hybrid Multi-GPU" : string.Empty)})\n" +
            $"• Process CPU Sets: {cpuSet} | Hard Domain Affinity: {hardAffinity}\n" +
            $"• UI Thread Affinity: {threadAffinity} | Ideal Core (DPC-avoiding): {idealCore}\n" +
            $"• NVIDIA Multi-Core Headroom: {nvidiaHeadroom} | Seeder Workers: {workers}\n" +
            $"• 1ms Timer: {timer1ms} | No EcoQoS/Timer Throttle: {noThrottle} | MMCSS Games: {mmcss}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GROUP_AFFINITY
    {
        public nuint Mask;
        public ushort Group;
        public ushort Reserved0;
        public ushort Reserved1;
        public ushort Reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESSOR_NUMBER
    {
        public ushort Group;
        public byte Number;
        public byte Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessDefaultCpuSets(
        nint process,
        [In] uint[] cpuSetIds,
        uint cpuSetIdCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessAffinityMask(
        nint hProcess,
        out nuint lpProcessAffinityMask,
        out nuint lpSystemAffinityMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessAffinityMask(
        nint hProcess,
        nuint dwProcessAffinityMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadGroupAffinity(
        nint hThread,
        ref GROUP_AFFINITY groupAffinity,
        out GROUP_AFFINITY previousGroupAffinity);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadIdealProcessorEx(
        nint hThread,
        ref PROCESSOR_NUMBER idealProcessor,
        out PROCESSOR_NUMBER previousIdealProcessor);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        nint hProcess,
        int processInformationClass,
        nint processInformation,
        uint processInformationSize);

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

    [DllImport("avrt.dll", SetLastError = true)]
    private static extern bool AvRevertMmThreadCharacteristics(nint avrtHandle);
}
